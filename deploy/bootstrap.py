"""Administer the private preview over pinned SSH. Never unpack a site as root."""

import fcntl
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile


ROOT = Path("/opt/werewolves-preview")
STATE = Path("/var/lib")
SYSTEM = Path("/etc/systemd/system")
CHANNELS = ("main", "feature")
SERVICES = ("werewolves-preview.service", "werewolves-feature.service")
TIMERS = tuple(f"werewolves-pull@{channel}.timer" for channel in CHANNELS)
JOBS = tuple(f"werewolves-pull@{channel}.service" for channel in CHANNELS)
PULL = ("werewolves-pull@.service", "werewolves-pull@.timer")
FILES = frozenset({"ca.pem", "cert.pem", "key.pem", "recipient.key",
                   "serve.py", "pull.py", "payload.py", "delivery.py", "channel.service", *PULL})
CLIPS = ("night.wav", "bear-growl.mp3", "wolf-howl.mp3")


def systemctl(*args, check=True):
    return subprocess.run(["systemctl", *args], stdout=subprocess.DEVNULL,
                          stderr=subprocess.DEVNULL if "cat" in args else None, check=check).returncode


def site(channel):
    return STATE / f"werewolves-{channel}"


def account(channel, *, create=False):
    name = "wwfetch-" + channel
    description = "Werewolves preview updater"
    try:
        user = pwd.getpwnam(name)
    except KeyError:
        if not create:
            raise
        subprocess.run(["useradd", "--system", "--user-group", "--no-create-home",
                        "--home-dir", "/nonexistent", "--shell", "/usr/sbin/nologin",
                        "--comment", description, name], check=True)
        user = pwd.getpwnam(name)
    if (not user.pw_uid or not user.pw_gid or user.pw_gecos != description
            or user.pw_shell != "/usr/sbin/nologin" or user.pw_dir != "/nonexistent"):
        raise ValueError("Unexpected local account")
    return user


def control(action, channel):
    if action == "poll":
        systemctl("start", f"werewolves-pull@{channel}.service")
        action = "status"
    # Even local recovery reads mutable application state. Drop all privileges
    # before entering the trusted CLI, with no updater secrets in its environment.
    user = account(channel)
    subprocess.run(["/usr/bin/python3", "-IB", ROOT / "live/pull.py", action, channel],
                   user=user.pw_uid, group=user.pw_gid, extra_groups=(), cwd=site(channel),
                   env={"PATH": "/usr/bin:/bin"}, check=True)


def check_binding(runtime, ip):
    address, port, interface = (runtime / "binding").read_text().split()
    if (ip, port) != (address, "8443") or not re.fullmatch("zt[a-z0-9]+", interface):
        raise ValueError("Use the existing main ZeroTier address on port 8443")
    return interface


def check_network(ip, interface, first):
    devices = json.loads(subprocess.check_output(["ip", "-j", "-4", "addr", "show", "dev", interface]))
    if not any(info["local"] == ip for device in devices for info in device["addr_info"]):
        raise ValueError("Address is not assigned to the existing ZeroTier interface")
    if first:
        with socket.socket() as test:
            test.bind((ip, 8444))


def stage(runtime, ip, interface, old, request):
    files = request["files"]
    if set(files) != FILES:
        raise ValueError("Unexpected installation files")
    issuer = hashlib.sha256(ssl.PEM_cert_to_DER_cert(files["ca.pem"])).hexdigest()
    if issuer != request["issuer"] or issuer != (old / "issuer").read_text():
        raise ValueError("Use the original authority")
    for name, content in files.items():
        if name.endswith(".py"):
            compile(content, name, "exec")
        path = runtime / name
        path.write_text(content)
        if name in ("key.pem", "recipient.key"):
            path.chmod(0o600)
    ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(
        runtime / "cert.pem", runtime / "key.pem")
    for args in (["verify", "-x509_strict", "-purpose", "sslserver", "-verify_ip", ip,
                  "-CAfile", "ca.pem", "-no-CApath", "-no-CAstore", "cert.pem"],
                 ["rsa", "-in", "recipient.key", "-check", "-noout"]):
        subprocess.run(["openssl", *args], cwd=runtime, stdin=subprocess.DEVNULL,
                       stdout=subprocess.DEVNULL, check=True)
    (runtime / "issuer").write_text(issuer)
    (runtime / "binding").write_text(f"{ip} 8443 {interface}")
    for channel, service, port in zip(CHANNELS, SERVICES, ("8443", "8444")):
        unit = (files["channel.service"].replace("@CHANNEL@", channel).replace("@ADDRESS@", ip)
                .replace("@PORT@", port).replace("@INTERFACE@", interface))
        (runtime / service).write_text(unit)


def migrate(staging):
    # Copy only the two selected static trees. The old server, keys and unit
    # remain root-owned and never enter an updater-writable directory.
    current = os.readlink(ROOT / "current")
    main = staging / "main"
    main.mkdir()
    (staging / "feature").mkdir()

    def copy_release(target):
        source = ROOT / target / "wwwroot"
        if (not re.fullmatch(r"releases/[a-f0-9]{7,40}-[a-z0-9_]+", target)
                or source.resolve(strict=True) != source):
            raise ValueError("Unsafe existing release")
        folder = main / target
        # Keep the original and gzip bytes. Rollback on the Pi can verify
        # both with the standard library, which has no Brotli decoder.
        shutil.copytree(source, folder / "wwwroot", symlinks=True, ignore=shutil.ignore_patterns("*.br"))
        if not (folder / "wwwroot/index.html").is_file():
            raise ValueError("Missing existing site")

    copy_release(current)
    previous = ROOT / current / "previous"
    if previous.is_file():
        target = previous.read_text()
        copy_release(target)
        (main / current / "previous").write_text(target)
    if any(path.is_symlink() for path in main.rglob("*")):
        raise ValueError("Linked existing file")
    for channel in CHANNELS:
        folder = staging / channel
        user = account(channel, create=True)
        for path in [folder, *folder.rglob("*")]:
            os.chown(path, user.pw_uid, user.pw_gid)
    (main / "current").symlink_to(current)


def check_install(first, old):
    # Never adopt another service, a linked unit or an existing content tree.
    for name in (*SERVICES, *PULL, *JOBS, *TIMERS):
        unit = SYSTEM / name
        if first and name != SERVICES[0]:
            if os.path.lexists(unit) or not systemctl("cat", name, check=False):
                raise ValueError("Another service already occupies the preview unit name")
        elif name in JOBS or name in TIMERS:
            if os.path.lexists(unit):
                raise ValueError("Unexpected systemd instance override")
        elif unit.is_symlink() or unit.read_bytes() != (old / ("unit" if first else name)).read_bytes():
            raise ValueError("Existing service is not managed by this installer")
    for channel in CHANNELS:
        path = site(channel)
        if path.is_symlink() or (path.exists() if first else not path.is_dir()):
            raise ValueError("Unexpected preview state directory")
        if not first and path.stat().st_uid != account(channel).pw_uid:
            raise ValueError("Unexpected preview state owner")


def activate(first, runtime, staging, scratch, units):
    # Prepare the unit backups and both pointer values before the first live edit.
    live = ROOT / "live"
    (scratch / "next").symlink_to(runtime.name)
    if not first:
        (scratch / "restore").symlink_to(os.readlink(live))
    for name in (*SERVICES, *PULL):
        shutil.copyfile(runtime / name, units / name)
        if (SYSTEM / name).exists():
            os.link(SYSTEM / name, units / ("old-" + name))
    started = False
    moved = []
    try:
        if first:
            for channel in CHANNELS:
                (staging / channel).rename(site(channel))
                moved.append(channel)
            (ROOT / ".managed").rename(ROOT / ".channels")
        else:
            systemctl("stop", *TIMERS)
            systemctl("stop", *JOBS)
        (scratch / "next").replace(live)
        for name in (*SERVICES, *PULL):
            (units / name).replace(SYSTEM / name)
        started = True
        systemctl("daemon-reload")
        systemctl("enable", *SERVICES, *TIMERS)
        systemctl("restart", *SERVICES)
        systemctl("start", *TIMERS)
    except BaseException:
        if first and started:
            systemctl("disable", "--now", SERVICES[1], *TIMERS, check=False)
        for name in (*SERVICES, *PULL):
            backup = units / ("old-" + name)
            if backup.exists():
                backup.replace(SYSTEM / name)
            elif not (units / name).exists():
                (SYSTEM / name).unlink()
        if first:
            live.unlink(missing_ok=True)
            if (ROOT / ".channels").exists():
                (ROOT / ".channels").rename(ROOT / ".managed")
            for channel in moved:
                site(channel).rename(staging / channel)
        else:
            (scratch / "restore").replace(live)
        if started:
            systemctl("daemon-reload")
            systemctl("restart", *(SERVICES[:1] if first else SERVICES))
        if not first:
            systemctl("start", *TIMERS)
        raise


def install(first, ip, old, interface, request):
    check_network(ip, interface, first)
    check_install(first, old)
    runtime = Path(tempfile.mkdtemp(dir=ROOT, prefix="runtime-"))
    try:
        stage(runtime, ip, interface, old, request)
        audio = old.parent / "wwwroot/Audio" if first else old / "audio"
        for name in CLIPS:
            path = audio / name
            if path.is_file():
                if path.resolve(strict=True) != path:
                    raise ValueError("Linked local recording")
                (runtime / "audio").mkdir(exist_ok=True)
                shutil.copyfile(path, runtime / "audio" / name)
        runtime.chmod(0o755)
        with tempfile.TemporaryDirectory(dir=STATE) as state, \
                tempfile.TemporaryDirectory(dir=ROOT) as scratch, \
                tempfile.TemporaryDirectory(dir=SYSTEM) as units:
            if first:
                migrate(Path(state))
            activate(first, runtime, Path(state), Path(scratch), Path(units))
    except BaseException:
        if (ROOT / "live").resolve() != runtime:
            shutil.rmtree(runtime)
        raise
    if not first:
        shutil.rmtree(old, ignore_errors=True)
    for channel in CHANNELS:
        if systemctl("start", f"werewolves-pull@{channel}.service", check=False):
            print(f"{channel} poll failed, timer will retry", file=sys.stderr)
        control("status", channel)


def run(action, channel, ip):
    if channel not in CHANNELS or action not in ("install", "poll", "pause", "resume", "rollback", "status"):
        raise ValueError("Unsupported channel or action")
    if ROOT.is_symlink() or not (ROOT / ".lock").is_file():
        raise ValueError("Expected the existing private preview")
    with (ROOT / ".lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        first = (ROOT / ".managed").is_file()
        if first:
            if action != "install" or os.path.lexists(ROOT / ".channels") or os.path.lexists(ROOT / "live"):
                raise ValueError("Expected a managed installation")
            target = os.readlink(ROOT / "current")
            if not re.fullmatch(r"releases/[a-f0-9]{7,40}-[a-z0-9_]+", target):
                raise ValueError("Invalid legacy release")
            old = ROOT / target / "runtime"
        else:
            target = os.readlink(ROOT / "live")
            if not (ROOT / ".channels").is_file() or not re.fullmatch("runtime-[a-z0-9_]+", target):
                raise ValueError("Unexpected preview runtime")
            old = ROOT / target
        if old.resolve(strict=True) != old:
            raise ValueError("Linked runtime directory")
        interface = check_binding(old, ip)
        if action == "install":
            install(first, ip, old, interface, json.load(sys.stdin))
        else:
            control(action, channel)


if __name__ == "__main__":
    os.umask(0o022)
    try:
        run(*sys.argv[1:])
    except subprocess.CalledProcessError as error:
        sys.exit(f"{error.cmd[0]} failed with status {error.returncode}")
    except (OSError, KeyError, ValueError) as error:
        sys.exit(str(error))
