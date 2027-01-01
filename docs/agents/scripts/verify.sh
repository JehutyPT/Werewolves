#!/usr/bin/env bash
set -euo pipefail

if (( $# < 1 || $# > 2 )) || [[ $# == 2 && $2 != cardinality && $2 != remaining ]]; then
    echo "Usage: $0 <base-commit> [cardinality|remaining]" >&2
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

verify_project() {
    local project=$1
    shift
    dotnet restore "$project"
    dotnet build "$project" --no-restore
    DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE=false dotnet test "$project" --no-build --no-restore \
        "$@" -- RunConfiguration.TreatNoTestsAsError=true
}

dotnet --version
core=Werewolves.Core/Werewolves.Core.Tests
cardinality=Werewolves.Core.Tests.Integration.SimulationExecutionTests.ExecuteBatch_WithCardinalityRoleHolders_SafetyRepresentativeCompletesAllOneThousandAttempts
case ${2-} in
    cardinality) verify_project "$core" --filter "FullyQualifiedName=$cardinality" ;;
    remaining)   verify_project "$core" --filter "FullyQualifiedName!=$cardinality" ;;
    *)           verify_project "$core" ;;
esac
if [[ ${2-} != remaining ]]; then
    verify_project Werewolves.Client.Tests
fi

check_candidate
final_tree=$(git write-tree)
if [[ "$tree" != "$final_tree" ]]; then
    echo "The staged candidate changed during verification. Re-run on the final candidate." >&2
    exit 1
fi
printf 'Verified tree %s\n' "$tree"
