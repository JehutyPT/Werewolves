"""Exercise the unprivileged update transaction with a disposable site per channel."""

import errno
import fcntl
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import payload
import pull
from test_payload import WASM, fixture


def build(number, attempt=1, channel="main"):
    return dict(channel=channel, branch="main" if channel == "main" else "test/preview",
                sha=f"{number:02x}" * 20, run_id=number + 100, attempt=attempt,
                run_number=number, digest=f"{attempt:02x}" * 32, workflow_sha=f"{number:02x}" * 20)


class PullTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.main = self.root / "main"
        self.feature = self.root / "feature"
        self.main.mkdir()
        self.feature.mkdir()
        self.delivery = self.enterContext(patch.object(pull, "delivery", canonical=pull.delivery.canonical))
        self.delivery.latest.return_value = None
        self.delivery.download.side_effect = lambda release, credentials, archive: archive.write_text(release["sha"])
        self.payload = self.enterContext(patch.object(pull, "payload"))
        self.payload.unpack.side_effect = self.unpack

    def unpack(self, archive, wwwroot, channel, audio):
        self.assertEqual(audio, self.root / "clips")
        wwwroot.mkdir()
        (wwwroot / "index.html").write_text(archive.read_text())

    def action(self, action, channel="main"):
        return pull.run(action, channel, self.root / channel, self.root / "credentials", self.root / "clips")

    def publish(self, number, attempt=1, channel="main"):
        release = build(number, attempt, channel)
        self.delivery.latest.return_value = release
        status = self.action("poll", channel)
        self.assertIn("current=" + release["sha"], status)
        self.assertIn("branch=" + release["branch"], status)
        self.assertEqual((self.root / channel / "current/wwwroot/index.html").read_text(), release["sha"])

    def test_roll_back_one_channel_offline_then_resume_independently(self):
        self.publish(1)
        self.publish(2)
        self.publish(1, channel="feature")
        self.delivery.reset_mock()
        self.assertIn("paused=yes", self.action("rollback"))
        self.assertIn(build(1)["sha"], self.action("poll"))
        self.assertIn("paused=yes", self.action("status"))
        self.delivery.latest.assert_not_called()
        self.publish(2, channel="feature")
        self.assertIn(build(1)["sha"], self.action("status"))
        self.assertIn("paused=no", self.action("resume"))
        self.publish(2)
        self.assertIn(build(2)["sha"], self.action("status", "feature"))

    def test_idle_feature_is_empty_and_paused_polls_do_not_connect(self):
        self.delivery.latest.return_value = None
        self.assertIn("current=none", self.action("poll", "feature"))
        self.assertFalse((self.feature / "current").is_symlink())
        self.delivery.reset_mock()
        self.action("pause", "feature")
        self.assertIn("paused=yes", self.action("poll", "feature"))
        self.action("resume", "feature")
        self.delivery.latest.assert_not_called()
        self.publish(5, channel="feature")

    def test_idle_success_and_stale_runs_do_not_overwrite_releases_or_history(self):
        self.publish(1)
        self.publish(2, 2)
        pointer = os.readlink(self.main / "current")
        state = (self.main / "latest.json").stat().st_ino
        self.delivery.reset_mock()
        for stale in (None, build(2, 2), build(2, 1), build(1, 5)):
            self.delivery.latest.return_value = stale
            self.action("poll")
        self.delivery.download.assert_not_called()
        self.assertEqual(os.readlink(self.main / "current"), pointer)
        self.assertEqual((self.main / "latest.json").stat().st_ino, state)
        self.assertIn(build(1)["sha"], self.action("rollback"))

    def test_bad_channel_and_conflicting_replay_fail_closed(self):
        self.publish(1)
        self.delivery.reset_mock()
        for rejected in (build(2, channel="feature"), dict(build(1), digest="b" * 64)):
            self.delivery.latest.return_value = rejected
            with self.assertRaises(ValueError):
                self.action("poll")
        self.delivery.download.assert_not_called()
        self.assertIn(build(1)["sha"], self.action("status"))

    def test_unverified_future_run_cannot_block_a_legitimate_update(self):
        self.publish(1)
        self.delivery.latest.return_value = dict(build(3), run_number=999999)
        self.payload.reset_mock()
        for error in (TimeoutError, ValueError):
            with patch.object(self.delivery, "download", side_effect=error) as download, self.assertRaises(error):
                self.action("poll")
            download.assert_called_once()
            self.assertIn(build(1)["sha"], self.action("status"))
        self.payload.unpack.assert_not_called()
        self.publish(2)
        self.assertIn(build(1)["sha"], self.action("rollback"))

    def test_interruption_after_verified_download_blocks_older_runs_but_allows_exact_retry(self):
        self.publish(1)
        self.delivery.latest.return_value = build(3)
        with patch.object(self.payload, "unpack", side_effect=OSError), self.assertRaises(OSError):
            self.action("poll")
        self.delivery.latest.return_value = build(2)
        self.assertIn(build(1)["sha"], self.action("poll"))
        self.publish(3)
        self.publish(3, 2)
        self.assertEqual(len(list((self.main / "releases").iterdir())), 2)

    def test_failure_after_download_preserves_active_and_previous(self):
        self.publish(1)
        self.publish(2)
        self.delivery.latest.return_value = build(3)
        replace = Path.replace

        def disk_full(path, destination):
            if destination == self.main / "current":
                raise OSError(errno.ENOSPC, "simulated full volume")
            return replace(path, destination)

        for failure in (patch.object(self.payload, "unpack", side_effect=ValueError),
                        patch.object(self.delivery, "confirm", side_effect=ValueError),
                        patch.object(Path, "replace", disk_full)):
            with failure, self.assertRaises((ValueError, OSError)):
                self.action("poll")
            self.assertEqual((self.main / "current/wwwroot/index.html").read_text(), build(2)["sha"])
            self.assertEqual(len(list((self.main / "releases").iterdir())), 2)
        self.assertIn(build(1)["sha"], self.action("rollback"))
        self.assertIn(build(2)["sha"], self.action("rollback"))

    def test_unrelated_directories_and_legacy_rollback_survive(self):
        older = self.main / "releases/1234567-old"
        active = self.main / "releases/abcdef012345-new"
        for path in (older, active):
            (path / "wwwroot").mkdir(parents=True)
            (path / "wwwroot/index.html").write_text(path.name)
        (active / "previous").write_text(str(older.relative_to(self.main)))
        (self.main / "current").symlink_to(active.relative_to(self.main))
        self.assertIn("current=1234567", self.action("rollback"))
        self.action("resume")
        self.publish(1)
        self.assertIn("current=1234567", self.action("rollback"))
        self.assertTrue((active / "wwwroot/index.html").is_file())

    def test_refuse_rollback_outside_channel(self):
        self.publish(1)
        self.publish(2, channel="feature")
        outside = (self.feature / "current").resolve()
        linked = self.main / "releases/1234567-linked"
        linked.symlink_to(outside)
        for previous in (str(outside), "../feature/current", str(linked.relative_to(self.main))):
            (self.main / "current/previous").write_text(previous)
            with self.assertRaises(ValueError):
                self.action("rollback")
            self.assertFalse((outside / "previous").exists())
            self.assertIn(build(1)["sha"], self.action("status"))

    def test_refuse_damaged_or_foreign_previous_release_before_switch(self):
        self.publish(1)
        first = (self.main / "current").resolve()
        self.publish(2)
        for data in ("{}", json.dumps(build(1, channel="feature")), json.dumps(build(3))):
            (first / "release.json").write_text(data)
            with self.assertRaises(ValueError):
                self.action("rollback")
            self.assertIn(build(2)["sha"], self.action("status"))

    def test_rollback_checks_retained_asset_bytes_before_pausing_or_switching(self):
        source = self.root / "source"
        (self.root / "clips").mkdir()

        def download(release, credentials, archive):
            fixture(source, **{"index.html": release["sha"].encode()})
            payload.pack(source, archive, "main")

        self.delivery.download.side_effect = download
        with patch.object(pull, "payload", payload):
            self.publish(1)
            retained = (self.main / "current").resolve()
            self.publish(2)
            active = (self.main / "current").resolve()
            wasm = retained / "wwwroot" / WASM
            intact = wasm.read_bytes()
            wasm.write_bytes(intact[:-1] + bytes([intact[-1] ^ 1]))
            with self.assertRaises(ValueError):
                self.action("rollback")
            self.assertEqual((self.main / "current").resolve(), active)
            self.assertEqual((active / "wwwroot/index.html").read_text(), build(2)["sha"])
            self.assertFalse((retained / "previous").exists())
            self.assertIn("paused=no", self.action("status"))
            wasm.write_bytes(intact)
            self.assertIn("paused=yes", self.action("rollback"))
            self.assertEqual((self.main / "current").resolve(), retained)

    def test_lost_high_water_does_not_authorize_older_release(self):
        self.publish(2)
        (self.main / "latest.json").unlink()
        self.delivery.latest.return_value = build(1)
        self.delivery.reset_mock()
        with self.assertRaises(ValueError):
            self.action("poll")
        self.delivery.download.assert_not_called()
        self.assertIn(build(2)["sha"], self.action("status"))

    def test_concurrent_update_locks_only_one_channel(self):
        with (self.main / ".lock").open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            with self.assertRaises(BlockingIOError):
                self.action("poll")
            self.publish(1, channel="feature")

    def test_killed_poll_reclaims_private_download_without_touching_other_data(self):
        self.publish(1)
        self.publish(2)
        unrelated = self.main / ".pull-unrelated"
        unrelated.mkdir()
        marker = unrelated / ".managed"
        marker.touch()
        # Abrupt termination bypasses finally blocks and TemporaryDirectory cleanup.
        interrupt = """
import json, os, sys
from pathlib import Path
sys.path.insert(0, sys.argv[1])
import pull
pull.delivery.latest = lambda *args: json.loads(sys.argv[2])
pull.delivery.download = lambda r, c, archive: archive.write_bytes(b"partial")
pull.payload.unpack = lambda *args: os._exit(99)
pull.run("poll", "main", Path.cwd(), Path.cwd(), None)
"""
        child = subprocess.run([sys.executable, "-IB", "-c", interrupt, str(Path(pull.__file__).parent),
                                json.dumps(build(3))], cwd=self.main, timeout=10)
        self.assertEqual(child.returncode, 99)
        self.delivery.latest.return_value = None
        self.assertIn(build(2)["sha"], self.action("poll"))
        self.assertFalse(any(self.main.rglob("site.zip")))
        self.assertEqual(len(list((self.main / "releases").iterdir())), 2)
        self.assertTrue(marker.exists())
        self.assertIn(build(1)["sha"], self.action("rollback"))

    def test_cli_manual_operations_work_without_secrets_or_imports_from_site(self):
        (self.main / "delivery.py").write_text("raise RuntimeError('untrusted module')")
        for action, expected in (("pause", "yes"), ("status", "yes"), ("resume", "no")):
            result = subprocess.run([sys.executable, "-IB", pull.__file__, action, "main"],
                                    cwd=self.main, env={}, capture_output=True, text=True,
                                    check=True, timeout=10)
            self.assertIn("paused=" + expected, result.stdout)
        result = subprocess.run([sys.executable, "-IB", pull.__file__, "poll", "main"],
                                cwd=self.main, env={}, capture_output=True, text=True, timeout=10)
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(result.stderr.strip(), "Preview action failed (KeyError)")
        self.assertEqual(result.stdout, "")


if __name__ == "__main__":
    unittest.main()
