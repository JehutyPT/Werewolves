"""Trusted CI entry points. Only the publisher can update channel refs."""

import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
import delivery
from payload import pack


def target():
    env = os.environ
    if env["GITHUB_REPOSITORY"] != delivery.REPOSITORY or env["GITHUB_REF"] != "refs/heads/main":
        raise ValueError("Run the preview workflow on the protected main branch")
    if env["GITHUB_EVENT_NAME"] == "push":
        return "main", "main"
    if env["GITHUB_EVENT_NAME"] != "workflow_dispatch" or env["GITHUB_RUN_ATTEMPT"] != "1":
        raise ValueError("Use a new manual dispatch to select a feature branch")
    branch = env["PREVIEW_BRANCH"]
    delivery.validate_branch(branch)
    return "feature", branch


def select():
    channel, branch = target()
    token = os.environ["GH_TOKEN"]
    main = delivery.tip("main", token)
    if main != os.environ["GITHUB_SHA"]:
        raise ValueError("This run no longer represents main")
    return channel, main if channel == "main" else delivery.tip(branch, token)


def seal(source, destination):
    """Encrypt before any bytes leave the build runner. The recipient cert is public."""
    with tempfile.TemporaryDirectory() as work:
        archive = Path(work, "site.zip")
        cert = Path(work, "recipient.pem")
        cert.write_text(os.environ["PREVIEW_RECIPIENT"])
        pack(source, archive, target()[0])
        subprocess.run(["openssl", "cms", "-encrypt", "-binary", "-outform", "DER", "-aes-256-gcm",
                        "-in", archive, "-out", destination, "-recip", cert, "-keyopt",
                        "rsa_padding_mode:oaep", "-keyopt", "rsa_oaep_md:sha256"], check=True)


def git(*args, data=b""):
    return subprocess.check_output(["git", *args], input=data).strip()


def previous(ref, release):
    """Replace only a channel we already own and only at the observed head."""
    remote = git("ls-remote", "--refs", "origin", ref)
    if not remote:
        return ""
    old = remote.split()[0].decode()
    git("fetch", "--no-tags", "--depth=1", "origin", old)
    if git("ls-tree", "--name-only", old).splitlines() != [b"payload.cms", b"release.json"]:
        raise ValueError("Refusing to overwrite an unrelated branch")
    prior = delivery.parse(git("show", old + ":release.json"), release["channel"])
    if hashlib.sha256(subprocess.check_output(
            ["git", "show", old + ":payload.cms"])).hexdigest() != prior["digest"]:
        raise ValueError("Existing channel payload does not match the recorded digest")
    if (release["run_number"], release["attempt"]) <= (prior["run_number"], prior["attempt"]):
        raise ValueError("An equal or newer package was already published")
    return old


def describe(payload):
    channel, branch = target()
    env = os.environ
    return dict(channel=channel, branch=branch, sha=env["PREVIEW_SHA"], workflow_sha=env["GITHUB_SHA"],
                run_id=int(env["GITHUB_RUN_ID"]), run_number=int(env["GITHUB_RUN_NUMBER"]),
                attempt=int(env["GITHUB_RUN_ATTEMPT"]), digest=hashlib.sha256(payload).hexdigest())


def publish(directory):
    attempt = int(os.environ["GITHUB_RUN_ATTEMPT"])
    file = directory / f"payload-{attempt}.cms"
    if file.is_symlink() or not file.is_file() or not 0 < file.stat().st_size <= delivery.MAX_PAYLOAD:
        raise ValueError("Missing or oversized encrypted package")
    payload = file.read_bytes()
    release = describe(payload)
    if delivery.release_id(release) != os.environ["PREVIEW_RELEASE_ID"]:
        raise ValueError("Source selection or encrypted artifact differs from the build job")
    channel = release["channel"]
    ref = "refs/heads/preview-payload-" + channel
    old = previous(ref, release)
    # No checkout, parent history or package extraction in the release tree.
    entries = []
    for name, data in (("payload.cms", payload), ("release.json", delivery.canonical(release))):
        blob = git("hash-object", "-w", "--stdin", data=data).decode()
        entries.append(f"100644 blob {blob}\t{name}\n")
    tree = git("mktree", data="".join(entries).encode())
    commit = git("-c", "user.name=github-actions[bot]", "-c",
                 "user.email=41898282+github-actions[bot]@users.noreply.github.com",
                 "commit-tree", tree, "-m", f"Encrypted {channel} preview {release['sha'][:12]}")
    delivery.eligible(release, os.environ["GH_TOKEN"])
    git("push", f"--force-with-lease={ref}:{old}", "origin", commit.decode() + ":" + ref)
    print(f"Published {channel} for {release['branch']} at {release['sha']}")


if __name__ == "__main__":
    os.umask(0o077)
    if sys.argv[1] == "select":
        channel, sha = select()
        print(f"Building {channel} at {sha}")
        with open(os.environ["GITHUB_OUTPUT"], "a") as output:
            print(f"channel={channel}\nsha={sha}", file=output)
    elif sys.argv[1] == "seal":
        file = Path(sys.argv[3])
        seal(Path(sys.argv[2]), file)
        with open(os.environ["GITHUB_OUTPUT"], "a") as output:
            print("release_id=" + delivery.release_id(describe(file.read_bytes())), file=output)
    elif sys.argv[1] == "publish":
        publish(Path(sys.argv[2]))
    else:
        sys.exit("Expected select, seal or publish")
