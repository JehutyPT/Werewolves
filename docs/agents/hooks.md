# Check staged changes

From the checkout root, run `docs/agents/scripts/check-changes.sh` to check
the index against HEAD, or against an empty tree before the first commit.
Pass one base commit to include already committed changes. For example,
`docs/agents/scripts/check-changes.sh "$(git merge-base origin/main HEAD)"`
checks the candidate since the branch point. The base must be available
locally. A clean CI checkout checks exactly the checked-out commit. Unstaged
changes are excluded in both modes.

Git checks added lines for whitespace errors and conflict markers, allowing
CRLF. The script reads changed project (`*.*proj` and `*.slnx`), build
(`*.props`, `*.targets`) and resource (`*.resx`, `*.xml`, `*.xaml`) files
from the index and checks their XML with `xmllint --nonet`. Install Bash,
Git and `xmllint` if missing (`libxml2-utils` on Ubuntu). A normal run
needs no network, build, restore or test suite. It never fixes or stages
files. Whole-file C# formatting remains advisory because older files have
unrelated formatting differences.

## Enable the optional pre-commit hook

Only enable tracked hooks in trusted checkouts. Git executes the version
on disk, which can change when switching branches. Inspect the active
configuration and hooks first.

```sh
git config --show-scope --show-origin --get-all core.hooksPath
ls -la "$(git rev-parse --git-path hooks)"
git config --bool --get extensions.worktreeConfig
```

An unset key prints nothing. If a hooks path is configured at any scope
or there are existing hooks beyond Git's samples, leave the path alone.
Use the manual check above or add `docs/agents/scripts/check-changes.sh || exit 1`
to the existing pre-commit chain from the checkout root, preserving its
other commands. Remove just that call to reverse the change.

If there are no existing hooks and you trust **all** linked checkouts,
run `git config --local core.hooksPath .githooks`. Local config is shared
by linked worktrees. Git resolves this relative path in each one, so a
branch missing the hook will skip the check. To remove the setting use
`git config --local --unset core.hooksPath '^\.githooks$'`.

To enable the hook in **one** checkout, use `--worktree` instead of
`--local` for both commands only when `extensions.worktreeConfig` already
reports `true`. Otherwise Git treats `--worktree` as `--local`. Use the
manual check if the other worktrees should stay unaffected.

Run `docs/agents/scripts/tests/check-changes-tests.sh` to exercise real
commits in a disposable repository and linked checkout.
