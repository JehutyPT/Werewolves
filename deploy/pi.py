"""One-shot deployment helper sent over verified SSH. Site data comes through stdin."""

import fcntl
import json
import os
from pathlib import Path
import re
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile
import zipfile


ROOT = Path("/opt/werewolves-preview")
UNIT = Path("/etc/systemd/system/werewolves-preview.service")
RELEASE = re.compile(r"releases/[a-f0-9]{7,40}-[a-z0-9_]+")


def restart():
    subprocess.run(["systemctl", "daemon-reload"], check=True)
    subprocess.run(["systemctl", "enable", UNIT.name], check=True)
    # Type=notify only reports success after loading the TLS pair and binding.
    subprocess.run(["systemctl", "restart", UNIT.name], check=True)


def switch(site, target, *, service=False):
    """The one pointer selects the site, runtime, matched credentials and rollback target."""
    if not RELEASE.fullmatch(target) or not (site / target / "wwwroot/index.html").is_file():
        raise ValueError("Invalid or missing release")
    current = site / "current"
    previous = os.readlink(current) if current.is_symlink() else None
    with tempfile.TemporaryDirectory(dir=site) as scratch:
        new = Path(scratch, "next")
        old = Path(scratch, "restore")
        new.symlink_to(target)
        if previous:
            old.symlink_to(previous)
            write_file(site / target / "previous", previous, 0o600)
        if not service:
            new.replace(current)
            return

        # Reserve the old unit and both pointer values before the first live edit.
        # Recovery then needs only renames, even after an out-of-space failure.
        with tempfile.TemporaryDirectory(dir=UNIT.parent) as units:
            pending = Path(units, "pending")
            backup = Path(units, "backup")
            shutil.copyfile(site / target / "runtime/unit", pending)
            pending.chmod(0o644)
            if UNIT.is_symlink():
                raise ValueError("Refusing to replace a linked service")
            if UNIT.exists():
                os.link(UNIT, backup)
            new.replace(current)
            try:
                pending.replace(UNIT)
                restart()
            except BaseException:
                if previous:
                    old.replace(current)
                else:
                    current.unlink()
                if backup.exists():
                    backup.replace(UNIT)
                    restart()
                else:
                    subprocess.run(["systemctl", "disable", "--now", UNIT.name])
                    UNIT.unlink(missing_ok=True)
                    subprocess.run(["systemctl", "daemon-reload"], check=True)
                raise


def rollback(site, *, service=False):
    target = (site / "current/previous").read_text()
    switch(site, target, service=service)
    return Path(target).name.split("-")[0]


def runtime(release, config):
    directory = release / "runtime"
    directory.mkdir()
    for name in ("server", "cert", "key", "unit", "binding", "issuer"):
        file = {"server": "serve.py", "cert": "cert.pem", "key": "key.pem"}.get(name, name)
        write_file(directory / file, config[name], 0o600 if name == "key" else 0o644)
    compile((directory / "serve.py").read_text(), "serve.py", "exec")
    ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(
        directory / "cert.pem", directory / "key.pem")


def stage(site, revision, payload, config=None):
    if not re.fullmatch(r"[a-f0-9]{7,40}", revision):
        raise ValueError("Invalid revision")
    releases = site / "releases"
    releases.mkdir(exist_ok=True)
    release = Path(tempfile.mkdtemp(prefix=revision + "-", dir=releases))
    try:
        wwwroot = release / "wwwroot"
        wwwroot.mkdir()
        # ZIP requires a complete central directory and checks each file's CRC on read.
        # Extract regular files ourselves, ignoring any archive permissions or links.
        with zipfile.ZipFile(payload) as archive:
            for entry in archive.infolist():
                if not re.fullmatch(r"(?:[a-zA-Z0-9_-][a-zA-Z0-9_.-]*/)*[a-zA-Z0-9_-][a-zA-Z0-9_.-]*", entry.filename):
                    raise ValueError("Unexpected archive path")
                path = wwwroot / entry.filename
                path.parent.mkdir(parents=True, exist_ok=True)
                with archive.open(entry) as src, path.open("xb") as dst:
                    shutil.copyfileobj(src, dst)
        for required in ("index.html", "manifest.webmanifest", "service-worker.js",
                         "service-worker-assets.js", "_framework/dotnet.js", "_framework/blazor.webassembly.js"):
            if not (wwwroot / required).stat().st_size:
                raise ValueError("Empty asset " + required)
        if config is not None:
            runtime(release, config)
        elif (site / "current/runtime").exists():
            # The runtime is immutable. An ordinary content publish needs no restart.
            shutil.copytree(site / "current/runtime", release / "runtime", copy_function=os.link)
        release.chmod(0o755)
        switch(site, str(release.relative_to(site)), service=config is not None)
    except BaseException:
        if (site / "current").resolve() != release.resolve():
            shutil.rmtree(release)
        raise

    keep = {os.readlink(site / "current")}
    previous = release / "previous"
    if previous.is_file():
        keep.add(previous.read_text())
    for path in releases.iterdir():
        name = str(path.relative_to(site))
        if RELEASE.fullmatch(name) and name not in keep and not path.is_symlink():
            shutil.rmtree(path, ignore_errors=True)


def interface_for(ip):
    devices = json.loads(subprocess.check_output(["ip", "-j", "-4", "addr", "show"]))
    for device in devices:
        if re.fullmatch(r"zt[a-z0-9]+", device["ifname"]) and any(
                info["local"] == ip for info in device["addr_info"]):
            return device["ifname"]
    raise ValueError("Address is not assigned to a ZeroTier interface")


def write_file(path, data, mode):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as out:
        out.write(data.encode())
    temp = Path(out.name)
    temp.chmod(mode)
    temp.replace(path)


def run(operation, ip, port, revision):
    os.umask(0o022)
    interface = interface_for(ip)
    if operation == "install" and not ROOT.exists():
        if UNIT.exists() or UNIT.is_symlink() or subprocess.run(
                ["systemctl", "cat", UNIT.name], stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL).returncode == 0:
            raise ValueError("Existing service is not managed by this installer")
        with socket.socket() as test:
            test.bind((ip, int(port)))
        ROOT.mkdir()
        (ROOT / ".managed").touch()
    if ROOT.is_symlink() or not (ROOT / ".managed").is_file():
        raise ValueError("Install the preview first. Refusing an unmanaged directory.")

    with (ROOT / ".lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        binding = f"{ip} {port} {interface}"
        active = ROOT / "current/runtime"
        if (ROOT / "current").is_symlink():
            if (active / "binding").read_text() != binding:
                raise ValueError("Existing deployment uses a different address, interface or port")
        elif operation != "install":
            raise ValueError("Initial install has not completed")
        if operation == "rollback":
            print(rollback(ROOT, service=True))
            return
        config = None
        if operation == "install":
            config = json.loads(sys.stdin.buffer.readline())
            if active.exists() and (active / "issuer").read_text() != config["issuer"]:
                raise ValueError("Use the original trust directory to renew this endpoint")
            config["binding"] = binding
            config["unit"] = (config["unit"].replace("@ADDRESS@", ip).replace("@PORT@", port)
                              .replace("@INTERFACE@", interface))
        with tempfile.TemporaryFile(dir=ROOT) as upload:
            shutil.copyfileobj(sys.stdin.buffer, upload)
            stage(ROOT, revision, upload, config)
        print(revision)


if __name__ == "__main__":
    run(*sys.argv[1:])
