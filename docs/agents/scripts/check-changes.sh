#!/usr/bin/env bash
set -euo pipefail

export GIT_NO_LAZY_FETCH=1
if (( $# > 1 )); then
  echo "usage: $0 [base-commit]" >&2
  exit 2
fi
if (( $# == 1 )); then
  if ! base=$(git rev-parse --verify --quiet --end-of-options "$1^{commit}"); then
    echo "Invalid base commit: $1" >&2
    exit 2
  fi
  set -- "$base"
fi

# Without a base, --cached compares against HEAD or an empty tree on the first commit.
diff=(git -c core.whitespace=cr-at-eol diff --cached --no-relative --no-ext-diff --no-textconv)
"${diff[@]}" --check "$@" --

# Read stage 0 directly so a partially staged file is checked as Git will commit it.
shopt -s nocasematch
"${diff[@]}" --name-only -z --diff-filter=ACMRT "$@" -- |
  while IFS= read -r -d '' path; do
    case "$path" in
      *.*proj|*.props|*.targets|*.slnx|*.resx|*.xml|*.xaml)
        if ! git cat-file blob ":0:$path" | xmllint --noout --nonet -; then
          printf 'Cannot validate staged XML in %s\n' "$path" >&2
          exit 1
        fi
        ;;
    esac
  done
