"""Unprivileged Pi updates. Each channel owns one content directory and lock."""

from contextlib import contextmanager
import fcntl
import json
import os
from pathlib import Path
import re
import shutil
import sys
import tempfile


ROOT = Path(__file__).resolve().parent
if __name__ == "__main__":
    sys.path.insert(0, str(ROOT))  # Trusted siblings only under python3 -IB.

import delivery
import payload


RELEASE = re.compile(r"releases/[a-f0-9]{7,40}-[a-z0-9_]+")
PULLED = re.compile(r"[a-f0-9]{12}-pull_[a-z0-9_]{8}")


def target(site, name):
    # Accept both the installer's imported releases and our own. Never follow
    # a release directory link outside this channel, even on manual recovery.
    path = site / name
    if not RELEASE.fullmatch(name) or path.resolve(strict=True) != path:
        raise ValueError("Invalid release path")
    return path


def identity(release, channel):
    encoded = delivery.canonical(release)
    if release["channel"] != channel:
        raise ValueError("Wrong channel")
    return encoded


def metadata(path, channel):
    if path.is_symlink():
        raise ValueError("Linked release metadata")
    if path.exists():
        release = json.loads(path.read_text())
        identity(release, channel)
        return release


def release_info(path, channel):
    if path:
        info = metadata(path / "release.json", channel)
        if info and path.name.split("-")[0] != info["sha"][:12]:
            raise ValueError("Mismatched release identity")
        if not info and (PULLED.fullmatch(path.name) or channel != "main"):
            raise ValueError("Missing release identity")
        return info


def version(release):
    return release["run_number"], release["attempt"]


@contextmanager
def workspace(site):
    with tempfile.TemporaryDirectory(dir=site, prefix=".pull-", ignore_cleanup_errors=True) as scratch:
        work = Path(scratch)
        (work / ".werewolves-pull").touch()
        yield work


def recover(site):
    # A kill can bypass TemporaryDirectory cleanup. Only the lock holder can
    # remove marked downloads and an abandoned switch inside this channel.
    for path in site.glob(".pull-*"):
        if not path.is_symlink() and (path / ".werewolves-pull").is_file():
            shutil.rmtree(path)


def switch(site, release, current, work, verify):
    index = release / "wwwroot/index.html"
    if index.resolve(strict=True) != index or not index.is_file() or not index.stat().st_size:
        raise ValueError("Missing or linked site")
    if current:
        previous = work / "previous"
        previous.write_text(str(current.relative_to(site)))
        previous.replace(release / "previous")
    pending = work / "next"
    pending.symlink_to(release.relative_to(site))
    if verify:
        verify()
    pending.replace(site / "current")


def prune(site, current):
    keep = {current}
    if current and (current / "previous").exists():
        keep.add(target(site, (current / "previous").read_text()))
    for path in (site / "releases").iterdir():
        if (path not in keep and PULLED.fullmatch(path.name)
                and not path.is_symlink() and (path / "release.json").is_file()):
            shutil.rmtree(path, ignore_errors=True)


def poll(site, channel, current, credentials, audio):
    releases = site / "releases"
    if releases.is_symlink():
        raise ValueError("Linked releases directory")
    releases.mkdir(exist_ok=True)
    prune(site, current)
    release = delivery.latest(channel, credentials)
    if release is None:
        return current
    encoded = identity(release, channel)
    watermark = site / "latest.json"
    highest = metadata(watermark, channel)
    active = release_info(current, channel)
    if active and (not highest or version(highest) < version(active)):
        raise ValueError("Missing or stale update history")
    if highest and version(release) <= version(highest):
        if version(release) < version(highest):
            return current
        if release != highest:
            raise ValueError("Conflicting identities for the same run")
        if active == release:
            return current

    with workspace(site) as work:
        archive = work / "site.zip"
        delivery.download(release, credentials, archive)
        if release != highest:
            # Only a verified download can advance the channel. A failed
            # activation can then retry this exact run, never an older one.
            pending = work / "latest"
            pending.write_bytes(encoded)
            pending.replace(watermark)
        path = Path(tempfile.mkdtemp(dir=releases, prefix=release["sha"][:12] + "-pull_"))
        try:
            (path / "release.json").write_bytes(encoded)
            payload.unpack(archive, path / "wwwroot", channel, audio)
            path.chmod(0o755)
            switch(site, path, current, work, lambda: delivery.confirm(release, credentials))
        except BaseException:
            if (site / "current").resolve() != path:
                shutil.rmtree(path, ignore_errors=True)
            raise
    prune(site, path)
    return path


def run(action: str, channel: str, site: Path, credentials: Path, audio: Path | None) -> str:
    if channel not in ("main", "feature") or action not in ("poll", "pause", "resume", "rollback", "status"):
        raise ValueError("Unknown channel or action")
    with (site / ".lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        pointer = site / "current"
        if not pointer.is_symlink() and pointer.exists():
            raise ValueError("Unmanaged current release")
        current = target(site, os.readlink(pointer)) if pointer.is_symlink() else None
        paused = site / "paused"
        if action == "pause":
            paused.touch()
        elif action == "resume":
            paused.unlink(missing_ok=True)
        elif action == "rollback":
            if not current:
                raise ValueError("No current release")
            previous = target(site, (current / "previous").read_text())
            release_info(previous, channel)
            payload.validate_installed(previous / "wwwroot", channel)
            paused.touch()
            with workspace(site) as work:
                switch(site, previous, current, work, None)
            current = previous
        elif action == "poll" and not paused.exists():
            recover(site)
            current = poll(site, channel, current, credentials, audio)

        sha = branch = "none"
        if current:
            release = release_info(current, channel)
            sha = release["sha"] if release else current.name.split("-")[0]
            branch = release["branch"] if release else "legacy"
        return f"{channel} current={sha} branch={branch} paused={'yes' if paused.exists() else 'no'}"


if __name__ == "__main__":
    try:
        action, channel = sys.argv[1:]
        audio = ROOT / "audio"
        credentials = Path(os.environ["CREDENTIALS_DIRECTORY"]) if action == "poll" else Path("/dev/null")
        print(run(action, channel, Path.cwd(), credentials, audio if audio.exists() else None))
    except Exception as error:
        sys.exit(f"Preview action failed ({type(error).__name__})")
