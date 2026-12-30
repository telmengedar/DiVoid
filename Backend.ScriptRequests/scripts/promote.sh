#!/usr/bin/env bash
set -euo pipefail

die() { echo "ERROR: $*" >&2; exit 1; }

source_branch=dev
origin=refs/remotes/origin
commit=$2
target=$3

git rev-parse --git-dir >/dev/null 2>&1 || die "not a git repository: $PWD"
git fetch --quiet --prune origin

has() { git show-ref --verify --quiet "$origin/$1"; }

list() {
  git --no-pager log --first-parent --format='%x01%h %s%n%b' "$1" | awk '
    /^\001/ { print "  " substr($0, 2); body = 0; next }
    NF && !body { print "           " $0; body = 1 }'
}

has "$source_branch" || die "origin has no branch $source_branch"
has "$target" || die "origin has no branch $target"
[ "$target" != "$source_branch" ] || die "target and source are both $target"

new=$(git rev-parse --verify --quiet "$commit^{commit}") || die "commit $commit not found"
[ "$new" = "$commit" ] || die "$commit is not a commit"
old=$(git rev-parse "$origin/$target")

git merge-base --is-ancestor "$new" "$origin/$source_branch" || die "$commit is not on $source_branch"
if git merge-base --is-ancestor "$new" "$old"; then
  echo "Nothing to do: $target already contains ${new:0:8}."
  exit 0
fi
git merge-base --is-ancestor "$old" "$new" || die "$target has commits that ${new:0:8} does not have, so a fast-forward is not possible"

echo "Repository: $(git remote get-url origin | sed 's#//[^/@]*@#//#')"
echo "Promote:    $source_branch -> $target, ${old:0:8} -> ${new:0:8}"
echo
echo "Goes live:"
list "$old..$new"
left=$(git rev-list --first-parent --count "$new..$origin/$source_branch")
if [ "$left" -gt 0 ]; then
  echo
  echo "Stays on $source_branch ($left):"
  list "$new..$origin/$source_branch"
fi
echo

: > "$DIVOID_UNCONFIRMED"
if ! report=$(git push --porcelain origin "$new^{commit}:refs/heads/$target"); then
  printf '%s' "${report%Done}"
  case $report in
    *$'\t[rejected] '*)
      rm "$DIVOID_UNCONFIRMED"
      echo "ERROR: the push was refused before it was sent, $target was not moved"
      ;;
    *) echo "ERROR: the push to $target was not confirmed" ;;
  esac
  exit 1
fi
printf '%s' "${report%Done}"
now=$(git ls-remote origin "refs/heads/$target" | awk -v ref="refs/heads/$target" '$2 == ref { print $1 }')
[ "$now" = "$new" ] || die "after the push $target is at ${now:0:8}, not at ${new:0:8}"
echo "Done: $target is at ${new:0:8}."
