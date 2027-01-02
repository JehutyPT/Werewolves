"""Per-address private CA and short-lived HTTPS leaf. Only the leaf is sent to the Pi."""

import os
from pathlib import Path
import ssl
import subprocess
import tempfile


def issue(state, ip, *, leaf_dir=None):
    state.mkdir(parents=True, exist_ok=True, mode=0o700)
    if state.is_symlink() or state.stat().st_uid != os.getuid() or state.stat().st_mode & 0o077:
        raise ValueError("Use a private state directory owned by the current user (mode 0700)")
    with tempfile.TemporaryDirectory(dir=state) as work:
        def openssl(*args):
            subprocess.run(["openssl", *args], cwd=work, check=True, stdin=subprocess.DEVNULL)

        req = ("req", "-config", "/dev/null", "-new", "-x509", "-newkey", "ec",
               "-pkeyopt", "ec_paramgen_curve:prime256v1", "-noenc")
        ca = state / "ca.pem"
        key = state / "ca.key"
        if ca.exists() != key.exists() or ca.is_symlink() or key.is_symlink():
            raise ValueError("Incomplete or unsafe CA state")
        if not ca.exists():
            # The permitted and excluded DNS constraints together disallow DNS names.
            openssl(*req, "-days", "1825", "-subj", "/CN=Werewolves private preview",
                    "-keyout", "ca.key", "-out", "ca.pem",
                    "-addext", "basicConstraints=critical,CA:TRUE,pathlen:0",
                    "-addext", "keyUsage=critical,keyCertSign,cRLSign",
                    "-addext", "extendedKeyUsage=serverAuth",
                    "-addext", "subjectKeyIdentifier=hash",
                    "-addext", f"nameConstraints=critical,permitted;IP:{ip}/255.255.255.255,"
                               "permitted;DNS:invalid,excluded;DNS:invalid")
            Path(work, "ca.key").chmod(0o600)
            Path(work, "ca.key").replace(key)
            Path(work, "ca.pem").replace(ca)
        if key.stat().st_mode & 0o077:
            raise ValueError("Protect the private CA key with mode 0600")

        openssl("x509", "-in", ca, "-outform", "DER", "-out", "ca.crt")
        openssl("x509", "-in", ca, "-noout", "-fingerprint", "-sha256")
        openssl(*req, "-days", "180", "-subj", "/CN=Werewolves",
                "-CA", ca, "-CAkey", key, "-keyout", "key.pem", "-out", "cert.pem",
                "-addext", "basicConstraints=critical,CA:FALSE",
                "-addext", "keyUsage=critical,digitalSignature",
                "-addext", "extendedKeyUsage=serverAuth",
                "-addext", "authorityKeyIdentifier=keyid:always",
                "-addext", "subjectAltName=IP:" + ip)
        openssl("verify", "-x509_strict", "-purpose", "sslserver", "-verify_ip", ip,
                "-CAfile", ca, "cert.pem")
        ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(
            Path(work, "cert.pem"), Path(work, "key.pem"))
        for name in ("ca.crt", "key.pem", "cert.pem"):
            path = Path(work, name)
            path.chmod(0o600)
            directory = leaf_dir if leaf_dir and name != "ca.crt" else state
            path.replace(directory / name)
    if leaf_dir is None:
        print("Transfer only the public Android certificate:", state / "ca.crt")
