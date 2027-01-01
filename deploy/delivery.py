"""Verify the encrypted static preview against GitHub Actions before activation."""

from contextlib import contextmanager
import hashlib
import http.client
import json
from pathlib import Path
import re
import secrets
import subprocess
import tempfile


REPOSITORY = "JehutyPT/Werewolves"
REPOSITORY_ID = 728823006
WORKFLOW_ID = 277678750
MAX_PAYLOAD = 33 * 1024 * 1024
SHA = re.compile("[0-9a-f]{40}")


def validate_branch(branch: str) -> None:
    """Accept only simple feature branch names, always resolved under refs/heads/."""
    if (not isinstance(branch, str) or not 1 <= len(branch) <= 255
            or branch.lower().split("/")[0] in ("main", "head", "refs", "heads", "tags")
            or branch.lower().startswith("preview-payload-") or ".." in branch
            or re.fullmatch("[a-fA-F0-9]{7,64}", branch)
            or any(not re.fullmatch("[a-zA-Z0-9_][a-zA-Z0-9_.-]*", part)
                   or part.endswith((".", ".lock")) for part in branch.split("/"))):
        raise ValueError("Invalid feature branch")


def _validate(release):
    numbers = ("run_id", "run_number", "attempt")
    if (not isinstance(release, dict)
            or release.keys() != {"channel", "branch", "sha", "workflow_sha", "digest", *numbers}
            or any(type(release[key]) is not int or release[key] <= 0 for key in numbers)
            or any(not isinstance(release[key], str) or not SHA.fullmatch(release[key])
                   for key in ("sha", "workflow_sha"))
            or not isinstance(release["digest"], str) or not re.fullmatch("[0-9a-f]{64}", release["digest"])):
        raise ValueError("Invalid preview metadata")
    if release["channel"] == "feature":
        validate_branch(release["branch"])
    elif (release["channel"] != "main" or release["branch"] != "main"
          or release["sha"] != release["workflow_sha"]):
        raise ValueError("Invalid main release")


def canonical(release: dict) -> bytes:
    _validate(release)
    return json.dumps(release, sort_keys=True, separators=(",", ":")).encode()


def release_id(release: dict) -> str:
    return hashlib.sha256(canonical(release)).hexdigest()


def parse(raw: bytes, channel: str) -> dict:
    release = json.loads(raw)
    if canonical(release) != raw.strip() or release["channel"] != channel:
        raise ValueError("Unexpected preview metadata or channel")
    return release


@contextmanager
def _get(host, path, *, token=None, optional=False):
    # Direct HTTPS only. Do not follow redirects or disclose credentials in errors.
    headers = {"User-Agent": "werewolves-preview", "Cache-Control": "no-cache"}
    if token is not None:
        if not token.isascii() or not token.isprintable() or not token:
            raise ValueError("Invalid GitHub token")
        headers["Authorization"] = "Bearer " + token
    connection = http.client.HTTPSConnection(host, timeout=20)
    try:
        connection.request("GET", path, headers=headers)
        with connection.getresponse() as response:
            if optional and response.status == 404:
                yield None
            elif response.status == 200:
                yield response
            else:
                raise ValueError(f"GitHub returned status {response.status}")
    finally:
        connection.close()


def _read(response, limit):
    data = response.read(limit + 1)
    if len(data) > limit:
        raise ValueError("Oversized GitHub response")
    return data


def _api(path, token, *, fresh=False):
    # GitHub can serve a cached decision despite no-cache. Give mutable checks
    # independent URLs even when the Pi rechecks immediately before activation.
    if fresh:
        separator = "&" if "?" in path else "?"
        path += f"{separator}check={secrets.token_hex(16)}"
    with _get("api.github.com", f"/repos/{REPOSITORY}/{path}", token=token) as response:
        data = json.loads(_read(response, 256 * 1024))
        if not isinstance(data, dict):
            raise ValueError("Unexpected GitHub response")
        return data


def tip(branch: str, token: str | None = None) -> str:
    if branch != "main":
        validate_branch(branch)
    ref = _api(f"git/ref/heads/{branch}", token, fresh=True)
    commit = ref.get("object")
    if (ref.get("ref") != "refs/heads/" + branch or not isinstance(commit, dict)
            or commit.get("type") != "commit" or not isinstance(commit.get("sha"), str)
            or not SHA.fullmatch(commit["sha"])):
        raise ValueError("Missing or invalid branch tip")
    return commit["sha"]


def _matches(record, expected):
    return all(key in record and type(record[key]) is type(value) and record[key] == value
               for key, value in expected.items())


def _check_publication(release):
    # The trusted main workflow records the full metadata digest in its publishing
    # job name. Read that attempt directly, independently of the payload branch.
    path = f"actions/runs/{release['run_id']}/attempts/{release['attempt']}/jobs?per_page=100"
    result = _api(path, None)
    jobs = result.get("jobs")
    if (not isinstance(jobs, list) or result.get("total_count") != len(jobs)
            or not all(isinstance(job, dict) for job in jobs)):
        raise ValueError("Incomplete CI job list")
    name = f"Publish {release['channel']} {release_id(release)}"
    publish = [job for job in jobs if job.get("name") == name]
    expected = dict(run_id=release["run_id"], run_attempt=release["attempt"],
                    head_sha=release["workflow_sha"], status="completed", conclusion="success")
    if len(publish) != 1 or not _matches(publish[0], expected):
        raise ValueError("Missing or ambiguous CI publication")


def eligible(release: dict, token: str | None = None) -> None:
    """The publishing job is still running. Installation requires completed success."""
    _validate(release)
    event = "push" if release["channel"] == "main" else "workflow_dispatch"
    # Filtering for successful runs or a specific SHA would hide a superseding run.
    runs = _api(f"actions/workflows/{WORKFLOW_ID}/runs?branch=main&event={event}&per_page=1",
                token, fresh=True).get("workflow_runs")
    if not isinstance(runs, list) or len(runs) != 1 or not isinstance(runs[0], dict):
        raise ValueError("Missing latest CI run")
    run = runs[0]
    for key in ("repository", "head_repository"):
        repo = run.get(key)
        if not isinstance(repo, dict) or repo.get("id") != REPOSITORY_ID or repo.get("full_name") != REPOSITORY:
            raise ValueError("Unexpected CI repository")
    expected = dict(id=release["run_id"], run_number=release["run_number"], run_attempt=release["attempt"],
                    workflow_id=WORKFLOW_ID, name="CI", path=".github/workflows/ci.yml",
                    event=event, head_branch="main", head_sha=release["workflow_sha"],
                    status="completed" if token is None else "in_progress",
                    conclusion="success" if token is None else None)
    if not _matches(run, expected):
        raise ValueError("Preview CI run is ineligible or superseded")
    if token is None:
        _check_publication(release)
    if tip(release["branch"], token) != release["sha"]:
        raise ValueError("Preview branch moved")


def _raw(channel, filename, *, optional=False):
    if channel not in ("main", "feature"):
        raise ValueError("Unknown preview channel")
    return _get("raw.githubusercontent.com", f"/{REPOSITORY}/preview-payload-{channel}/{filename}",
                optional=optional)


def latest(channel: str, credentials: Path) -> dict | None:
    """Read an untrusted candidate. Only download and confirm authorize a change."""
    with _raw(channel, "release.json", optional=True) as response:
        if response is None:
            return None
        return parse(_read(response, 4096), channel)


def confirm(release: dict, credentials: Path) -> None:
    if latest(release["channel"], credentials) != release:
        raise ValueError("Preview publication changed")
    eligible(release)


def download(release: dict, credentials: Path, archive: Path) -> None:
    confirm(release, credentials)
    with tempfile.TemporaryDirectory(dir=archive.parent) as scratch:
        encrypted = Path(scratch) / "payload.cms"
        digest = hashlib.sha256()
        with _raw(release["channel"], "payload.cms") as response, encrypted.open("xb") as output:
            while chunk := response.read(64 * 1024):
                if output.tell() + len(chunk) > MAX_PAYLOAD:
                    raise ValueError("Oversized preview")
                digest.update(chunk)
                output.write(chunk)
        if digest.hexdigest() != release["digest"]:
            raise ValueError("Unexpected preview digest")

        # OpenSSL can emit partial plaintext before detecting a failed authentication tag.
        pending = Path(scratch) / "pending.zip"
        result = subprocess.run(["openssl", "cms", "-decrypt", "-binary", "-inform", "DER",
                                 "-inkey", credentials / "recipient.key", "-in", encrypted, "-out", pending],
                                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        if result.returncode or not pending.stat().st_size:
            raise ValueError("Preview decryption failed")
        pending.chmod(0o600)
        pending.replace(archive)
