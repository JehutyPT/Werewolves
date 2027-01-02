"""Integration checks for the private site using an isolated build and loopback TLS."""
import base64
import errno
import gzip
import hashlib
import io
import os
import subprocess
import zipfile
import http.client
import json
from pathlib import Path
import ssl
import tempfile
import threading
import unittest
from unittest.mock import patch

import pi
import preview
import serve
import trust


def fixture(directory, version):
    directory.mkdir()
    files = {
        "index.html": ("<body>" + version + "</body>").encode(),
        "manifest.webmanifest": b'{"name":"test"}',
        "_framework/dotnet.js": b"export {};",
        "_framework/blazor.webassembly.js": b"/* loader */",
        "_framework/test.wasm": b"\0asm" + b"\0" * 2048,
        "_framework/local.dat": b"icu",
        "worker.js": b"postMessage('ready')"
    }
    assets = []
    for path, data in files.items():
        target = directory / path
        target.parent.mkdir(exist_ok=True)
        target.write_bytes(data)
        digest = base64.b64encode(hashlib.sha256(data).digest()).decode()
        assets.append({"url": path, "hash": "sha256-" + digest})
    manifest = json.dumps({"assets": assets, "version": version})
    (directory / "service-worker-assets.js").write_text(f"self.assetsManifest = {manifest};\n")
    (directory / "service-worker.js").write_text(f"/* Manifest version: {version} */\n")
    (directory / "_framework/test.wasm.gz").write_bytes(b"stale")
    (directory / "private.txt").write_text("excluded")


class DeploymentTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.site = self.root / "site"
        self.site.mkdir()
        self.one = self.root / "first"
        self.two = self.root / "second"
        fixture(self.one, "first")
        fixture(self.two, "second")

    def deploy(self, directory, revision):
        with preview.package(directory) as payload:
            return pi.stage(self.site, revision, payload)

    def test_bad_release_does_not_replace_working_site(self):
        self.deploy(self.one, "abcdef0")
        (self.two / "worker.js").write_text("different")
        with self.assertRaises(ValueError):
            self.deploy(self.two, "abcdef1")
        self.assertEqual((self.site / "current/wwwroot/index.html").read_bytes(), b"<body>first</body>")
        self.assertFalse((self.site / "current/wwwroot/private.txt").exists())

    def test_reject_links_even_when_bytes_match(self):
        original = self.one / "worker.js"
        original.unlink()
        original.symlink_to(self.two / "worker.js")
        with self.assertRaises(ValueError):
            self.deploy(self.one, "abcdeff")
        self.assertFalse((self.site / "current").exists())

    def test_failed_pointer_preserves_prior_rollback_target(self):
        self.deploy(self.one, "abcdef0")
        self.deploy(self.two, "abcdef1")
        original = Path.replace

        def fail_pointer(path, destination):
            if destination == self.site / "current":
                raise OSError(errno.ENOSPC, "simulated full volume")
            return original(path, destination)

        with patch.object(Path, "replace", fail_pointer), self.assertRaises(OSError):
            self.deploy(self.one, "abcdef2")
        self.assertEqual(pi.rollback(self.site), "abcdef0")

    def test_rollback_uses_verified_ssh_before_checking_https(self):
        ip = "10.0.0.12"
        state = self.root / ip
        state.mkdir()
        (state / "ca.pem").touch()
        restored = False

        def transfer(*args):
            nonlocal restored
            restored = True
            return "abcdef0"

        def current(*args):
            if not restored:
                raise ConnectionRefusedError()
            raise ssl.SSLCertVerificationError("untrusted CA")

        with patch.object(preview, "transfer", transfer), patch.object(preview, "current", current), \
             self.assertRaises(ssl.SSLCertVerificationError):
            preview.main(["rollback", "--ip", ip, "--host", "example-preview", "--state", str(self.root)])
        self.assertTrue(restored)

    def test_bad_transfer_missing_assets_and_archive_paths_preserve_current(self):
        self.deploy(self.one, "abcdef0")
        with preview.package(self.two) as payload:
            with self.assertRaises(zipfile.BadZipFile):
                pi.stage(self.site, "1234567", io.BytesIO(payload.read()[:-100]))
        for name in ("incomplete", "../escape", "/absolute-path"):
            payload = io.BytesIO()
            with zipfile.ZipFile(payload, "w") as archive:
                archive.writestr(name, b"unsafe")
            with self.assertRaises((ValueError, FileNotFoundError)):
                pi.stage(self.site, "1234567", payload)
        self.assertEqual((self.site / "current/wwwroot/index.html").read_bytes(), b"<body>first</body>")
        self.assertEqual(len(list((self.site / "releases").iterdir())), 1)
        self.assertFalse((self.site / "releases/escape").exists())

    def test_stale_worker_missing_or_non_matching_recordings_are_rejected(self):
        worker = self.one / "service-worker.js"
        worker.write_text("/* Manifest version: stale */")
        with self.assertRaises(ValueError):
            self.deploy(self.one, "abcdef0")
        audio = self.root / "audio"
        audio.mkdir()
        (self.two / "Audio").mkdir()
        (self.two / "Audio/night.wav").write_bytes(b"fixture")
        meta = self.two / "service-worker-assets.js"
        data = json.loads(meta.read_text().split(" = ")[1].split(";")[0])
        digest = base64.b64encode(hashlib.sha256(b"fixture").digest()).decode()
        data["assets"].append({"url": "Audio/night.wav", "hash": "sha256-" + digest})
        meta.write_text("self.assetsManifest = " + json.dumps(data) + ";")
        with self.assertRaises(ValueError):
            self.deploy(self.two, "abcdef1")
        (audio / "night.wav").write_bytes(b"mismatch")
        with self.assertRaises(ValueError):
            with preview.package(self.two, audio):
                pass
        (audio / "night.wav").write_bytes(b"fixture")
        with preview.package(self.two, audio) as payload:
            pi.stage(self.site, "abcdef1", payload)
        self.assertEqual((self.site / "current/wwwroot/Audio/night.wav").read_bytes(), b"fixture")

    def test_successful_main_requires_success_for_the_exact_tip(self):
        sha = "a" * 40
        result = [{"headSha": sha, "status": "completed", "conclusion": "success"}]
        for rows, selected in (([], None), ([dict(result[0], conclusion="failure")], None),
                               ([dict(result[0], headSha="b" * 40)], None), (result, sha)):
            with patch.object(preview, "git", return_value=sha), patch.object(
                    subprocess, "check_output", return_value=json.dumps(rows)):
                self.assertEqual(preview.successful_main(), selected)

    def test_deploy_transport_and_rollback(self):
        # Exercise the actual framing and one-shot Linux script against a disposable root.
        ip = "10.0.0.12"
        state = self.root / "state"
        trust.issue(state, ip)
        unit = self.root / "unit"
        options = preview.arguments(["install", "--ip", ip, "--host", "example-preview"])
        self.site.rmdir()

        def ssh(args, stdin):
            self.assertIn("StrictHostKeyChecking=yes", args)
            self.assertIn("BatchMode=yes", args)
            self.assertNotIn((state / "key.pem").read_text(), args[-1])
            command = preview.shlex.split(args[-1])
            config_and_zip = stdin.read()
            self.assertNotIn((state / "ca.key").read_bytes(), config_and_zip)
            with patch.object(pi, "ROOT", self.site), patch.object(pi, "UNIT", unit), \
                 patch.object(pi, "interface_for", return_value="zttest"), \
                 patch.object(pi.socket, "socket"), patch.object(pi.subprocess, "run") as run, \
                 patch.object(pi.sys, "stdin", buffer=io.BytesIO(config_and_zip)), \
                 patch.object(pi.sys, "stdout", new_callable=io.StringIO) as stdout:
                run.return_value.returncode = 1  # fresh systemd site
                pi.run(*command[-4:])
                return stdout.getvalue().encode()

        original_mask = os.umask(0o022)
        self.addCleanup(os.umask, original_mask)
        with preview.package(self.one) as payload, patch.object(subprocess, "check_output", ssh):
            self.assertEqual(preview.transfer(options, state, "abcdeff", payload), "abcdeff")
        self.assertEqual((self.site / "current/runtime/key.pem").stat().st_mode & 0o777, 0o600)
        self.assertFalse((self.site / "current/runtime/ca.key").exists())
        # Reinstalling from a fresh machine must not silently invalidate Android trust.
        (state / "ca.crt").write_bytes(b"unexpected replacement")
        with preview.package(self.two) as payload, patch.object(subprocess, "check_output", ssh):
            with self.assertRaises(ValueError):
                preview.transfer(options, state, "abcdef0", payload)
        self.assertEqual((self.site / "current/wwwroot/index.html").read_bytes(), b"<body>first</body>")
        options.action = "deploy"
        with preview.package(self.two) as payload, patch.object(subprocess, "check_output", ssh):
            self.assertEqual(preview.transfer(options, state, "abcdef0", payload), "abcdef0")
        options.action = "rollback"
        with patch.object(subprocess, "check_output", ssh):
            self.assertEqual(preview.transfer(options, state, ""), "abcdeff")
        self.assertEqual((self.site / "current/wwwroot/index.html").read_bytes(), b"<body>first</body>")

    def test_failed_renewals_keep_site_credential_pair_unit_and_rollback(self):
        state = self.root / "state"
        unit = self.root / "preview.service"
        ip = "10.0.0.12"
        trust.issue(state, ip)
        def config():
            return {"key": (state / "key.pem").read_text(),
                    "cert": (state / "cert.pem").read_text(),
                    "server": "print('old')", "unit": "old service",
                    "issuer": "test", "binding": "test"}

        def renew(site, revision, settings):
            with preview.package(site) as payload:
                pi.stage(self.site, revision, payload, settings)

        with patch.object(pi, "UNIT", unit), patch.object(pi, "restart"):
            renew(self.one, "abcdef0", config())
            self.deploy(self.two, "abcdef1")

        active = self.site / "current"
        runtime = active / "runtime"
        cert = (runtime / "cert.pem").read_bytes()
        key = (runtime / "key.pem").read_bytes()
        trust.issue(state, ip)
        updated = dict(config(), unit="new service", server="print('new')")
        def assert_original():
            self.assertEqual((active / "wwwroot/index.html").read_bytes(), b"<body>second</body>")
            self.assertEqual(unit.read_text(), "old service")
            self.assertEqual((runtime / "serve.py").read_text(), "print('old')")
            self.assertEqual((runtime / "cert.pem").read_bytes(), cert)
            self.assertEqual((runtime / "key.pem").read_bytes(), key)
            ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(
                runtime / "cert.pem", runtime / "key.pem")

        write = pi.write_file
        def disk_full(path, data, mode):
            if path.name == "cert.pem":
                raise OSError(errno.ENOSPC, "simulated full volume")
            write(path, data, mode)

        attempts = []
        def check_service():
            attempts.append(unit.read_text())
            if unit.read_text() == "new service":
                raise subprocess.CalledProcessError(1, ["systemctl", "restart"])
            if len(attempts) == 2:
                assert_original()

        with patch.object(pi, "UNIT", unit), patch.object(pi, "restart", check_service):
            with patch.object(pi, "write_file", disk_full), self.assertRaises(OSError):
                renew(self.one, "abcdef2", updated)
            assert_original()
            with self.assertRaises(ssl.SSLError):
                renew(self.one, "abcdef2", dict(updated, cert=cert.decode()))
            assert_original()
            with self.assertRaises(subprocess.CalledProcessError):
                renew(self.one, "abcdef2", updated)
            self.assertEqual(attempts, ["new service", "old service"])
            assert_original()
            self.assertEqual(pi.rollback(self.site, service=True), "abcdef0")
            self.assertEqual((active / "wwwroot/index.html").read_bytes(), b"<body>first</body>")

    def test_server_redacts_client_errors(self):
        with patch.object(serve.sys, "stderr", new_callable=io.StringIO) as log:
            for failure in (ConnectionResetError(), ValueError("private URL")):
                try:
                    raise failure
                except Exception:
                    serve.Site.handle_error(None, None, ("10.0.0.1", 443))
            self.assertNotIn("10.0.0.1", log.getvalue())
            self.assertNotIn("Traceback", log.getvalue())
            self.assertNotIn("private URL", log.getvalue())

    def test_public_bind_and_repository_keys_are_refused(self):
        for bad in ("0.0.0.0", "127.0.0.1", "8.8.8.8", "::1"):
            with patch.object(preview.sys, "stderr", io.StringIO()), self.assertRaises(SystemExit):
                preview.arguments(["install", "--ip", bad, "--host", "example-preview"])
        with self.assertRaises(ValueError):
            preview.main(["trust", "--ip", "10.0.0.11", "--state", str(preview.REPO)])
        with self.assertRaises(ValueError):
            state = self.root / "linked"
            state.symlink_to(self.one)
            trust.issue(state, "127.0.0.1")
        self.assertFalse((self.one / "ca.key").exists())

    def test_only_the_requested_zerotier_address_is_accepted(self):
        interfaces = [{"ifname": "eth0", "addr_info": [{"local": "10.0.0.12"}]},
                      {"ifname": "ztabcd", "addr_info": [{"local": "10.0.0.13"}]}]
        with patch.object(subprocess, "check_output", return_value=json.dumps(interfaces)):
            self.assertEqual(pi.interface_for("10.0.0.13"), "ztabcd")
            for address in ("10.0.0.12", "0.0.0.0", "10.0.0.14"):
                with self.assertRaises(ValueError):
                    pi.interface_for(address)

    def test_tls_assets_and_switches(self):
        state = self.root / "state"
        ip = "127.0.0.1"
        trust.issue(state, ip)
        original_ca = (state / "ca.crt").read_bytes()
        trust.issue(state, ip)
        self.assertEqual((state / "ca.crt").read_bytes(), original_ca)
        self.assertEqual((state / "ca.key").stat().st_mode & 0o777, 0o600)
        self.deploy(self.one, "abcdef0")
        (self.site / "current/wwwroot/escape.js").symlink_to(state / "key.pem")
        server = serve.Site((ip, 0), self.site / "current", state / "cert.pem", state / "key.pem")
        self.addCleanup(server.server_close)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        self.addCleanup(server.shutdown)
        context = ssl.create_default_context(cadata=original_ca)
        client = http.client.HTTPSConnection(ip, server.server_port, context=context, timeout=3)
        self.addCleanup(client.close)
        for path, mime in (("/?qa=lobby", "text/html"), ("/manifest.webmanifest", "application/manifest+json"),
                           ("/worker.js", "text/javascript"), ("/service-worker.js", "text/javascript"),
                           ("/service-worker-assets.js", "text/javascript"),
                           ("/_framework/local.dat", "application/octet-stream"),
                           ("/_framework/test.wasm", "application/wasm")):
            client.request("GET", path, headers={"Accept-Encoding": "gzip, br;q=0"})
            response = client.getresponse()
            self.assertEqual(response.status, 200)
            self.assertEqual(response.headers.get_content_type(), mime)
            self.assertIn("no-cache", response.headers["Cache-Control"])
            content = response.read()
            if path.endswith(".wasm"):
                self.assertEqual(response.headers["Content-Encoding"], "gzip")
                self.assertEqual(gzip.decompress(content), (self.one / path[1:]).read_bytes())
        for path in ("/Audio/night.wav", "/escape.js", "/%2E%2E/key.pem", "/private.txt",
                     "/_framework/", "/_framework/test.wasm.gz"):
            client.request("GET", path)
            response = client.getresponse()
            self.assertEqual(response.status, 404)
            response.read()
        self.deploy(self.two, "abcdef1")
        self.assertEqual(preview.current(ip, server.server_port, state / "ca.pem"), "abcdef1")
        self.assertEqual(pi.rollback(self.site), "abcdef0")
        self.assertEqual(preview.current(ip, server.server_port, state / "ca.pem"), "abcdef0")
        self.deploy(self.two, "abcdef2")
        self.assertEqual(len(list((self.site / "releases").iterdir())), 2)

        # A damaged channel pointer must never expose another site's files.
        outside = self.root / "other-channel"
        (outside / "wwwroot").mkdir(parents=True)
        (outside / "wwwroot/index.html").write_bytes(b"other channel")
        (self.site / "current").unlink()
        (self.site / "current").symlink_to(outside)
        client.request("GET", "/")
        response = client.getresponse()
        self.assertEqual(response.status, 404)
        response.read()


if __name__ == "__main__":
    unittest.main()
