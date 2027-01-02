"""Migrate a disposable legacy preview. No service manager or OS account changes."""

import errno
import hashlib
import io
import json
import os
from pathlib import Path
import ssl
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import bootstrap
import pi
import preview
import pull
from test_payload import WASM, fixture
import trust


IP = "10.0.0.12"
HERE = Path(__file__).resolve().parent


class BootstrapTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        state = Path(cls.enterClassContext(tempfile.TemporaryDirectory())) / "keys"
        trust.issue(state, IP)
        subprocess.run(["openssl", "genpkey", "-algorithm", "RSA", "-out", "recipient.key"],
                       cwd=state, stderr=subprocess.DEVNULL, check=True)
        cls.issuer = hashlib.sha256((state / "ca.crt").read_bytes()).hexdigest()
        cls.files = {name: ((state if (state / name).is_file() else HERE) / name).read_text()
                     for name in bootstrap.FILES}
        trust.issue(state, IP)
        cls.renewed = dict(cls.files, **{name: (state / name).read_text()
                                         for name in ("cert.pem", "key.pem")})
        cls.renewed["channel.service"] += "\n# Renewed unit\n"

    def setUp(self):
        base = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.root, self.state, self.system = [base / name for name in ("old", "data", "units")]
        for directory in (self.root, self.system, self.state):
            directory.mkdir()
        self.enterContext(patch.multiple(bootstrap, ROOT=self.root, STATE=self.state, SYSTEM=self.system))
        self.enterContext(patch.object(bootstrap, "check_network"))
        user = self.enterContext(patch.object(bootstrap, "account"))
        user.return_value.pw_uid = os.getuid()
        self.enterContext(patch.object(os, "chown"))
        self.enterContext(patch.object(bootstrap, "control"))
        self.service = self.enterContext(patch.object(bootstrap, "systemctl", side_effect=self.systemctl))
        self.main, self.feature = map(bootstrap.site, bootstrap.CHANNELS)
        self.unit = self.system / bootstrap.SERVICES[0]
        self.live = self.root / "live"
        (self.root / ".managed").touch()
        (self.root / ".lock").touch()
        config = dict(unit="old service", issuer=self.issuer, binding=f"{IP} 8443 zttest",
                      server="pass", cert=self.files["cert.pem"], key=self.files["key.pem"])
        for sha in ("abcd123", "abcdef012345"):
            source = base / sha
            fixture(source, **{"index.html": sha.encode(), "Audio/night.wav": sha.encode()})
            with preview.package(source, source / "Audio") as archive, \
                    patch.object(pi, "UNIT", self.unit), patch.object(pi, "restart"):
                pi.stage(self.root, sha, archive, config)
            # Cover hosts without the optional Brotli encoder as well.
            brotli = self.root / "current/wwwroot" / (WASM + ".br")
            if not brotli.exists():
                brotli.write_bytes(b"old encoding")

    def systemctl(self, action, *names, **kwargs):
        return int(action == "cat")

    def install(self, files=None):
        request = json.dumps(dict(issuer=self.issuer, files=files or self.files))
        with patch.object(bootstrap.sys, "stdin", io.StringIO(request)):
            bootstrap.run("install", "main", IP)

    def test_import_rollback_and_renew_with_network_unavailable(self):
        self.service.side_effect = lambda action, *args, **kw: int(
            action == "cat" or action == "start" and args[0] in bootstrap.JOBS)
        self.install()
        self.addCleanup(os.umask, os.umask(0o022))
        with patch.multiple(pi, ROOT=self.root, UNIT=self.unit), patch.object(pi, "restart"), \
                patch.object(pi, "interface_for", return_value="zttest"), self.assertRaises(ValueError):
            pi.run("rollback", IP, "8443", "")
        self.assertFalse((self.feature / "current").exists())
        self.assertFalse((self.main / "current/runtime").exists())
        for original in (self.root / "releases").iterdir():
            assets = original / "wwwroot"
            migrated = self.main / "releases" / original.name / "wwwroot"
            self.assertTrue((assets / (WASM + ".br")).is_file())
            self.assertTrue((assets / (WASM + ".gz")).is_file())
            expected = {p.relative_to(assets): p.read_bytes() for p in assets.rglob("*")
                        if p.is_file() and p.suffix != ".br"}
            actual = {p.relative_to(migrated): p.read_bytes() for p in migrated.rglob("*") if p.is_file()}
            self.assertEqual(actual, expected)
        self.assertEqual((self.main / "current/wwwroot/index.html").read_bytes(), b"abcdef012345")
        self.assertEqual([p.name for p in (self.live / "audio").iterdir()], ["night.wav"])
        self.assertEqual((self.live / "audio/night.wav").read_bytes(), b"abcdef012345")
        for name in ("key.pem", "recipient.key"):
            self.assertEqual((self.live / name).stat().st_mode & 0o777, 0o600)
        self.assertIn("paused=yes", pull.run("rollback", "main", self.main, Path(), None))
        self.assertEqual((self.main / "current/wwwroot/index.html").read_bytes(), b"abcd123")
        (self.feature / "paused").touch()
        self.install(self.renewed)
        self.assertEqual((self.live / "cert.pem").read_text(), self.renewed["cert.pem"])
        self.assertEqual((self.live / "audio/night.wav").read_bytes(), b"abcdef012345")
        self.assertTrue((self.feature / "paused").exists())
        self.assertTrue((self.main / "paused").exists())
        self.assertIn("current=abcdef012345", pull.run("rollback", "main", self.main, Path(), None))

    def test_reject_mismatch_links_and_foreign_units_before_activation(self):
        with self.assertRaises(ValueError):
            bootstrap.run("install", "main", "10.0.0.13")
        with self.assertRaises(ValueError):
            self.install(dict(self.files, **{"../escaped": "unsafe"}))
        with self.assertRaises(ValueError):
            self.install(dict(self.files, **{"ca.pem": self.files["cert.pem"]}))
        with self.assertRaises(ssl.SSLError):
            self.install(dict(self.files, **{"key.pem": self.renewed["key.pem"]}))
        foreign = self.system / bootstrap.SERVICES[1]
        foreign.write_text("unrelated")
        with self.assertRaises(ValueError):
            self.install()
        self.assertEqual(foreign.read_text(), "unrelated")
        foreign.unlink()
        (self.root / "current/wwwroot/escape").symlink_to(self.unit)
        with self.assertRaises(ValueError):
            self.install()
        self.assertEqual(self.unit.read_text(), "old service")
        self.assertFalse(self.main.exists())
        self.assertFalse(self.live.exists())

    def test_service_restart_failure_restores_old_install_and_allows_retry(self):
        def fail(action, *names, **kwargs):
            if action == "restart" and self.unit.read_text() != "old service":
                raise subprocess.CalledProcessError(1, ["systemctl", "restart"])
            return self.systemctl(action, *names, **kwargs)

        self.service.side_effect = fail
        with self.assertRaises(subprocess.CalledProcessError):
            self.install()
        self.assertTrue((self.root / ".managed").is_file())
        self.assertFalse(self.live.exists())
        self.assertFalse(self.main.exists())
        self.assertFalse(self.feature.exists())
        self.assertEqual(self.unit.read_text(), "old service")
        self.assertEqual((self.root / "current/wwwroot/index.html").read_bytes(), b"abcdef012345")
        self.service.side_effect = self.systemctl
        self.install()

    def test_interrupted_renewal_restores_runtime_and_both_channels(self):
        self.install()
        old = self.live.resolve()
        before = {path.name: path.read_bytes() for path in self.system.iterdir()}
        (self.feature / "paused").touch()
        replace = Path.replace

        def full(path, target):
            if target == self.system / bootstrap.PULL[0] and path.name == target.name:
                raise OSError(errno.ENOSPC, "simulated full volume")
            return replace(path, target)

        with patch.object(Path, "replace", full), self.assertRaises(OSError):
            self.install(self.renewed)
        self.assertEqual({p.name: p.read_bytes() for p in self.system.iterdir()}, before)
        self.assertEqual(self.live.resolve(), old)

        def fail(action, *names, **kwargs):
            if action == "restart" and self.live.resolve() != old:
                raise subprocess.CalledProcessError(1, ["systemctl", "restart"])
            return self.systemctl(action, *names, **kwargs)

        self.service.side_effect = fail
        with self.assertRaises(subprocess.CalledProcessError):
            self.install(self.renewed)
        self.assertEqual({p.name: p.read_bytes() for p in self.system.iterdir()}, before)
        self.assertEqual(self.live.resolve(), old)
        self.assertEqual((self.live / "cert.pem").read_text(), self.files["cert.pem"])
        self.assertTrue((self.feature / "paused").exists())
        self.assertIn("current=abcd123", pull.run("rollback", "main", self.main, Path(), None))


if __name__ == "__main__":
    unittest.main()
