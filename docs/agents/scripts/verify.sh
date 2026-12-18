#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 ]]; then
    echo "Usage: $0 <base-commit>" >&2
    exit 2
fi
cd "$(git rev-parse --show-toplevel)"
base=$(git rev-parse --verify --end-of-options "$1^{commit}")

check_candidate() {
    local untracked
    untracked=$(git ls-files --others --exclude-standard)
    if [[ -n "$untracked" ]] || ! git diff --quiet --; then
        echo "Verification needs a complete staged or committed candidate. Inspect git status and isolate unrelated edits." >&2
        git status --short --untracked-files=all >&2
        exit 1
    fi
}

check_candidate
tree=$(git write-tree)
printf 'Verifying %s against %s\n' "$tree" "$base"
docs/agents/scripts/check-changes.sh "$base"
docs/agents/scripts/tests/check-changes-tests.sh

dotnet --version
for project in Werewolves.Core/Werewolves.Core.Tests Werewolves.Client.Tests; do
    dotnet restore "$project"
    dotnet build "$project" --no-restore
    DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE=false dotnet test "$project" --no-build --no-restore
done

check_candidate
final_tree=$(git write-tree)
if [[ "$tree" != "$final_tree" ]]; then
    echo "The staged candidate changed during verification. Re-run on the final candidate." >&2
    exit 1
fi
printf 'Verified tree %s\n' "$tree"
