# Private Android preview over ZeroTier

The Pi serves static files and runs no game code. The phone can reopen the application offline after the first complete download. Connect to ZeroTier again to fetch a new release.

**For automatic updates and feature previews**, follow [GitHub builds and Pi updates](updates.md). GitHub builds the selected revision and the Pi checks for changes about every five minutes. The Mac can be off. The two Android apps have separate saved games.

The instructions below cover the initial single-site install from the Mac and standalone manual operation. Prepare that site first with the default port and any local recordings you want to keep. After migration, use `channels.py` for updates, rollback and renewal. The old installer will refuse to change the migrated site. The read-only HTTPS `check` command still works on either port.

## Requirements

- On the Mac, use Python 3.12 or later, OpenSSL 3 or later, Git, SSH and the [repository SDK](../docs/agents/dotnet.md). The optional `brotli` command adds Brotli alongside gzip. Only `sync` needs the authenticated GitHub CLI.
- On the Pi, use Raspberry Pi OS Lite with Python 3.13, systemd, iproute2 and ZeroTier. The installer uses a pinned SSH alias with noninteractive `sudo`. It works with 32-bit ARM. It installs no packages.
- On Android, use Chrome, an authorized ZeroTier device and a stable private network address for the Pi. Keep the same HTTPS address and port for subsequent updates. Browser storage belongs to that origin and browser profile.
- Use only a trusted checkout. The installer streams the reviewed Pi helper to the existing administrator account, which runs it as root. The static server itself runs under a separate dynamic identity. It binds to the specified private IPv4 address and its ZeroTier interface. **Any peer allowed to reach that port can download the site and its bundled clips.** Restrict your ZeroTier access rules if necessary. Never forward the port from a public router. Game data remains in browser storage.

## First install

Run these commands from the repository root. Set `PREVIEW_HOST` to an existing trusted SSH alias for the Pi. The example derives the IP from a ZeroTier SSH alias. If your alias instead names the LAN host, set `PREVIEW_IP` separately to the Pi's ZeroTier address.

```sh
export PREVIEW_HOST=pi-remote
export PREVIEW_IP="$(ssh -G "$PREVIEW_HOST" | awk '$1 == "hostname" {print $2}')"
ssh -o StrictHostKeyChecking=yes "$PREVIEW_HOST" 'ip -4 address show; sudo -n true'
python3 deploy/preview.py install --host "$PREVIEW_HOST" --ip "$PREVIEW_IP"
```

The default port is 8443. For another unprivileged port use the same `--port` on all commands. The installer confirms the IP is assigned to a ZeroTier interface on that Pi. It refuses to overwrite an unrelated service, alternate issuer or existing binding. It validates the deployed revision over HTTPS before reporting success.

By default the build uses a fresh snapshot of committed HEAD, including when you are on a feature branch. Local edits and ignored files stay out. Add the following option to include selected local clips in this private build.

```sh
--audio "$PWD/Werewolves.Client/Resources/Raw/Audio"
```

Only `night.wav`, `wolf-howl.mp3` and `bear-growl.mp3` are eligible. See [field recordings](../Werewolves.Client/docs/audio-recordings.md). Keep your clips and private outputs out of GitHub, CI logs and uploaded artifacts.

### Install the Android trust certificate

The first install creates a private certificate authority for the selected IP. To prepare it before deploying, run `python3 deploy/preview.py trust --ip "$PREVIEW_IP"`. The public certificate remains unchanged on subsequent runs. Do **not** export the directory or any key.

```sh
STATE="$HOME/.local/share/werewolves-preview/$PREVIEW_IP"
openssl x509 -in "$STATE/ca.crt" -inform DER -noout -fingerprint -sha256
python3 deploy/preview.py check --ip "$PREVIEW_IP"
```

Run `check` after installation. It verifies the server certificate and prints the deployed revision. Use Python linked to OpenSSL 3 or later for these checks. The macOS version of curl linked to LibreSSL 3.3.6 can reject the CA's IP constraint with a “permitted subtree violation”.

1. Transfer only `ca.crt` from that directory to Android using a trusted channel, for example a USB cable. Confirm its SHA-256 fingerprint against the Mac. The CLI reports this fingerprint when it prepares the certificate.
2. On Android, open **Settings → Security & privacy → More security settings → Encryption & credentials → Install a certificate → CA certificate**. Labels vary by device. Choose the transferred file and confirm the system prompts. This is a device trust decision. The CA is limited to server authentication and carries an exact-IP constraint, but platform trust anchors may ignore constraints. Keep the signing key private even on a trusted network. Remove this CA from the device when retiring the preview.
3. Join ZeroTier, then open the HTTPS URL printed by the CLI in Chrome. If Chrome warns about the certificate, stop and check the IP, clock and installed CA. An exception page will not give a reliable secure context for the service worker.
4. Use **Install app** or **Add to Home screen** in Chrome. Wait for offline readiness before disconnecting. Use fictional Players to smoke test a new game, reload, resume, and reopen in airplane mode. If an update is waiting, return to Landing and accept it when ready. Changes never trigger a forced reload.

The default state parent is `~/.local/share/werewolves-preview`. Override it with `--state /absolute/private/parent` consistently, outside all Git checkouts. The CLI appends the IP and requires this endpoint directory to be owned by the current user with mode 0700. Keep an encrypted backup. The CA lasts five years and the leaf lasts 180 days. Repeat **install** before the leaf expires, using the original state parent. The Pi gets only the leaf certificate and its private key over SSH. Losing the CA or changing the IP requires explicit reprovisioning and updating trust on the phone.

## Publish and roll back

```sh
python3 deploy/preview.py deploy --host "$PREVIEW_HOST" --ip "$PREVIEW_IP"
python3 deploy/preview.py check --ip "$PREVIEW_IP"
python3 deploy/preview.py rollback --host "$PREVIEW_HOST" --ip "$PREVIEW_IP"
```

`deploy` publishes committed HEAD. `check` reports the revision served over verified HTTPS. `rollback` uses pinned SSH to swap the current and previous releases, including their matching service and TLS files. It restarts the server and verifies HTTPS afterwards, so the existing server need not be reachable over HTTPS to begin recovery. If a previous leaf has expired, renew via `install` with the original CA and desired build instead. These changes take effect after the phone checks for and activates an update. They do not rewrite browser saves, and an older build may not understand a newer save. Keep the same `--audio` option on every publish that needs the local clips.

For an already published .NET 10 PWA, supply its `wwwroot` and the matching 7–40 character lowercase Git revision. Use the same `--audio` source if the build contains recordings. Validation is local and never connects to the Pi.

```sh
REVISION="$(git rev-parse --short=12 HEAD)"
OUT="$(mktemp -d)"
dotnet publish Werewolves.Client.Web/Werewolves.Client.Web.csproj -c Release \
  -p:PreviewRevision="$REVISION" -o "$OUT"
python3 deploy/preview.py validate --wwwroot "$OUT/wwwroot" --revision "$REVISION"
python3 deploy/preview.py deploy --host "$PREVIEW_HOST" --ip "$PREVIEW_IP" \
  --wwwroot "$OUT/wwwroot" --revision "$REVISION"
```

Use a clean checkout for this example. The revision is a caller-provided label for prepared builds. `install` accepts the same prepared output. The CLI checks the .NET service-worker inventory and content hashes, verifies that the worker and inventory refer to the same build, and regenerates compressed representations from those bytes. It excludes unrelated files. The Pi unpacks to a private staging directory. A renewal checks the TLS pair and server script before switching. Each release includes a separate static directory, its runtime files and its rollback target. A single atomic switch selects the release. On install or rollback, systemd waits for the server to bind and signal readiness. An activation error restores the prior unit and release and attempts to restart the previous service. A staging failure leaves both active and rollback releases available. A following successful publish keeps only the last two releases.

### Opt in to successful main builds

```sh
python3 deploy/preview.py sync --host "$PREVIEW_HOST" --ip "$PREVIEW_IP"
```

This one-shot command checks the current origin main tip against the latest push CI for that exact commit on JehutyPT/Werewolves. If that run succeeded and the revision differs from the live one, it fetches that commit, builds its snapshot on the Mac, rechecks the CI result and tip and publishes over verified SSH. A failed or pending tip leaves the preview unchanged. An unchanged revision skips the build, including when local recordings changed. Use `deploy` for fresh recordings. The Pi needs neither GitHub credentials nor a CI runner.

Use `--audio` on the sync command to opt into local clips. Stop any existing Mac sync loop before [switching to unattended updates](updates.md).

## Operations and verification

The installer owns `/opt/werewolves-preview` and `/etc/systemd/system/werewolves-preview.service`. It does not configure SSH, public DNS, firewall rules, or other web services. At startup, the service waits for the network and ZeroTier service, then retries every ten seconds if the private interface or address is not ready. An ordinary content deployment reuses the active runtime without restarting the service. Repeat `install` to refresh the service and its leaf certificate.

```sh
ssh -o StrictHostKeyChecking=yes "$PREVIEW_HOST" \
  'systemctl is-active werewolves-preview.service; sudo -n journalctl -u werewolves-preview.service -n 15 --no-pager'
```

Check the HTTPS headers with the same `STATE` directory as above. Replace 8443 if you chose a different port.

```sh
python3 - "$PREVIEW_IP" 8443 "$STATE/ca.pem" <<'PY'
import http.client, ssl, sys

ip, port, ca = sys.argv[1:]
tls = ssl.create_default_context(cafile=ca)
for path in ("/_framework/dotnet.js", "/service-worker.js", "/missing.js"):
    client = http.client.HTTPSConnection(ip, int(port), context=tls, timeout=12)
    client.request("HEAD", path, headers={"Accept-Encoding": "gzip, br"})
    response = client.getresponse()
    print(path, response.status)
    for name in ("X-Preview-Revision", "Content-Type", "Content-Encoding", "Cache-Control"):
        print(name, response.getheader(name))
    client.close()
PY
```

Expect HTTP 200, the selected revision, `text/javascript` and `no-cache, must-revalidate` for both scripts. Expect 404 for `/missing.js`. If staging fails, run `check` to confirm the previous revision. If the SSH connection drops during activation, check the current revision before retrying. To take the site offline without deleting releases or certificates, use `sudo systemctl disable --now werewolves-preview.service` on the Pi.

Run `python3 -B deploy/test_preview.py -v` for isolated tests. They use temporary local keys and a verified loopback TLS connection. They do not check a physical phone, private network connectivity, real SSH access or systemd startup. Record those observations separately when deploying.
