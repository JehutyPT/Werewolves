# GitHub builds and Pi updates

| Installation | Private HTTPS port | What updates it |
| --- | --- | --- |
| Lobisomem | 8443 | A successful CI push build of the current protected `main` tip |
| Testes Lobisomem | 8444 | A successful manual run of CI on `main` selecting a branch in this repository |

Both use the same ZeroTier IP and certificate authority. Install them separately in Android Chrome. Each origin keeps its own saves, offline cache and rollback history. All feature branches share the test origin. Use fictional games there. Only preview code you trust to run on your phone, with access to that origin's storage and the clips served to the browser.

On the original Mac, look for the optional local guide at `~/.local/share/werewolves-preview/guides/Lobisomem-operations.md` and the Android setup sheet `Lobisomem-Android.pdf` beside it. Keep both files outside Git and accessible only to the owner. The installer neither creates nor requires them.

## Install on an existing Pi

On the original Mac, use a trusted checkout of the merged code and the same SSH alias and trust directory used for the [first install](README.md). If this is a new installation, first configure the GitHub environment and public certificate below. With those ready, the handoff is one command from the repository root.

```sh
python3 -B deploy/channels.py install --host pi-remote
```

The command reads the private IPv4 address from `ssh -G`. Add `--ip "$PREVIEW_IP"` if the SSH alias points elsewhere. For a custom trust parent, use the same `--state` as before. SSH requires the existing verified host key and may ask your agent to authorize one signature. The installer uses noninteractive sudo. Neither the phone nor the Pi needs a GitHub login.

Keep the original site on 8443 and leave 8444 free on that address. The Pi needs its existing ZeroTier interface, Python 3.13, OpenSSL 3, systemd, iproute2, useradd, the system CA bundle, a correct clock and outbound HTTPS to `api.github.com` and `raw.githubusercontent.com`. It needs no .NET runtime, incoming GitHub connection or public port. Limit both ports to your own devices in ZeroTier. Any permitted peer can fetch the static files and recordings.

Installation migrates the current and previous static main releases and the approved recordings already in the current site's Audio folder. The installer keeps the original files and disables the old manual deploy path. Installation and renewal restart both servers briefly. Normal updates use an atomic pointer change without a restart. An unavailable feed leaves the installed site in place and the timer retries. Before the first successful feature selection, 8444 returns 404. The command prints status and verifies populated sites over HTTPS. Repeating it refreshes the trusted scripts and units without resetting channel history or pauses.

## Select a feature from a phone

1. Push a trusted feature branch that includes the web preview and feature branding. Rebase older branches onto current main first.
2. In [GitHub Actions → CI](https://github.com/JehutyPT/Werewolves/actions/workflows/ci.yml), choose **Run workflow**. Leave **Use workflow from** on **main**. Enter the short branch name, for example `feature/my-change`, in the **branch** input. Run the workflow.
3. Wait for the run and its **Publish feature** job to succeed. The Pi checks about every five minutes. GitHub caching can add a further delay.
4. Open port 8444 in Chrome over ZeroTier. Confirm **Testes** and the first 12 commit characters beside **Versão** on **Início**. Choose **Procurar atualizações** and then **Atualizar agora** when ready. Wait for **Pronto para jogar sem ligação** before disconnecting. Close other windows of that installation before accepting an update.

From a terminal, the equivalent request is

```sh
gh workflow run ci.yml --repo JehutyPT/Werewolves --ref main -f branch=feature/my-change
```

Selecting a branch pins a single snapshot. New commits to that branch need another explicit request. As soon as GitHub reports a newer request, the updater rejects the earlier one, even if the new run fails. The installed version stays available. Use a fresh dispatch for features. For main, rerun **all** jobs on the current push if necessary.

CI runs on Linux. Pull requests build the web client and run checks without publishing. Main waits for the [managed checks](../docs/agents/dotnet.md) and deployment tests. A manual feature run skips those suites and validates the Release output before publication. A tag, fork or arbitrary commit ID cannot publish a preview.

Publishing to the Pi does not force the open app to reload. A complete waiting update can also activate when all windows of that origin close. Keep the current window open during play. A server rollback cannot restore browser data or make a newer save readable by older code.

## Check, pause and recover

Run from the original Mac. Replace `feature` with `main` for the regular installation. The HTTPS check needs no SSH signing.

```sh
export PREVIEW_HOST=pi-remote
export PREVIEW_IP="$(ssh -G "$PREVIEW_HOST" | awk '$1 == "hostname" {print $2}')"
python3 deploy/preview.py check --ip "$PREVIEW_IP" --port 8444
python3 deploy/channels.py status --host "$PREVIEW_HOST" --channel feature
python3 deploy/channels.py pause --host "$PREVIEW_HOST" --channel feature
python3 deploy/channels.py rollback --host "$PREVIEW_HOST" --channel feature
```

Rollback selects the preceding local release and pauses that channel. It needs a prior release and works without GitHub. Another rollback swaps back. A failed operation can leave the channel paused, so check status. A pause persists through restarts. To allow new versions again, resume and wait for the next timer or explicitly poll.

```sh
python3 deploy/channels.py resume --host "$PREVIEW_HOST" --channel feature
python3 deploy/channels.py poll --host "$PREVIEW_HOST" --channel feature
```

On the Pi, inspect the services and time of the next check with

```sh
systemctl list-timers 'werewolves-pull@*'
systemctl status werewolves-preview.service werewolves-feature.service
sudo journalctl -u werewolves-pull@main.service -u werewolves-pull@feature.service -n 40 --no-pager
```

Check the Actions run, branch tip, pause state, connectivity, time and disk space if the revision stays behind. The updater intentionally keeps its error logs terse. GitHub may serve the previous package or metadata for several minutes after a successful run. Wait for the next poll before requesting another build.

Unchanged polls fetch only the small public metadata file. Installing each new build uses six anonymous GitHub API calls across two checks. Each check requests fresh run and branch information so the decision to activate cannot reuse the lookup made before downloading. Rate limits, missing job history, changed tips, interrupted downloads or integrity failures leave the active version in place. If GitHub no longer retains the matching run, publish a fresh eligible build.

## One-time GitHub configuration

This setup is specific to `JehutyPT/Werewolves` and its protected CI workflow. Use a repository administrator account. Confirm the repository and workflow IDs in `delivery.py` before migrating repositories. Create a GitHub Actions environment named `preview-delivery`. Under deployment branches and tags select **Selected branches and tags** and allow only the branch **main**. Leave the environment free of secrets. Reserve the two generated branches `preview-payload-main` and `preview-payload-feature` for CI. Do not edit them or merge them into main.

Initialize a separate encryption key in the original trust directory and set the repository Actions variable from its **public certificate only**. Never share the directory, the CA key, the TLS key or `recipient.key`.

```sh
export PREVIEW_HOST=pi-remote
export PREVIEW_IP="$(ssh -G "$PREVIEW_HOST" | awk '$1 == "hostname" {print $2}')"
STATE="$HOME/.local/share/werewolves-preview/$PREVIEW_IP"
python3 deploy/channels.py keys --host "$PREVIEW_HOST"
gh variable set PREVIEW_RECIPIENT --repo JehutyPT/Werewolves < "$STATE/delivery/recipient.pem"
```

The key command reuses existing material. Maintain an encrypted backup. Keep the GitHub variable in sync with this installation. The public source, run metadata, branch names and encrypted bytes are visible on GitHub. The pipeline publishes no playable plaintext archive, private address, server credential or clip. CI builds the pinned source in a container without credentials. A trusted packager checks the silent worker inventory and seals it with OpenSSL CMS using AES-256-GCM and RSA-OAEP. A fresh main-only job with a short-lived GitHub token verifies the release ID and replaces only the observed channel ref using a Git lease. Each channel points at a single parentless snapshot. Older objects may still be retained by GitHub.

The Pi reads only static content. It authenticates GitHub over HTTPS, verifies the latest successful event and exact job in that attempt, and checks the branch tip before downloading and again before switching. The **Publish** job name includes a SHA-256 fingerprint of the canonical release fields, including the ciphertext digest. The short-lived Actions upload can expire without breaking the channel. The Pi checks and decrypts the payload, validates bounded ZIP entries and asset hashes, adds any approved local clips and rebuilds the offline cache version and gzip files.

Only the SSH installer changes the root-owned runtime in `/opt/werewolves-preview`. Two non-login users, `wwfetch-main` and `wwfetch-feature`, each update their own `/var/lib/werewolves-<channel>` content. Each HTTPS server runs under its own dynamic systemd identity. Downloaded files never become server programs or units.

## Renewal and verification

Check the certificates actually served on **both** ports over verified TLS. Before the 180-day HTTPS leaf expires, issue a new leaf with the existing Mac authority and refresh both services. The Android trust anchor stays the same.

```sh
python3 deploy/channels.py certificates --host "$PREVIEW_HOST"
python3 deploy/channels.py renew --host "$PREVIEW_HOST"
python3 deploy/channels.py certificates --host "$PREVIEW_HOST"
```

The certificate check reads both live expiry dates and compares the certificates with the Mac copy. It requires no SSH signature. Renewal keeps the original Mac leaf until both Pi services present the replacement. If SSH approval fails or the connection drops, verify the host and original trust directory and repeat `renew`. A dropped connection after remote activation can leave different leaves on the two machines. Repeat the live check after recovery. Renewal can also recover an expired leaf over the pinned SSH connection.

The separate recipient certificate lasts five years. For replacement, retain the previous delivery folder in protected backup storage, move it out of the endpoint directory, generate a fresh pair with `keys`, set the new public variable and reinstall. Publish new main and feature packages. The prior active sites remain usable while new packages are prepared. Changing the IP or replacing the HTTPS CA requires a new trust setup on Android.

Run `python3 -B -m unittest discover -s deploy -v` and `actionlint .github/workflows/ci.yml` for local checks. For end-to-end verification, compare the selected SHA in GitHub with `status`, the HTTPS check and the in-app revision after activation. Open both icons offline and resume distinct fictional saves. Check a rollback on the test channel, verify that main is unchanged and resume the test channel. See [browser and update checks](../Werewolves.Client.Web/README.md) for the opt-in Playwright suite.
