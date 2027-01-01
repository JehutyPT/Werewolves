"""Exercise package confidentiality and publication against a real scratch Git remote."""

import hashlib
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import delivery
import publish


def command(*args, **kwargs):
    return subprocess.check_output(args, stderr=subprocess.PIPE, **kwargs)


class Publisher(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        repo = self.root / "source"
        command("git", "init", "--quiet", repo)
        command("git", "init", "--bare", "--quiet", self.root / "remote")
        command("git", "-C", repo, "remote", "add", "origin", self.root / "remote")
        self.addCleanup(os.chdir, Path.cwd())
        os.chdir(repo)
        self.files = self.root / "sealed"
        self.files.mkdir()
        self.data = self.files / "payload-1.cms"
        self.payload = os.urandom(2048)
        self.data.write_bytes(self.payload)
        self.env = self.enterContext(patch.dict(os.environ, {
            "GITHUB_EVENT_NAME": "push", "GITHUB_SHA": "1" * 40, "GITHUB_RUN_ID": "51",
            "GITHUB_RUN_NUMBER": "7", "GITHUB_RUN_ATTEMPT": "1", "GITHUB_REF": "refs/heads/main",
            "GITHUB_REPOSITORY": "JehutyPT/Werewolves", "PREVIEW_SHA": "1" * 40, "GH_TOKEN": "ci",
            "PREVIEW_BRANCH": "",
        }))
        self.tip = self.enterContext(patch.object(delivery, "tip", return_value="1" * 40))
        self.check = self.enterContext(patch.object(delivery, "eligible"))

    def send(self):
        self.env["PREVIEW_RELEASE_ID"] = delivery.release_id(publish.describe(self.payload))
        publish.publish(self.files)

    def remote(self, *args):
        return command("git", "-C", self.root / "remote", *args).strip()

    def test_channels_contain_only_ciphertext_and_the_metadata_bound_to_the_run(self):
        self.assertEqual(publish.select(), ("main", "1" * 40))
        self.send()
        main = self.remote("rev-parse", "preview-payload-main")
        self.env.update(GITHUB_EVENT_NAME="workflow_dispatch", PREVIEW_BRANCH="feature/test",
                        PREVIEW_SHA="2" * 40)
        self.tip.side_effect = lambda name, token: ("1" if name == "main" else "2") * 40
        self.assertEqual(publish.select(), ("feature", "2" * 40))
        self.send()
        for channel in ("main", "feature"):
            ref = "preview-payload-" + channel
            self.assertEqual(self.remote("ls-tree", "--name-only", ref).splitlines(),
                             [b"payload.cms", b"release.json"])
            metadata = self.remote("show", ref + ":release.json")
            release = delivery.parse(metadata, channel)
            self.assertEqual(release["sha"], ("1" if channel == "main" else "2") * 40)
            self.assertEqual(release["workflow_sha"], "1" * 40)
            self.assertEqual(release["branch"], "main" if channel == "main" else "feature/test")
            self.assertEqual(release["digest"], hashlib.sha256(self.payload).hexdigest())
        self.assertEqual(main, self.remote("rev-parse", "preview-payload-main"))

    def test_replacement_drops_history_and_rejects_replayed_attempt(self):
        self.send()
        self.env.update(GITHUB_RUN_NUMBER="8", GITHUB_RUN_ID="53")
        self.send()
        ref = "preview-payload-main"
        new = self.remote("rev-parse", ref)
        self.assertEqual(self.remote("rev-list", "--count", ref), b"1")
        with self.assertRaises(ValueError):
            self.send()
        self.env.update(GITHUB_RUN_NUMBER="7", GITHUB_RUN_ID="51", GITHUB_RUN_ATTEMPT="3")
        self.data.rename(self.files / "payload-3.cms")
        with self.assertRaises(ValueError):
            self.send()
        self.assertEqual(new, self.remote("rev-parse", ref))

    def test_unrelated_branch_and_concurrent_writer_are_never_overwritten(self):
        self.send()
        old = self.remote("rev-parse", "preview-payload-main")
        command("git", "fetch", "--quiet", "origin")
        tree = command("git", "mktree", input=b"").strip()
        foreign = command("git", "-c", "user.name=Other", "-c", "user.email=other@example.org",
                          "commit-tree", tree, "-m", "Unrelated work").strip()
        # A concurrent push between fetching the previous head and publishing.
        def intervene(*_args, **_kwargs):
            command("git", "push", "--quiet", "--force-with-lease=refs/heads/preview-payload-main:" +
                    old.decode(), "origin", foreign.decode() + ":refs/heads/preview-payload-main")

        self.env.update(GITHUB_RUN_NUMBER="9", GITHUB_RUN_ID="54")
        self.check.side_effect = intervene
        with self.assertRaises((ValueError, subprocess.CalledProcessError)):
            self.send()
        self.check.side_effect = None
        with self.assertRaises((ValueError, subprocess.CalledProcessError)):
            self.send()
        self.assertEqual(foreign, self.remote("rev-parse", "preview-payload-main"))

    def test_changed_source_artifact_or_untrusted_event_blocks_publication(self):
        self.check.side_effect = ValueError("superseded")
        with self.assertRaises(ValueError):
            self.send()
        self.check.side_effect = None
        self.data.write_bytes(b"corrupt")
        with self.assertRaises(ValueError):
            self.send()
        for key, value in (("GITHUB_REF", "refs/heads/topic"), ("GITHUB_EVENT_NAME", "pull_request"),
                           ("GITHUB_REPOSITORY", "fork/Werewolves")):
            with patch.dict(os.environ, {key: value}), self.assertRaises(ValueError):
                publish.select()
        self.env.update(GITHUB_EVENT_NAME="workflow_dispatch", PREVIEW_BRANCH="feature/x",
                        GITHUB_RUN_ATTEMPT="2")
        with self.assertRaises(ValueError):
            publish.select()
        self.assertEqual(self.remote("for-each-ref", "refs/heads"), b"")

    def test_seal_handles_real_openssl_and_the_pi_can_read_it(self):
        cert = self.root / "recipient.pem"
        command("openssl", "req", "-new", "-x509", "-newkey", "rsa:2048", "-noenc",
                "-keyout", self.root / "recipient.key", "-out", cert, "-subj", "/CN=test")
        private = b"private-test-archive" * 100
        self.env["PREVIEW_RECIPIENT"] = cert.read_text()
        with patch.object(publish, "pack", side_effect=lambda src, out, channel: out.write_bytes(private)):
            publish.seal(self.root, self.data)
        self.assertNotIn(private, self.data.read_bytes())
        self.assertEqual(command("openssl", "cms", "-decrypt", "-binary", "-inform", "DER",
                                 "-inkey", self.root / "recipient.key", "-in", self.data), private)


if __name__ == "__main__":
    unittest.main()
