"""Exercise GitHub provenance with fixtures and an actual disposable CMS recipient."""

import hashlib
import io
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import delivery


def metadata(release):
    return json.dumps(release, sort_keys=True, separators=(",", ":")).encode()


class DeliveryTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        keys = tempfile.TemporaryDirectory()
        cls.addClassCleanup(keys.cleanup)
        cls.keys = Path(keys.name)

        def openssl(*args, data=b""):
            return subprocess.check_output(["openssl", *args], input=data, cwd=cls.keys,
                                           stderr=subprocess.DEVNULL)

        openssl("req", "-x509", "-nodes", "-newkey", "rsa:2048", "-keyout", "recipient.key",
                "-out", "recipient.pem", "-subj", "/CN=preview-test", "-days", "1")
        cls.plaintext = b"static\0archive\n" * 10000
        cls.encrypted = openssl("cms", "-encrypt", "-binary", "-outform", "DER", "-aes-256-gcm",
                                "recipient.pem", data=cls.plaintext)

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.archive = Path(tmp.name) / "preview.zip"
        self.release = dict(channel="main", branch="main", sha="a" * 40, workflow_sha="a" * 40,
                            run_id=1234, run_number=13, attempt=2,
                            digest=hashlib.sha256(self.encrypted).hexdigest())
        repo = dict(id=728823006, full_name="JehutyPT/Werewolves")
        self.run = dict(id=1234, run_number=13, run_attempt=2, workflow_id=277678750, name="CI",
                        path=".github/workflows/ci.yml", event="push", head_branch="main",
                        head_sha="a" * 40, repository=repo, head_repository=repo,
                        status="completed", conclusion="success")
        self.ref = dict(ref="refs/heads/main", object=dict(type="commit", sha="a" * 40))
        self.publish()
        self.payload = self.encrypted
        self.status = 200
        self.requests = []
        self.cache = None
        transport = patch("http.client.HTTPSConnection")
        self.connection = transport.start()
        self.addCleanup(transport.stop)
        self.connection.return_value.request.side_effect = self.respond

    def publish(self):
        self.raw = metadata(self.release)
        identifier = hashlib.sha256(self.raw).hexdigest()
        self.job = dict(name=f"Publish {self.release['channel']} {identifier}", run_id=1234,
                        run_attempt=2, head_sha="a" * 40, status="completed", conclusion="success")
        self.jobs = dict(total_count=2, jobs=[dict(name="Build"), self.job])

    def respond(self, method, path, headers):
        self.assertEqual(method, "GET")
        host = self.connection.call_args.args[0]
        self.requests.append((host, path, headers))
        if host == "api.github.com":
            if "/git/ref/heads/" in path:
                body = json.dumps(self.ref).encode()
            elif path == "/repos/JehutyPT/Werewolves/actions/runs/1234/attempts/2/jobs?per_page=100":
                body = json.dumps(self.jobs).encode()
            elif "/actions/workflows/277678750/runs?" in path:
                body = json.dumps(dict(workflow_runs=[self.run])).encode()
            else:
                self.fail(f"Unexpected API request: {path}")
        else:
            self.assertEqual(host, "raw.githubusercontent.com")
            body = self.payload if path.endswith("/payload.cms") else self.raw
        if self.cache is not None:
            # A shared cache can reuse the first response even with Cache-Control: no-cache.
            body = self.cache.setdefault((host, path), body)
        response = io.BytesIO(body)
        response.status = self.status
        self.connection.return_value.getresponse.return_value = response

    def test_successful_download_needs_only_raw_publication_and_ci_metadata(self):
        release = delivery.latest("main", self.keys)
        self.assertEqual(release, self.release)
        self.assertEqual(len(self.requests), 1)
        self.assertEqual(delivery.release_id(release), hashlib.sha256(self.raw).hexdigest())
        delivery.download(release, self.keys, self.archive)
        self.assertEqual(self.archive.read_bytes(), self.plaintext)
        self.assertEqual(self.archive.stat().st_mode & 0o777, 0o600)
        self.assertEqual(self.requests[0][1], "/JehutyPT/Werewolves/preview-payload-main/release.json")
        self.assertEqual(self.requests[-1][1], "/JehutyPT/Werewolves/preview-payload-main/payload.cms")
        self.assertTrue(all("Authorization" not in headers for _, _, headers in self.requests))
        self.assertIn("/repos/JehutyPT/Werewolves/git/ref/heads/main",
                      [p.partition("?")[0] for _, p, _ in self.requests])
        self.assertEqual(sum(host == "api.github.com" for host, _, _ in self.requests), 3)
        # A retry started since download. Recheck the attesting job before switching.
        with patch.dict(self.job, run_attempt=3), self.assertRaises(ValueError):
            delivery.confirm(release, self.keys)

    def test_activation_detects_moved_tip_despite_cached_download_checks(self):
        self.cache = {}
        delivery.download(self.release, self.keys, self.archive)
        self.ref["object"]["sha"] = "b" * 40
        with self.assertRaisesRegex(ValueError, "branch moved"):
            delivery.confirm(self.release, self.keys)
        self.assertEqual(sum(host == "api.github.com" for host, _, _ in self.requests), 6)

    def test_feature_tracks_selected_branch_and_dispatch_on_main(self):
        self.release.update(channel="feature", branch="feature/phone-1", sha="b" * 40)
        self.publish()
        self.run.update(event="workflow_dispatch", status="in_progress", conclusion=None)
        self.ref.update(ref="refs/heads/feature/phone-1", object=dict(type="commit", sha="b" * 40))
        delivery.eligible(self.release, token="fixture")
        self.assertTrue(all(headers["Authorization"] == "Bearer fixture" for _, _, headers in self.requests))
        paths = [p for _, p, _ in self.requests]
        self.assertFalse(any("/jobs" in path for path in paths))
        self.assertIn("/repos/JehutyPT/Werewolves/git/ref/heads/feature/phone-1",
                      [p.partition("?")[0] for p in paths])
        query = next(p for p in paths if "/actions/workflows/277678750/runs?" in p)
        for filter in ("branch=main", "event=workflow_dispatch", "per_page=1"):
            self.assertIn(filter, query)
        self.assertNotIn("status=", query)
        with self.assertRaises(ValueError):
            delivery.download(self.release, self.keys, self.archive)
        self.assertFalse(self.archive.exists())
        self.run.update(status="completed", conclusion="success")
        forged = dict(self.release, branch="feature/different")
        with patch.dict(self.ref, ref="refs/heads/feature/different"), self.assertRaises(ValueError):
            delivery.eligible(forged)
        self.cache = {}
        delivery.download(self.release, self.keys, self.archive)
        self.assertEqual(self.archive.read_bytes(), self.plaintext)
        self.assertEqual(self.requests[-1][1], "/JehutyPT/Werewolves/preview-payload-feature/payload.cms")
        self.run.update(id=1235, run_number=14, status="in_progress", conclusion=None)
        with self.assertRaisesRegex(ValueError, "superseded"):
            delivery.confirm(self.release, self.keys)

    def test_publisher_rechecks_both_mutable_decisions_despite_cached_success(self):
        self.cache = {}
        self.run.update(status="in_progress", conclusion=None)
        delivery.eligible(self.release, token="fixture")
        for record, changes, error in ((self.run, dict(run_attempt=3), "superseded"),
                                       (self.ref["object"], dict(sha="b" * 40), "branch moved")):
            with self.subTest(error=error), patch.dict(record, changes), self.assertRaisesRegex(ValueError, error):
                delivery.eligible(self.release, token="fixture")

    def test_only_latest_expected_success_qualifies_for_the_pi(self):
        for key, value in (("id", 1), ("run_number", 12), ("run_attempt", 3), ("workflow_id", 9),
                           ("name", "Other"), ("path", ".github/workflows/other.yml"),
                           ("repository", dict(self.run["repository"], id=1)),
                           ("head_repository", dict(self.run["repository"], full_name="fork/Werewolves")),
                           ("event", "pull_request"), ("event", "workflow_dispatch"),
                           ("head_sha", "b" * 40), ("head_branch", "feature/name"),
                           ("status", "queued"), ("conclusion", "failure"), ("conclusion", "cancelled")):
            with self.subTest(key=key, value=value), patch.dict(self.run, {key: value}):
                with self.assertRaises(ValueError):
                    delivery.eligible(self.release)
        with self.assertRaises(ValueError):
            delivery.eligible(self.release, token="fixture")
        for ref in (dict(ref="refs/tags/main"), dict(object=dict(type="tag", sha="a" * 40)),
                    dict(object=dict(type="commit", sha="a" * 12))):
            with self.subTest(ref=ref), patch.dict(self.ref, ref), self.assertRaises(ValueError):
                delivery.eligible(self.release)

    def test_reject_ambiguous_feature_refs_before_any_request(self):
        for branch in ("", "main", "HEAD", "refs/heads/topic", "tags/v1", "refs/tags/v1",
                       "preview-payload-main", "a" * 40, "abc1234", "--force", ".hidden", "../parent",
                       "/root", "dir//name", "dir/a.lock", "end.", "a?b", "a#b", "fork:topic",
                       "topic\nother", "x" * 256):
            with self.subTest(branch=branch), self.assertRaises(ValueError):
                delivery.eligible(dict(self.release, channel="feature", branch=branch))
        with self.assertRaises(ValueError):
            delivery.latest("../main", self.keys)
        self.assertEqual(self.requests, [])

    def test_metadata_rejects_wrong_channel_ambiguous_or_malformed_release(self):
        with self.assertRaises(ValueError):
            delivery.parse(self.raw, "feature")
        for change in (dict(branch="feature/x"), dict(sha="b" * 40), dict(workflow_sha="short"),
                       dict(digest="missing"), dict(attempt=True), dict(run_number=0), dict(run_id="1"),
                       dict(url="https://invalid.example/other")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                delivery.parse(metadata(dict(self.release, **change)), "main")
        self.raw = b'{"run_id":987,' + self.raw[1:]
        with self.assertRaises(ValueError):
            delivery.latest("main", self.keys)
        self.assertEqual(len(self.requests), 1)

    def test_forged_digest_and_valid_ci_metadata_do_not_authorize_payload(self):
        self.raw = metadata(dict(self.release, digest="c" * 64))
        forged = delivery.latest("main", self.keys)
        with self.assertRaises(ValueError):
            delivery.download(forged, self.keys, self.archive)
        self.assertFalse(any(path.endswith(".cms") for _, path, _ in self.requests))
        self.assertFalse(self.archive.exists())

    def test_single_successful_publisher_job_for_this_attempt_and_head_required(self):
        for key, value in (("name", "Publish feature " + self.job["name"].split()[-1]),
                           ("name", self.job["name"][:24]), ("run_id", 9), ("run_attempt", 1),
                           ("head_sha", "b" * 40), ("status", "queued"), ("conclusion", "failure")):
            with self.subTest(key=key, value=value), patch.dict(self.job, {key: value}):
                with self.assertRaises(ValueError):
                    delivery.eligible(self.release)
        for invalid in (dict(total_count=0, jobs=[]), dict(total_count=101),
                        dict(total_count=2, jobs=[self.job, self.job])):
            with self.subTest(jobs=invalid), patch.dict(self.jobs, invalid), self.assertRaises(ValueError):
                delivery.eligible(self.release)

    def test_only_missing_metadata_counts_as_no_publication(self):
        self.status = 404
        self.assertIsNone(delivery.latest("feature", self.keys))
        with self.assertRaises(ValueError):
            delivery.tip("main")
        for code in (301, 302, 307, 401, 403, 429, 503):
            self.status = code
            with self.subTest(code=code), self.assertRaises(ValueError):
                delivery.latest("main", self.keys)
        self.status = 200
        self.raw += b" " * 4096
        with self.assertRaises(ValueError):
            delivery.latest("main", self.keys)

    def test_replaced_metadata_or_changed_branch_prevents_fetch(self):
        with patch.object(self, "raw", metadata(dict(self.release, attempt=3))):
            with self.assertRaises(ValueError):
                delivery.download(self.release, self.keys, self.archive)
        self.ref["object"]["sha"] = "b" * 40
        with self.assertRaises(ValueError):
            delivery.download(self.release, self.keys, self.archive)
        self.assertFalse(any(path.endswith(".cms") for _, path, _ in self.requests))
        self.assertFalse(self.archive.exists())

    def test_reject_oversized_tampered_and_undecryptable_downloads_atomically(self):
        self.archive.write_bytes(b"previous")
        with patch.object(delivery, "MAX_PAYLOAD", len(self.payload) - 1), self.assertRaises(ValueError):
            delivery.download(self.release, self.keys, self.archive)
        self.payload = self.encrypted[:-1] + bytes([self.encrypted[-1] ^ 1])
        with self.assertRaisesRegex(ValueError, "digest"):
            delivery.download(self.release, self.keys, self.archive)
        # A matching digest cannot stand in for successful authenticated decryption.
        self.release.update(digest=hashlib.sha256(self.payload).hexdigest())
        self.publish()
        with self.assertRaisesRegex(ValueError, "decryption"):
            delivery.download(self.release, self.keys, self.archive)
        self.assertEqual(self.archive.read_bytes(), b"previous")
        self.assertEqual(list(self.archive.parent.iterdir()), [self.archive])


if __name__ == "__main__":
    unittest.main()
