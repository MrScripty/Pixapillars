#!/usr/bin/env bash
# The checks that the Git hooks and the pull request workflow share.
set -euo pipefail

ROOT="$(cd "$(dirname "$(readlink -f "${BASH_SOURCE[0]}")")/.." && pwd)"
LARGEST_FILE=$((2 * 1024 * 1024))
SUBJECT='^(build|chore|ci|docs|feat|fix|perf|refactor|revert|style|test)(\([a-z0-9-]+\))?!?: .+'
SECRETS='-----BEGIN [A-Z ]*PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{60}|sk-ant-[A-Za-z0-9_-]{20}|AKIA[0-9A-Z]{16}'

usage() {
    cat <<'EOF'
Usage:
  tools/check.sh staged             Check the staged files (commit hook)
  tools/check.sh message FILE       Check a commit message (commit message hook)
  tools/check.sh commits BASE TIP   Check every commit that TIP adds to BASE
  tools/check.sh format             Check the layout of the C# code
  tools/check.sh push               Check the layout, build and run the tests (push hook)

Exit codes: 0 fine, 1 a check failed, 2 wrong usage
EOF
}

fail() {
    printf '[error] %s\n' "$*" >&2
    exit 1
}

# Checks the files a change adds or edits. The arguments say which change, as for git diff.
files() {
    local meta mode blob path size
    git diff --check "$@" || fail "Fix the spaces and conflict marks named above."
    while IFS= read -r -d '' meta && IFS= read -r -d '' path; do
        read -r _ mode _ blob _ <<<"${meta}"
        [[ "${mode}" == 100* ]] || continue
        size="$(git cat-file -s "${blob}")"
        ((size <= LARGEST_FILE)) || fail "${path} has $((size / 1024)) KB. Files over $((LARGEST_FILE / 1024)) KB don't belong in the repository."
        if git cat-file blob "${blob}" | LC_ALL=C grep -aqE -e "${SECRETS}"; then
            fail "${path} seems to hold a key or a password."
        fi
    done < <(git diff --raw --no-abbrev --no-renames --diff-filter=AM -z "$@")
}

subject() {
    case "$1" in
        "Merge "* | "Revert "*) return ;;
    esac
    [[ "$1" =~ ${SUBJECT} ]] || fail "\"$1\" should look like \"feat(scenes): add a light mixer\"."
}

format() {
    local project
    for project in godot/Pixapillars.csproj godot/tests/Pixapillars.Tests.csproj godot/mcp/Pixapillars.Mcp.csproj; do
        dotnet format whitespace "${project}" --verify-no-changes || fail "Run: dotnet format whitespace ${project}"
    done
}

cd "${ROOT}"
case "${1:-}:$#" in
    staged:1) files --cached ;;
    message:2) subject "$(grep -v '^#' "$2" | head -n 1)" ;;
    commits:3)
        base="$(git merge-base "$2" "$3")"
        while read -r commit; do
            subject "$(git log -1 --format=%s "${commit}")"
            files "${commit}^" "${commit}"
        done < <(git rev-list --no-merges --reverse "${base}..$3")
        ;;
    format:1) format ;;
    push:1)
        format
        ./launcher.sh --build
        ./launcher.sh --test
        ;;
    --help:1) usage ;;
    *) usage >&2; exit 2 ;;
esac
