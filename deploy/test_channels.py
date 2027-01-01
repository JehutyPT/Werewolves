"""Mac handoff checks use local certificates and capture a single SSH request."""

import json
from pathlib import Path
import ssl
import subprocess
import tempfile
import threading
import unittest
from unittest.mock import patch

import channels
import serve
import trust


class Channels(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.ip = "10.77.0.1"
        self.state = Path(temp.name).resolve() / self.ip
        self.options = ["--ip", self.ip, "--host", "test-alias", "--state", temp.name]
        trust.issue(self.state, self.ip)

    def test_only_the_expected_files_cross_the_ssh_boundary(self):
        channels.main(["keys", *self.options])
        credentials = self.state / "delivery"
        public = (credentials / "recipient.pem").read_bytes()
        channels.main(["keys", *self.options])
        self.assertEqual(public, (credentials / "recipient.pem").read_bytes())
        response = b"main current=123456789abc branch=legacy paused=no\nfeature current=none branch=none paused=no\n"
        with patch("subprocess.check_output", return_value=response) as ssh, \
                patch("channels.certificates"), \
                patch("preview.current", return_value="123456789abc") as current:
            channels.main(["install", *self.options])
            ssh.assert_called_once()
            arguments = ssh.call_args.args[0]
            self.assertIn("StrictHostKeyChecking=yes", arguments)
            self.assertIn("ForwardAgent=no", arguments)
            self.assertIn("BatchMode=yes", arguments)
            self.assertEqual(arguments[-2], "test-alias")
            request = ssh.call_args.kwargs["input"]
            files = json.loads(request)["files"]
            self.assertNotIn("recipient.pem", files)
            self.assertIn("recipient.key", files)
            self.assertIn("key.pem", files)
            self.assertNotIn((self.state / "ca.key").read_text(), files.values())
            self.assertFalse(any("PRIVATE KEY" in part for part in arguments))
            current.assert_called_once_with(self.ip, 8443, self.state / "ca.pem")

    def test_status_uses_an_alias_without_sending_any_material(self):
        def command(args, **kwargs):
            if "-G" in args:
                return f"hostname {self.ip}\n".encode()
            self.assertEqual(kwargs["input"], b"")
            self.assertTrue(args[-1].endswith("status feature " + self.ip))
            return b"feature current=none branch=none paused=no\n"

        with patch("subprocess.check_output", side_effect=command):
            channels.main(["status", "--host", "test-alias", "--channel", "feature",
                           "--state", str(self.state.parent)])

    def test_mismatched_response_or_untrusted_credentials_fail_closed(self):
        channels.main(["keys", *self.options])
        response = b"feature current=abcde12345aa branch=topic paused=yes\n"
        with patch("subprocess.check_output", return_value=response), \
                patch("preview.current", return_value="123456789abc"), self.assertRaises(ValueError):
            channels.main(["rollback", "--channel", "feature", *self.options])
        (self.state / "delivery/recipient.key").chmod(0o644)
        with patch("subprocess.check_output") as ssh, self.assertRaises(ValueError):
            channels.main(["install", *self.options])
        ssh.assert_not_called()

    def test_denied_renewal_keeps_the_installed_pair_and_authority(self):
        channels.main(["keys", *self.options])
        originals = {name: (self.state / name).read_bytes() for name in ("ca.crt", "key.pem", "cert.pem")}
        with patch("subprocess.check_output", side_effect=subprocess.CalledProcessError(255, ["ssh"])), \
                self.assertRaises(subprocess.CalledProcessError):
            channels.main(["renew", *self.options])
        for name, data in originals.items():
            self.assertEqual((self.state / name).read_bytes(), data)

    def test_renewal_promotes_only_a_confirmed_pair(self):
        channels.main(["keys", *self.options])
        cert = self.state / "cert.pem"
        previous = cert.read_bytes()
        response = b"main current=123456789abc branch=legacy paused=no\nfeature current=none branch=none paused=no\n"
        with patch("subprocess.check_output", return_value=response) as ssh, \
                patch("preview.current", return_value="123456789abc"), \
                patch("channels.certificates", side_effect=[ValueError("old server"), None]):
            with self.assertRaises(ValueError):
                channels.main(["renew", *self.options])
            self.assertEqual(cert.read_bytes(), previous)
            channels.main(["renew", *self.options])
            self.assertNotEqual(cert.read_bytes(), previous)
            files = json.loads(ssh.call_args.kwargs["input"])["files"]
            self.assertEqual(cert.read_text(), files["cert.pem"])
            ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(cert, self.state / "key.pem")

    def test_live_check_distinguishes_two_valid_leaves_from_the_same_authority(self):
        ip = "127.0.0.1"
        state = self.state.parent / ip
        ports = {}
        for channel in ("main", "feature"):
            trust.issue(state, ip)
            server = serve.Site((ip, 0), state / "current", state / "cert.pem", state / "key.pem")
            self.addCleanup(server.server_close)
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            self.addCleanup(server.shutdown)
            ports[channel] = server.server_port
        with patch.dict(channels.PORTS, ports), self.assertRaisesRegex(ValueError, "main"):
            channels.certificates(ip, state / "ca.pem", state / "cert.pem")
        with patch.dict(channels.PORTS, dict.fromkeys(ports, ports["feature"])):
            channels.certificates(ip, state / "ca.pem", state / "cert.pem")
            with self.assertRaises(ssl.SSLCertVerificationError):
                channels.certificates(ip, self.state / "ca.pem", state / "cert.pem")


if __name__ == "__main__":
    unittest.main()
