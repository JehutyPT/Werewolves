#!/usr/bin/env python3
"""Build a committed revision or deploy a prepared .NET PWA to a private Pi."""

import argparse
import base64
import gzip
import hashlib
import http.client
from ipaddress import IPv4Address, IPv4Network
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import ssl
import subprocess
import sys
import tarfile
import tempfile
import time
import zipfile

sys.dont_write_bytecode = True
from serve import PATH, TYPES
from trust import issue


HERE = Path(__file__).resolve().parent
REPO = HERE.parent
PROJECT = "Werewolves.Client.Web/Werewolves.Client.Web.csproj"
CLIPS = {"Audio/night.wav", "Audio/wolf-howl.mp3", "Audio/bear-growl.mp3"}
MANIFEST = "service-worker-assets.js"
WORKER = "service-worker.js"


def read_asset(directory, name):
    if not PATH.fullmatch(name) or Path(name).suffix not in TYPES:
        raise ValueError(f"Unknown asset or unsafe path: {name}")
    file = directory / name
    if not file.is_file() or file.resolve() != file or not file.stat().st_size:
        raise ValueError(f"Missing, empty or linked asset: {name}")
    return file.read_bytes()


def package(directory, audio=None):
    """Use only the declared static payload. Rebuild encodings from verified bytes."""
    if directory.is_symlink():
        raise ValueError("Refusing to package a linked directory")
    directory = directory.resolve(strict=True)
    manifest = read_asset(directory, MANIFEST)
    worker = read_asset(directory, WORKER)
    match = re.fullmatch(r"\s*self\.assetsManifest\s*=\s*(\{.*\})\s*;\s*",
                         manifest.decode("utf-8-sig"), re.DOTALL)
    if not match:
        raise ValueError("Expected a published .NET service worker inventory")
    contents = json.loads(match[1])
    if not contents["version"] or not worker.decode("utf-8-sig").startswith(
            f"/* Manifest version: {contents['version']} */"):
        raise ValueError("Worker and manifest versions do not match")

    files = {WORKER: worker, MANIFEST: manifest}
    for asset in contents["assets"]:
        name = asset["url"]
        data = read_asset(directory, name)
        digest = base64.b64encode(hashlib.sha256(data).digest()).decode()
        if name in files or "sha256-" + digest != asset["hash"]:
            raise ValueError(f"Duplicate or damaged asset: {name}")
        if Path(name).suffix in (".mp3", ".wav"):
            if name not in CLIPS or audio is None or read_asset(audio.resolve(), Path(name).name) != data:
                raise ValueError(f"Provide --audio with the matching local recording for {name}")
        files[name] = data
    required = {"index.html", "manifest.webmanifest", "_framework/dotnet.js",
                "_framework/blazor.webassembly.js"}
    if not required <= files.keys() or not any(name.endswith(".wasm") for name in files):
        raise ValueError("Incomplete published WebAssembly app")

    # SSH carries one complete archive. No filenames or recording bytes are logged.
    payload = tempfile.TemporaryFile()
    try:
        with zipfile.ZipFile(payload, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=1) as archive:
            brotli = shutil.which("brotli")
            for name, data in files.items():
                archive.writestr(name, data)
                if len(data) < 1024 or name in CLIPS or name.endswith(".png"):
                    continue
                archive.writestr(name + ".gz", gzip.compress(data, compresslevel=6, mtime=0))
                if brotli:
                    encoded = subprocess.check_output([brotli, "-q", "5", "-c"], input=data)
                    archive.writestr(name + ".br", encoded)
        payload.seek(0)
        return payload
    except BaseException:
        payload.close()
        raise


def git(*args):
    return subprocess.check_output(["git", *args], cwd=REPO, text=True).strip()


def successful_main():
    sha = git("ls-remote", "--exit-code", "origin", "refs/heads/main").split()[0]
    if not re.fullmatch(r"[a-f0-9]{40}", sha):
        raise ValueError("Unexpected main SHA")
    runs = json.loads(subprocess.check_output([
        "gh", "run", "list", "--repo", "JehutyPT/Werewolves", "--workflow", "ci.yml",
        "--event", "push", "--branch", "main", "--commit", sha, "--limit", "1",
        "--json", "headSha,status,conclusion"
    ], cwd=REPO))
    if runs != [{"headSha": sha, "status": "completed", "conclusion": "success"}]:
        return None
    return sha


def publish(work, sha, audio):
    # A fresh source snapshot avoids using uncommitted edits, ignored assets or old bin/obj.
    source = work / "source"
    source.mkdir()
    with tempfile.TemporaryFile() as tar:
        subprocess.run(["git", "archive", sha], stdout=tar, cwd=REPO, check=True)
        tar.seek(0)
        with tarfile.open(fileobj=tar) as archive:
            archive.extractall(source, filter="data")
    out = work / "out"
    args = ["dotnet", "publish", PROJECT, "-c", "Release", "-o", out,
            "-p:PreviewRevision=" + sha[:12]]
    env = os.environ.copy()
    env.pop("PreviewAudioDirectory", None)
    if audio:
        # Only the three approved recordings can enter MSBuild.
        clips = work / "audio"
        clips.mkdir()
        for name in CLIPS:
            clip = Path(name).name
            if (audio / clip).exists():
                (clips / clip).write_bytes(read_asset(audio.resolve(), clip))
        if not any(clips.iterdir()):
            raise ValueError("No supported recordings found in --audio")
        args.append("-p:PreviewAudioDirectory=" + str(clips))
    subprocess.run(args, cwd=source, env=env, check=True)
    return out / "wwwroot"


def transfer(options, state, revision, payload=None):
    command = shlex.join(["sudo", "-n", "/usr/bin/python3", "-I", "-B", "-c",
                          (HERE / "pi.py").read_text(), options.action, options.ip,
                          str(options.port), revision])
    args = ["ssh", "-T", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
            "-o", "ForwardAgent=no", "-o", "ConnectTimeout=12", options.host, command]
    with tempfile.TemporaryFile() as request:
        if options.action == "install":
            config = {"issuer": hashlib.sha256((state / "ca.crt").read_bytes()).hexdigest(),
                      "unit": (HERE / "preview.service").read_text(),
                      "server": (HERE / "serve.py").read_text(),
                      "key": (state / "key.pem").read_text(),
                      "cert": (state / "cert.pem").read_text()}
            request.write(json.dumps(config).encode() + b"\n")
        if payload:
            shutil.copyfileobj(payload, request)
        request.seek(0)
        result = subprocess.check_output(args, stdin=request).decode().strip()
    if not re.fullmatch(r"[a-f0-9]{7,40}", result):
        raise ValueError("Missing or invalid revision response")
    return result


def current(ip, port, ca):
    client = http.client.HTTPSConnection(ip, port, context=ssl.create_default_context(cafile=ca), timeout=12)
    try:
        client.request("GET", "/")
        response = client.getresponse()
        revision = response.getheader("X-Preview-Revision", "")
        if response.status != 200 or not response.read() or not re.fullmatch(r"[a-f0-9]{7,40}", revision):
            raise ValueError("Unexpected HTTPS response")
        return revision
    finally:
        client.close()


def arguments(argv):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["validate", "trust", "install", "deploy", "sync", "rollback", "check"])
    parser.add_argument("--host", help="SSH alias with a trusted host key")
    parser.add_argument("--ip", help="Pi ZeroTier IPv4 address")
    parser.add_argument("--port", type=int, default=8443)
    parser.add_argument("--state", type=Path, default=Path.home() / ".local/share/werewolves-preview",
                        help="private state parent outside any checkout (the IP is appended)")
    parser.add_argument("--wwwroot", type=Path, help="already published static website")
    parser.add_argument("--revision", help="source commit ID of a prepublished build")
    parser.add_argument("--audio", type=Path, help="opt in to approved recordings from this directory")
    opt = parser.parse_args(argv)
    if opt.action not in ("validate", "trust", "check") and not re.fullmatch(
            r"[a-zA-Z0-9][a-zA-Z0-9_.-]*", opt.host or ""):
        parser.error("Provide a trusted SSH alias with --host")
    if opt.action != "validate":
        try:
            ip = IPv4Address(opt.ip or "")
            if not any(ip in IPv4Network(cidr) for cidr in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")):
                raise ValueError
        except ValueError:
            parser.error("--ip must be the private IPv4 address assigned to the Pi by ZeroTier")
        if not 1024 <= opt.port <= 65535:
            parser.error("Use an unprivileged --port")
        opt.ip = str(ip)
    if opt.action == "validate" and not opt.wwwroot:
        parser.error("validate requires --wwwroot")
    if opt.wwwroot and (opt.action not in ("validate", "deploy", "install") or
                        not re.fullmatch("[a-f0-9]{7,40}", opt.revision or "")):
        parser.error("Use --wwwroot with --revision (7–40 lowercase hex digits) and validate, deploy or install")
    if opt.audio and (not opt.audio.is_dir() or opt.audio.is_symlink()):
        parser.error("--audio must be a local directory with the supported clips")
    if opt.revision and not opt.wwwroot:
        parser.error("Use --revision only with --wwwroot")
    return opt


def main(argv):
    options = arguments(argv)
    if options.action == "validate":
        with package(options.wwwroot, options.audio):
            print("Validated the static site for", options.revision)
        return
    state = options.state.expanduser().resolve() / options.ip
    if any((folder / ".git").exists() for folder in state.parents):
        raise ValueError("Keep the private trust directory outside the repository")
    if options.action in ("install", "trust"):
        issue(state, options.ip)
        if options.action == "trust":
            return

    ca = state / "ca.pem"
    if state.is_symlink() or not ca.is_file() or ca.is_symlink():
        raise ValueError("Missing trust material. Install from the original trusted Mac first.")
    if options.action not in ("install", "rollback"):
        live = current(options.ip, options.port, ca)
        if options.action == "check":
            print(live)
            return
    if options.action == "rollback":
        revision = transfer(options, state, "")
    else:
        with tempfile.TemporaryDirectory() as work:
            if options.wwwroot:
                wwwroot, revision = options.wwwroot, options.revision
            else:
                sha = successful_main() if options.action == "sync" else git("rev-parse", "HEAD")
                if not sha:
                    print("No successful CI run for the main tip. Leaving the preview unchanged.")
                    return
                revision = sha[:12]
                if options.action == "sync":
                    if live == revision:
                        print("Already serving", revision)
                        return
                    git("fetch", "--no-tags", "--no-write-fetch-head", "origin", sha)
                wwwroot = publish(Path(work), sha, options.audio)
            with package(wwwroot, options.audio) as payload:
                if options.action == "sync" and successful_main() != sha:
                    raise ValueError("Main or its CI state changed during publication. Run sync again.")
                if transfer(options, state, revision, payload) != revision:
                    raise ValueError("Deployment reported a different revision")

    # The systemd process can take a moment to bind after a cold start.
    for attempt in range(12):
        try:
            if current(options.ip, options.port, ca) != revision:
                raise ValueError("The live HTTPS revision does not match the deployed build")
            print(f"Verified {revision} at https://{options.ip}:{options.port}/")
            return
        except ConnectionError:
            if options.action not in ("install", "rollback") or attempt == 11:
                raise
            time.sleep(1)


if __name__ == "__main__":
    try:
        main(sys.argv[1:])
    except subprocess.CalledProcessError as error:
        sys.exit(f"{error.cmd[0]} failed with status {error.returncode}")
    except (OSError, ValueError, KeyError, http.client.HTTPException) as error:
        sys.exit(str(error))
