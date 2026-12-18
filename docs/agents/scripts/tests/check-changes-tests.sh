#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT

# Keep real commits, hooks and user configuration isolated from the caller.
unset GIT_DIR GIT_COMMON_DIR GIT_WORK_TREE GIT_INDEX_FILE GIT_OBJECT_DIRECTORY GIT_ALTERNATE_OBJECT_DIRECTORIES
export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
git init -q "$tmp/repo"
cd "$tmp/repo"
git config user.name Tester
git config user.email test@example.org
git config core.hooksPath "$root/.githooks"

reject() {
  local expected=$1
  shift
  if "$@" >"$tmp/output" 2>&1 || ! grep -Fq -- "$expected" "$tmp/output"; then
    echo "Expected failure mentioning $expected from $*" >&2
    cat "$tmp/output" >&2
    exit 1
  fi
}

printf 'bad \r\n' > 'first file'
git add 'first file'
reject 'first file' git commit -qm bad
printf 'clean\r\n' > 'first file'
git add 'first file'
git commit -qm root

printf '<<<<<<< mine\r\n=======\r\n>>>>>>> theirs\r\n' > 'first file'
git add 'first file'
printf 'unstaged repair\n' > 'first file'
reject 'first file' git commit -qm conflict

xml='Resources & UI.resx'
printf '<broken>\r\n' > "$xml"
git add 'first file' "$xml"
printf '<ok/>\r\n' > "$xml"
before=$(git write-tree)
reject "$xml" git commit -qm broken
test "$(git write-tree)" = "$before"
test "$(cat "$xml")" = $'<ok/>\r'

git add "$xml"
printf '<broken> \n' > "$xml"
before=$(git write-tree)
git commit -qm valid
test "$(git rev-parse 'HEAD^{tree}')" = "$before"
test "$(cat "$xml")" = '<broken> '

check="$root/docs/agents/scripts/check-changes.sh"
base=$(git rev-parse HEAD)
printf '<wrong>' > 'Directory.Build.props'
git add Directory.Build.props
git commit --no-verify -qm imported
"$check"
reject Directory.Build.props "$check" "$base"

printf '<Project/>\n' > Directory.Build.props
git add Directory.Build.props
"$check" "$base"
git commit -qm repair
reject 'usage' "$check" HEAD HEAD
reject 'Invalid base commit' "$check" --help

printf 'bad \n' > imported.txt
git add imported.txt
git commit --no-verify -qm imported-space
reject imported.txt "$check" HEAD^
printf 'repair\n' > imported.txt
git add imported.txt
git commit -qm repair-space

# The default relative hooksPath must work inside linked checkouts too.
mkdir -p .githooks docs/agents/scripts
cp "$root/.githooks/pre-commit" .githooks/
cp "$check" docs/agents/scripts/
git config core.hooksPath .githooks
printf '<wrong>' > 'old name'
git add .githooks docs 'old name'
git commit -qm fixtures
git worktree add -q --detach "$tmp/linked" HEAD
cd "$tmp/linked"
git mv 'old name' 'new name.targets'
reject 'new name.targets' git commit -qm rename
printf '<Project/>\n' > 'new name.targets'
git add 'new name.targets'
git mv Directory.Build.props app.csproj
git rm -q -- "$xml"
git commit -qm changes
printf '<invalid>' > app.csproj
git add app.csproj
reject app.csproj git commit -qm malformed

echo 'check-changes tests passed'
