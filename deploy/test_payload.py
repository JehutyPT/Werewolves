"""Exercise the delivery format at both ends using real ZIPs and staged static sites."""

import base64
import gzip
import hashlib
import json
from pathlib import Path
import stat
import tempfile
import unittest
import warnings
import zipfile

from payload import pack, unpack, validate_installed


INVENTORY = "service-worker-assets.js"
WORKER = "service-worker.js"
WEB = "manifest.webmanifest"
WASM = "_framework/dotnet.native.abc.wasm"


def integrity(data):
    return "sha256-" + base64.b64encode(hashlib.sha256(data).digest()).decode()


def parse_inventory(data):
    return json.loads(data.strip().removeprefix("self.assetsManifest = ").removesuffix(";"))


def fixture(directory, channel="main", **overrides):
    """Write a small silent SDK-style publish, including stale, unlisted encodings."""
    suffix = " Testes" if channel == "feature" else ""
    app = {"name": "Moderador" + suffix, "short_name": "Lobos" + suffix,
           "id": "/", "scope": "/", "start_url": "/", "display": "standalone",
           "icons": [{"src": f"icon-{size}.png", "sizes": f"{size}x{size}", "type": "image/png"}
                     for size in (192, 512)]}
    files = {
        WEB: json.dumps(app).encode(), "index.html": b"<body>app</body>",
        "icon-192.png": b"small", "icon-512.png": b"large",
        "icon.svg": b"<svg/>", "preview.css": b"body{}",
        "_content/Werewolves.Client.Shared/css/app.css": b"body{}",
        "_content/Werewolves.Client.Shared/css/design-tokens.css": b":root{}",
        "_content/Werewolves.Client.Shared/hold-gesture.js": b"hold()",
        "_content/Werewolves.Client.Shared/roster-drag.js": b"drag()",
        "preview.js": b"register()", "device.js": b"play()",
        "screening-worker.js": b"postMessage('ready')", "screening.js": b"screen()",
        "_framework/dotnet.js": b"export {}", "_framework/blazor.webassembly.js": b"boot()",
        "_framework/dotnet.native.abc.js": b"native()", "_framework/dotnet.runtime.abc.js": b"run()",
        WASM: b"\0asm\1\0\0\0" + b"x" * 2048,
    }
    for assembly in ("Werewolves.Client.Web", "Werewolves.Client.Shared", "Werewolves.Core.StateModels",
                     "Werewolves.Core.GameLogic", "pt-PT/Werewolves.Client.Shared.resources",
                     "pt-PT/Werewolves.Core.StateModels.resources"):
        files[f"_framework/{assembly}.abc.wasm"] = b"\0asm\1\0\0\0"
    files.update(overrides)
    assets = []
    for name, data in files.items():
        file = directory / name
        file.parent.mkdir(exist_ok=True, parents=True)
        file.write_bytes(data)
        assets.append({"url": name, "hash": integrity(data)})
    inventory = json.dumps({"version": "test1234", "assets": assets})
    (directory / INVENTORY).write_text(f"self.assetsManifest = {inventory};\n")
    # The actual published worker is large enough for legacy gzip generation.
    (directory / WORKER).write_text('/* Manifest version: test1234 */\nimportScripts("./service-worker-assets.js");\n'
                                    + "// worker\n" * 110)
    (directory / (WASM + ".gz")).write_bytes(b"stale")
    (directory / (WASM + ".br")).write_bytes(b"stale")
    (directory / "unrelated.txt").write_text("private")


class PayloadTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.site = self.root / "source"
        self.archive = self.root / "app.zip"
        self.dest = self.root / "wwwroot"
        fixture(self.site)

    def installed(self, dest, channel, audio=None):
        unpack(self.archive, dest, channel, audio)
        validate_installed(dest, channel)
        inventory = parse_inventory((dest / INVENTORY).read_text())
        version = inventory["version"]
        self.assertEqual((dest / WORKER).read_text().splitlines()[0], f"/* Manifest version: {version} */")
        for asset in inventory["assets"]:
            self.assertEqual(integrity((dest / asset["url"]).read_bytes()), asset["hash"])
        for path in dest.rglob("*.gz"):
            self.assertEqual(gzip.decompress(path.read_bytes()), path.with_suffix("").read_bytes())
        self.assertTrue((dest / (WASM + ".gz")).is_file())
        self.assertFalse((dest / (WASM + ".br")).exists())
        return version, {asset["url"] for asset in inventory["assets"]}

    def test_silent_transfer_and_local_recordings_have_complete_distinct_offline_inventories(self):
        audio = self.root / "local"
        audio.mkdir()
        (audio / "night.wav").write_bytes(b"recording")
        (audio / "other.wav").write_bytes(b"private")
        pack(self.site, self.archive, "main")
        with zipfile.ZipFile(self.archive) as source:
            names = set(source.namelist())
        silent, assets = self.installed(self.dest, "main")
        self.assertEqual(names, assets | {WORKER, INVENTORY})
        self.assertFalse(any(name.endswith((".wav", ".mp3", ".gz", ".br", ".txt")) for name in names))
        with_audio, full = self.installed(self.root / "local1", "main", audio)
        self.assertEqual(full, assets | {"Audio/night.wav"})
        self.assertEqual((self.root / "local1/Audio/night.wav").read_bytes(), b"recording")
        self.assertNotEqual(silent, with_audio)
        self.assertEqual((with_audio, full), self.installed(self.root / "local2", "main", audio))
        (audio / "night.wav").write_bytes(b"edited")
        self.assertNotEqual(with_audio, self.installed(self.root / "local3", "main", audio)[0])

    def test_worker_only_change_gets_its_own_cache(self):
        pack(self.site, self.archive, "main")
        original, assets = self.installed(self.dest, "main")
        with (self.site / WORKER).open("a") as script:
            script.write("self.addEventListener('activate', () => {});\n")
        self.archive = self.root / "new.zip"
        pack(self.site, self.archive, "main")
        updated, same_assets = self.installed(self.root / "updated", "main")
        self.assertEqual(assets, same_assets)
        self.assertNotEqual(original, updated)

    def test_rollback_rejects_corruption_and_links_including_compressed_assets_and_clips(self):
        pack(self.site, self.archive, "main")
        clips = self.root / "clips"
        clips.mkdir()
        (clips / "wolf-howl.mp3").write_bytes(b"recording")
        unpack(self.archive, self.dest, "main", clips)
        validate_installed(self.dest, "main")
        with self.assertRaises(ValueError):
            validate_installed(self.dest, "feature")
        # A pulled site must still authenticate the worker if gzip is absent.
        (self.dest / (WORKER + ".gz")).unlink()
        validate_installed(self.dest, "main")
        for name in (WORKER, INVENTORY, WEB, WASM, "screening-worker.js", "Audio/wolf-howl.mp3"):
            path = self.dest / name
            with self.subTest(name=name):
                saved = self.root / "saved"
                path.rename(saved)
                with self.assertRaises(ValueError):
                    validate_installed(self.dest, "main")
                path.symlink_to(saved)
                with self.assertRaises(ValueError):
                    validate_installed(self.dest, "main")
                path.unlink()
                path.write_bytes(saved.read_bytes() + b"bad")
                with self.assertRaises(ValueError):
                    validate_installed(self.dest, "main")
                saved.replace(path)
        gz = self.dest / (WASM + ".gz")
        same_length = (self.dest / WASM).read_bytes()[:-1] + b"y"
        for content in (gz.read_bytes()[:-2], gzip.compress(same_length), gzip.compress(b"x" * 65536)):
            gz.write_bytes(content)
            with self.assertRaises(ValueError):
                validate_installed(self.dest, "main")
        gz.unlink()
        validate_installed(self.dest, "main")
        (self.dest / (WASM + ".br")).write_bytes(b"unchecked")
        with self.assertRaises(ValueError):
            validate_installed(self.dest, "main")

    def test_legacy_sdk_worker_with_local_audio_and_gzip_can_be_selected(self):
        fixture(self.dest, **{"Audio/night.wav": b"local"})
        for name in ("unrelated.txt", WASM + ".br", WASM + ".gz"):
            (self.dest / name).unlink()
        for name in (WORKER, INVENTORY, WASM):
            (self.dest / (name + ".gz")).write_bytes(gzip.compress((self.dest / name).read_bytes()))
        validate_installed(self.dest, "main")
        copy = self.dest / (WORKER + ".gz")
        copy.unlink()
        with self.assertRaises(ValueError):
            validate_installed(self.dest, "main")
        copy.write_bytes(gzip.compress((self.dest / WORKER).read_bytes()))
        with (self.dest / WORKER).open("ab") as worker:
            worker.write(b"changed")
        with self.assertRaises(ValueError):
            validate_installed(self.dest, "main")

    def test_both_labels_must_match_the_selected_channel_at_each_end(self):
        for channel in ("feature", "other"):
            with self.assertRaises(ValueError):
                pack(self.site, self.archive, channel)
        app = json.loads((self.site / WEB).read_bytes())
        for field in ("short_name", "name"):
            mixed = {**app, field: app[field] + " Testes"}
            fixture(self.site, **{WEB: json.dumps(mixed).encode()})
            for channel in ("main", "feature"):
                with self.assertRaises(ValueError):
                    pack(self.site, self.archive, channel)
        fixture(self.site, "feature")
        pack(self.site, self.archive, "feature")
        self.assert_rejected(self.archive)
        self.installed(self.dest, "feature")

    def test_pack_refuses_untrusted_files_incomplete_app_or_stale_inventory(self):
        for name in ("Audio/night.wav", "Audio/hidden.js", "extra.mp3", "server.py",
                     "hidden.js.gz", "hidden.js.br"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                fixture(self.site, **{name: b"secret"})
                pack(self.site, self.archive, "main")
        for name, data in ((WASM, b"wrong"), (WORKER, b"/* Manifest version: stale */"),
                           (INVENTORY, b"self.assetsManifest = {};"), ("index.html", b"")):
            fixture(self.site)
            (self.site / name).write_bytes(data)
            with self.subTest(name=name), self.assertRaises(ValueError):
                pack(self.site, self.archive, "main")
        fixture(self.site)
        (self.site / WASM).rename(self.root / "other.wasm")
        (self.site / WASM).symlink_to(self.root / "other.wasm")
        with self.assertRaises(ValueError):
            pack(self.site, self.archive, "main")
        self.assertFalse(self.archive.exists())

    def assert_rejected(self, archive, audio=None):
        before = set(self.root.iterdir())
        with self.assertRaises(ValueError):
            unpack(archive, self.dest, "main", audio)
        self.assertFalse(self.dest.exists())
        self.assertEqual(before, set(self.root.iterdir()))

    def test_rejects_bad_declarations_even_when_the_zip_matches_the_inventory(self):
        pack(self.site, self.archive, "main")
        with zipfile.ZipFile(self.archive) as source:
            files = {name: source.read(name) for name in source.namelist()}
        bad = self.root / "invalid.zip"
        for extra in ("Audio/night.wav", "private.wav", "server.py", "index.html.gz",
                      "a" * 200 + ".js", "duplicate", "missing-runtime", "invalid-wasm"):
            with self.subTest(extra=extra):
                contents = files.copy()
                inventory = parse_inventory(contents[INVENTORY].decode())
                assets = inventory["assets"]
                if extra == "duplicate":
                    assets.append(assets[0])
                elif extra == "missing-runtime":
                    del contents[WASM]
                    inventory["assets"] = [asset for asset in assets if asset["url"] != WASM]
                elif extra == "invalid-wasm":
                    contents[WASM] = b"invalid"
                    next(asset for asset in assets if asset["url"] == WASM)["hash"] = integrity(contents[WASM])
                else:
                    contents[extra] = b"private"
                    assets.append({"url": extra, "hash": integrity(contents[extra])})
                contents[INVENTORY] = f"self.assetsManifest = {json.dumps(inventory)};".encode()
                with zipfile.ZipFile(bad, "w") as archive:
                    for name, data in contents.items():
                        archive.writestr(name, data)
                self.assert_rejected(bad)

    def test_missing_gameplay_assets_fail_both_ends_even_when_omitted_from_the_inventory(self):
        pack(self.site, self.archive, "main")
        with zipfile.ZipFile(self.archive) as source:
            files = {name: source.read(name) for name in source.namelist()}
        bad = self.root / "incomplete.zip"
        for missing in ("_framework/Werewolves.Client.Shared.abc.wasm", "_framework/Werewolves.Core.GameLogic.abc.wasm",
                        "_framework/Werewolves.Core.StateModels.abc.wasm",
                        "_framework/pt-PT/Werewolves.Core.StateModels.resources.abc.wasm",
                        "_framework/pt-PT/Werewolves.Client.Shared.resources.abc.wasm",
                        "_content/Werewolves.Client.Shared/hold-gesture.js",
                        "_content/Werewolves.Client.Shared/roster-drag.js",
                        "_content/Werewolves.Client.Shared/css/design-tokens.css",
                        "_content/Werewolves.Client.Shared/css/app.css", "device.js", "preview.css"):
            with self.subTest(missing=missing):
                contents = files.copy()
                del contents[missing]
                inventory = parse_inventory(contents[INVENTORY].decode())
                inventory["assets"] = [asset for asset in inventory["assets"] if asset["url"] != missing]
                contents[INVENTORY] = f"self.assetsManifest = {json.dumps(inventory)};".encode()
                (self.site / INVENTORY).write_bytes(contents[INVENTORY])
                with self.assertRaises(ValueError):
                    pack(self.site, self.root / "repacked.zip", "main")
                with zipfile.ZipFile(bad, "w") as archive:
                    for name, data in contents.items():
                        archive.writestr(name, data)
                self.assert_rejected(bad)

    def test_file_count_and_expansion_limits_apply_even_to_highly_compressible_valid_assets(self):
        pack(self.site, self.archive, "main")
        bad = self.root / "oversized.zip"
        for count, size in ((512, 1), (64, 1024 * 1024)):
            with self.subTest(count=count):
                block = b"x" * size
                digest = integrity(block)
                with zipfile.ZipFile(self.archive) as src, \
                     zipfile.ZipFile(bad, "w", zipfile.ZIP_DEFLATED, compresslevel=1) as dst:
                    inventory = parse_inventory(src.read(INVENTORY).decode())
                    for name in src.namelist():
                        if name != INVENTORY:
                            dst.writestr(name, src.read(name))
                    for n in range(count):
                        name = f"_framework/asset.{n}.dat"
                        inventory["assets"].append({"url": name, "hash": digest})
                        dst.writestr(name, block)
                    dst.writestr(INVENTORY, f"self.assetsManifest = {json.dumps(inventory)};")
                self.assert_rejected(bad)

    def test_malformed_or_oversized_download_never_creates_a_site(self):
        pack(self.site, self.archive, "main")
        bad = self.root / "invalid.zip"
        bad.write_bytes(self.archive.read_bytes()[:-10])
        self.assert_rejected(bad)
        with bad.open("wb") as file:
            file.truncate(32 * 1024 * 1024 + 1)
        self.assert_rejected(bad)
        with zipfile.ZipFile(self.archive) as trusted:
            originals = {name: trusted.read(name) for name in trusted.namelist()}
        for name in ("../escape.js", "/absolute.js", "extra.js", "server.py", "Audio/night.wav",
                     "index.html.gz", "index.html.br", "index.html", "linked", "missing", "damaged"):
            with self.subTest(name=name):
                with zipfile.ZipFile(bad, "w") as archive:
                    for path, data in originals.items():
                        if path == WASM:
                            if name == "missing":
                                continue
                            if name == "linked":
                                path = zipfile.ZipInfo(path)
                                path.external_attr = (stat.S_IFLNK | 0o777) << 16
                            if name == "damaged":
                                data += b"tampered"
                        archive.writestr(path, data)
                    if name not in ("linked", "missing", "damaged"):
                        with warnings.catch_warnings():
                            warnings.simplefilter("ignore", UserWarning)
                            archive.writestr(name, b"unexpected")
                self.assert_rejected(bad)
        self.assertFalse((self.root / "escape.js").exists())

    def test_linked_local_audio_and_existing_destinations_are_never_followed(self):
        pack(self.site, self.archive, "main")
        audio = self.root / "local"
        audio.mkdir()
        (audio / "night.wav").symlink_to(self.archive)
        self.assert_rejected(self.archive, audio)
        linked = self.root / "linked"
        linked.symlink_to(audio)
        self.assert_rejected(self.archive, linked)
        self.dest.mkdir()
        existing = self.dest / "index.html"
        existing.write_bytes(b"safe")
        with self.assertRaises(ValueError):
            unpack(self.archive, self.dest, "main")
        self.assertEqual(existing.read_bytes(), b"safe")


if __name__ == "__main__":
    unittest.main()
