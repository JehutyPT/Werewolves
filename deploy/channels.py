#!/usr/bin/env python3
"""Manage the two unattended previews from the original trusted Mac."""

import argparse
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import socket
import ssl
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent))
import preview
import trust


PORTS = {"main": 8443, "feature": 8444}


def private(path):
    if (path.is_symlink() or path.stat().st_uid != os.getuid() or path.stat().st_mode & 0o077):
        raise ValueError(f"Expected owner-only access to {path.name}")


def keys(state):
    """Keep package decryption independent of the existing HTTPS authority."""
    destination = state / "delivery"
    if not destination.exists() and not destination.is_symlink():
        with tempfile.TemporaryDirectory(dir=state) as work:
            folder = Path(work, "keys")
            folder.mkdir(mode=0o700)

            subprocess.run(["openssl", "req", "-new", "-x509", "-newkey", "rsa:3072", "-noenc",
                            "-days", "1825", "-subj", "/CN=Preview recipient", "-config", "/dev/null",
                            "-addext", "basicConstraints=critical,CA:FALSE",
                            "-addext", "keyUsage=critical,keyEncipherment",
                            "-keyout", "recipient.key", "-out", "recipient.pem"],
                           cwd=folder, stdin=subprocess.DEVNULL, stderr=subprocess.PIPE, check=True)
            folder.rename(destination)
    private(destination)
    private(destination / "recipient.key")
    cert = destination / "recipient.pem"
    if cert.is_symlink() or not cert.is_file():
        raise ValueError("Incomplete delivery key state")
    print("Delivery keys ready in", destination)


def request(state, leaf=None):
    from bootstrap import FILES

    credentials = state / "delivery"
    leaf = leaf or state
    private(credentials)
    private(credentials / "recipient.key")
    private(leaf / "key.pem")
    sources = {"recipient.key": credentials, "ca.pem": state, "cert.pem": leaf, "key.pem": leaf}
    files = {}
    for name in FILES:
        path = sources.get(name, preview.HERE) / name
        if path.is_symlink() or not path.is_file():
            raise ValueError(f"Missing or linked installation file {name}")
        files[name] = path.read_text()
    issuer = hashlib.sha256((state / "ca.crt").read_bytes()).hexdigest()
    return json.dumps(dict(issuer=issuer, files=files)).encode()


def certificates(ip, ca, expected):
    """Check both serving processes, even before a feature build is available."""
    context = ssl.create_default_context(cafile=ca)
    wanted = ssl.PEM_cert_to_DER_cert(expected.read_text())
    mismatches = []
    for channel, port in PORTS.items():
        with socket.create_connection((ip, port), timeout=12) as connection, \
                context.wrap_socket(connection, server_hostname=ip) as tls:
            print(f"{channel} HTTPS certificate expires {tls.getpeercert()['notAfter']}")
            if tls.getpeercert(binary_form=True) != wanted:
                mismatches.append(channel)
    if mismatches:
        raise ValueError(f"Unexpected certificate on {', '.join(mismatches)}. Check the original state and retry renewal.")


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["keys", "install", "certificates", "renew", "pause", "resume", "poll",
                                          "status", "rollback"])
    parser.add_argument("--host", required=True, help="Pinned SSH alias for the existing preview")
    parser.add_argument("--ip", help="Private ZeroTier IPv4 if different from the alias hostname")
    parser.add_argument("--channel", choices=PORTS, default="main")
    parser.add_argument("--state", type=Path, default=Path.home() / ".local/share/werewolves-preview")
    options = parser.parse_args(argv)
    if not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_.-]*", options.host):
        parser.error("Use a trusted SSH alias")
    if not options.ip:
        config = subprocess.check_output(["ssh", "-G", options.host]).decode()
        match = re.search(r"^hostname (\S+)$", config, re.MULTILINE)
        options.ip = match[1] if match else None
    ip = preview.private_address(options.ip)
    state = options.state.expanduser().resolve() / ip
    private(state)
    if any((folder / ".git").exists() for folder in (state, *state.parents)):
        raise ValueError("Keep the private trust directory outside Git")
    ca = state / "ca.pem"
    if not ca.is_file() or ca.is_symlink():
        raise ValueError("Use the existing installation's original trust state")
    action, channel = options.action, options.channel
    if action in ("install", "renew", "keys", "certificates") and channel != "main":
        parser.error("Keys, certificates and installation apply to both channels")
    if action == "keys":
        keys(state)
        return
    if action == "certificates":
        certificates(ip, ca, state / "cert.pem")
        return
    if action in ("install", "renew"):
        command = preview.ssh_command(options.host, "bootstrap.py", "install", "main", ip)
        with tempfile.TemporaryDirectory(dir=state) as work:
            leaf = state
            if action == "renew":
                leaf = Path(work)
                trust.issue(state, ip, leaf_dir=leaf)
            result = subprocess.check_output(command, input=request(state, leaf)).decode()
            certificates(ip, ca, leaf / "cert.pem")
            if action == "renew":
                for name in ("key.pem", "cert.pem"):
                    (leaf / name).replace(state / name)
        action = "install"
    else:
        command = preview.ssh_command(options.host, "bootstrap.py", action, channel, ip)
        result = subprocess.check_output(command, input=b"").decode()
    for name in (PORTS if action == "install" else [channel]):
        report = re.search(rf"^{name} current=(none|[a-f0-9]{{7,40}}) branch=\S+ paused=(yes|no)$",
                           result, re.MULTILINE)
        if not report:
            raise ValueError(f"Missing or invalid {name} status")
        print(report[0])
        if report[1] == "none":
            print(f"No {name} release has been installed yet.")
        elif action in ("install", "poll", "rollback"):
            port = PORTS[name]
            revision = preview.current(ip, port, ca)
            if revision != report[1][:12] and revision != report[1]:
                raise ValueError(f"The live {name} revision differs from the selected release")
            print(f"Verified {revision} at https://{ip}:{port}/")


if __name__ == "__main__":
    try:
        main(sys.argv[1:])
    except subprocess.CalledProcessError as error:
        sys.exit(f"{error.cmd[0]} failed with status {error.returncode}")
    except (OSError, ValueError, http.client.HTTPException) as error:
        sys.exit(str(error))
