"""Transfer only the silent PWA. Rebuild the offline inventory and gzip files on the Pi."""

import base64
import gzip
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import struct
import tempfile
import zipfile
import zlib

from serve import PATH, TYPES


CLIPS = {"Audio/night.wav", "Audio/wolf-howl.mp3", "Audio/bear-growl.mp3"}
MANIFEST = "service-worker-assets.js"
WORKER = "service-worker.js"
APP = "manifest.webmanifest"
REQUIRED = {"index.html", APP, "_framework/dotnet.js", "_framework/blazor.webassembly.js"}
WEB_ASSETS = {
    "icon.svg", "preview.css", "preview.js", "device.js", "screening-worker.js", "screening.js",
    "_content/Werewolves.Client.Shared/css/app.css", "_content/Werewolves.Client.Shared/css/design-tokens.css",
    "_content/Werewolves.Client.Shared/hold-gesture.js", "_content/Werewolves.Client.Shared/roster-drag.js",
}
# The SDK inserts content fingerprints before the extension.
FRAMEWORK = {
    "dotnet.native.wasm", "dotnet.native.js", "dotnet.runtime.js",
    "Werewolves.Client.Web.wasm", "Werewolves.Client.Shared.wasm",
    "Werewolves.Core.StateModels.wasm", "Werewolves.Core.GameLogic.wasm",
    "pt-PT/Werewolves.Client.Shared.resources.wasm", "pt-PT/Werewolves.Core.StateModels.resources.wasm",
}
MAX_ARCHIVE = 32 * 1024 * 1024
MAX_EXPANDED = 64 * 1024 * 1024
MAX_FILES = 512
MAX_PATH = 200
METADATA = {MANIFEST, WORKER, APP}


def _unique(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("Duplicate JSON key")
    return result


def _invalid_constant(_):
    raise ValueError("Invalid JSON number")


def inventory(manifest, worker):
    assets, script, _ = _inventory(manifest, worker)
    return assets, script


def _inventory(manifest, worker):
    """Parse the SDK's data assignment, never evaluating code from a build."""
    match = re.fullmatch(r"\s*self\.assetsManifest\s*=\s*(\{.*\})\s*;\s*",
                         manifest.decode("utf-8-sig"), re.DOTALL)
    if not match:
        raise ValueError("Expected a published .NET service worker inventory")
    data = json.loads(match[1], object_pairs_hook=_unique, parse_constant=_invalid_constant)
    version = data.get("version")
    if (not isinstance(version, str) or not re.fullmatch(r"[a-zA-Z0-9+/=_-]{1,64}", version)
            or not isinstance(data.get("assets"), list)):
        raise ValueError("Missing version or assets")
    header = f"/* Manifest version: {version} */"
    script = worker.decode("utf-8-sig")
    if not script.startswith(header):
        raise ValueError("Worker and manifest versions do not match")
    return data["assets"], script[len(header):], version


def _name(name):
    if (not isinstance(name, str) or len(name) > MAX_PATH or not PATH.fullmatch(name)
            or name.lower().startswith("audio/") or Path(name).suffix not in TYPES
            or Path(name).suffix in (".mp3", ".wav")):
        raise ValueError("Unsafe path or unsupported silent asset")


def _size(name, size):
    limit = 256 * 1024 if name in METADATA else 16 * 1024 * 1024
    if name.endswith(".gz"):
        limit = MAX_ARCHIVE  # An incompressible asset can expand slightly.
    if not 0 < size <= limit:
        raise ValueError("Missing, empty or oversized asset")


def _local(root, name):
    path = root / name
    if not path.is_file() or path.resolve() != path:
        raise ValueError("Missing or linked local asset")
    _size(name, path.stat().st_size)
    return path


def _integrity(digest):
    return "sha256-" + base64.b64encode(digest.digest()).decode()


def _catalog(metadata, channel, *, installed=False):
    assets, script, version = _inventory(metadata[MANIFEST], metadata[WORKER])
    if len(assets) + 2 > MAX_FILES + (len(CLIPS) if installed else 0) or MANIFEST not in script:
        raise ValueError("Oversized inventory or missing offline worker")
    hashes = {}
    for asset in assets:
        if not isinstance(asset, dict) or set(asset) != {"url", "hash"}:
            raise ValueError("Invalid asset declaration")
        name = asset["url"]
        if not (installed and isinstance(name, str) and name in CLIPS):
            _name(name)
        if name in hashes or name in (WORKER, MANIFEST):
            raise ValueError("Duplicate asset")
        hashes[name] = asset["hash"]
    framework = {re.sub(r"\.[a-zA-Z0-9_-]+(?=\.(?:js|wasm)$)", "", name.removeprefix("_framework/"))
                 for name in hashes if name.startswith("_framework/")}
    if not (REQUIRED | WEB_ASSETS) <= hashes.keys() or not FRAMEWORK <= framework:
        raise ValueError("Incomplete published WebAssembly app")
    if hashes[APP] != _integrity(hashlib.sha256(metadata[APP])):
        raise ValueError("Damaged web manifest")
    _check_app(metadata[APP], hashes, channel)
    return hashes, script, version


def _check_app(data, hashes, channel):
    app = json.loads(data.decode("utf-8-sig"), object_pairs_hook=_unique, parse_constant=_invalid_constant)
    if not isinstance(app, dict) or channel not in ("main", "feature"):
        raise ValueError("Invalid manifest or delivery channel")
    for field in ("name", "short_name"):
        label = app.get(field)
        if not isinstance(label, str) or not label.strip() or ("Testes" in label) != (channel == "feature"):
            raise ValueError("Manifest identity does not match the delivery channel")
    icons = app.get("icons")
    if (any(app.get(key) != "/" for key in ("id", "scope", "start_url"))
            or app.get("display") != "standalone" or not isinstance(icons, list)
            or not all(isinstance(icon, dict) and isinstance(icon.get("src"), str) and icon["src"] in hashes
                       for icon in icons)
            or not {"icon-192.png", "icon-512.png"} <= {icon["src"] for icon in icons}):
        raise ValueError("Missing installable app identity or icons")


def _digest(source, name, size, target=None):
    digest = hashlib.sha256()
    copied = 0
    while block := source.read(64 * 1024):
        if copied == 0 and name.endswith(".wasm") and not block.startswith(b"\0asm\1\0\0\0"):
            raise ValueError("Invalid WebAssembly image")
        copied += len(block)
        if copied > size:
            raise ValueError("Unexpected asset length")
        if target is not None:
            target.write(block)
        digest.update(block)
    if copied != size:
        raise ValueError("Incomplete asset")
    return _integrity(digest)


def pack(wwwroot: Path, archive: Path, channel: str):
    if wwwroot.is_symlink() or archive.exists() or archive.is_symlink():
        raise ValueError("Expected a local site and a new archive")
    root = wwwroot.resolve(strict=True)
    metadata = {name: _local(root, name).read_bytes() for name in METADATA}
    hashes, _, _ = _catalog(metadata, channel)
    total = sum(map(len, metadata.values()))
    with tempfile.TemporaryDirectory(dir=archive.parent) as temp:
        path = Path(temp, "site.zip")
        with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED, compresslevel=1) as package:
            for name in sorted(metadata):
                package.writestr(name, metadata[name])
            for name in sorted(hashes.keys() - METADATA):
                file = _local(root, name)
                size = file.stat().st_size
                total += size
                if total > MAX_EXPANDED:
                    raise ValueError("Oversized site")
                with file.open("rb") as src, package.open(name, "w") as dst:
                    if _digest(src, name, size, dst) != hashes[name]:
                        raise ValueError("Damaged asset")
        if path.stat().st_size > MAX_ARCHIVE:
            raise ValueError("Oversized package")
        os.link(path, archive)


def _check_directory(source):
    # Bound ZipInfo allocation *before* opening the ZIP. pack emits ordinary,
    # single-disk ZIPs without a comment, ZIP64 locator or extra fields.
    size = source.seek(0, os.SEEK_END)
    if not 42 <= size <= MAX_ARCHIVE:
        raise ValueError("Incomplete or oversized package")
    source.seek(-42, os.SEEK_END)
    locator = source.read(20)
    signature, disk, start, count, total, length, offset, comment = struct.unpack("<4s4H2IH", source.read(22))
    if (signature != b"PK\x05\x06" or locator.startswith(b"PK\x06\x07") or disk or start or comment
            or not 0 < count == total <= MAX_FILES or length > MAX_FILES * (46 + MAX_PATH)
            or offset + length + 22 != size):
        raise ValueError("Invalid or oversized ZIP directory")
    return count


def _extract(source, root, channel):
    count = _check_directory(source)
    with zipfile.ZipFile(source) as package:
        names = set()
        total = 0
        for entry in package.infolist():
            name = entry.filename
            _name(name)
            _size(name, entry.file_size)
            total += entry.file_size
            if (name in names or entry.orig_filename != name or total > MAX_EXPANDED
                    or entry.flag_bits or entry.comment or entry.extra or entry.external_attr & 0x10
                    or stat.S_IFMT(entry.external_attr >> 16) not in (0, stat.S_IFREG)
                    or entry.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED)):
                raise ValueError("Unexpected ZIP entry")
            names.add(name)
        if len(names) != count or not METADATA <= names:
            raise ValueError("Incomplete package")
        # ZipFile.read() asks zlib for all output in one call. Bound even the
        # metadata reads in case the declared expansion size is incorrect.
        metadata = {}
        for name in METADATA:
            size = package.getinfo(name).file_size
            with package.open(name) as entry:
                metadata[name] = entry.read(size)
            if len(metadata[name]) != size:
                raise ValueError("Incomplete PWA metadata")
        hashes, script, _ = _catalog(metadata, channel)
        if names != hashes.keys() | METADATA:
            raise ValueError("Package contents do not match the declared site")
        (root / APP).write_bytes(metadata[APP])
        for name in hashes.keys() - METADATA:
            path = root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            with package.open(name) as src, path.open("xb") as dst:
                if _digest(src, name, package.getinfo(name).file_size, dst) != hashes[name]:
                    raise ValueError("Damaged asset")
    return hashes, script


def _version(hashes, script):
    assets = [{"url": name, "hash": digest} for name, digest in sorted(hashes.items())]
    return assets, hashlib.sha256((json.dumps(assets) + script).encode()).hexdigest()[:24]


def _finish(root, hashes, script, audio):
    if audio is not None:
        if audio.is_symlink() or not audio.is_dir():
            raise ValueError("Expected a local audio directory")
        audio = audio.resolve()
        for name in CLIPS:
            file = audio / Path(name).name
            if not file.exists() and not file.is_symlink():
                continue
            file = _local(audio, file.name)
            (root / name).parent.mkdir(exist_ok=True)
            with file.open("rb") as src, (root / name).open("xb") as dst:
                hashes[name] = _digest(src, name, file.stat().st_size, dst)

    assets, version = _version(hashes, script)
    data = json.dumps({"version": version, "assets": assets})
    (root / MANIFEST).write_text(f"self.assetsManifest = {data};\n", encoding="utf-8")
    (root / WORKER).write_text(f"/* Manifest version: {version} */{script}", encoding="utf-8")
    for name in hashes.keys() | {MANIFEST, WORKER}:
        path = root / name
        if name in CLIPS or name.endswith(".png") or path.stat().st_size < 1024:
            continue
        with path.open("rb") as src, gzip.GzipFile(str(path) + ".gz", "xb", compresslevel=1, mtime=0) as dst:
            shutil.copyfileobj(src, dst, 64 * 1024)


def unpack(archive: Path, wwwroot: Path, channel: str, audio: Path | None = None):
    if archive.is_symlink() or not archive.is_file() or wwwroot.exists() or wwwroot.is_symlink():
        raise ValueError("Expected a regular package and a new site")
    with tempfile.TemporaryDirectory(dir=wwwroot.parent) as temp:
        root = Path(temp, "wwwroot")
        root.mkdir()
        try:
            with archive.open("rb") as source:
                hashes, script = _extract(source, root, channel)
        except (zipfile.BadZipFile, EOFError, zlib.error, NotImplementedError, struct.error) as error:
            raise ValueError("Corrupt or unsupported package") from error
        _finish(root, hashes, script, audio)
        root.rename(wwwroot)


def validate_installed(wwwroot: Path, channel: str) -> None:
    """Recheck a retained site before offline rollback, including negotiable encodings."""
    if wwwroot.is_symlink() or not wwwroot.is_dir():
        raise ValueError("Missing or linked site")
    root = wwwroot.resolve()
    metadata = {name: _local(root, name).read_bytes() for name in METADATA}
    hashes, script, version = _catalog(metadata, channel, installed=True)
    # Migrated sites have an SDK version and a second copy of the worker.
    # New releases bind both worker and inventory to a single content hash.
    if len(version) == 8:
        if channel != "main" or not (root / (WORKER + ".gz")).is_file():
            raise ValueError("Missing original SDK worker copy")
    elif version != _version(hashes, script)[1]:
        raise ValueError("Damaged worker or asset inventory")
    for name in (WORKER, MANIFEST):
        hashes[name] = _integrity(hashlib.sha256(metadata[name]))

    # Only inventory files and their verified gzip variants may be served.
    # The migration drops legacy Brotli copies, which the Pi cannot verify.
    allowed = hashes.keys() | {name + ".gz" for name in hashes}
    folders = {parent for name in hashes for parent in Path(name).parents}
    for folder in folders:
        directory = root / folder
        if directory.resolve() != directory or not directory.is_dir():
            raise ValueError("Missing or linked asset directory")
        for path in directory.iterdir():
            relative = path.relative_to(root)
            if path.is_symlink() or (relative not in folders and str(relative) not in allowed):
                raise ValueError("Linked or unexpected file in retained site")

    total = 0
    for name, expected in hashes.items():
        path = _local(root, name)
        size = path.stat().st_size
        if name not in CLIPS:
            total += size
            if total > MAX_EXPANDED:
                raise ValueError("Oversized site")
        with path.open("rb") as source:
            if _digest(source, name, size) != expected:
                raise ValueError("Damaged retained asset")
        if (root / (name + ".gz")).exists():
            encoded = _local(root, name + ".gz")
            try:
                with gzip.open(encoded, "rb") as source:
                    if _digest(source, name, size) != expected:
                        raise ValueError("Incorrect compressed asset")
            except (gzip.BadGzipFile, EOFError, zlib.error) as error:
                raise ValueError("Damaged compressed asset") from error
