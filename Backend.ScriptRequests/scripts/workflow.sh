#!/usr/bin/env bash
set -euo pipefail

die() { echo "ERROR: $*" >&2; exit 1; }

origin=refs/remotes/origin
target=$2

git rev-parse --git-dir >/dev/null 2>&1 || die "not a git repository: $PWD"
git fetch --quiet --prune origin

has() { git show-ref --verify --quiet "$origin/$1"; }

case $target in
  dev)
    has dev || die "origin has no branch dev"
    start=dev
    ;;
  workflow/*)
    if has "$target"; then
      start=$target
    elif has dev; then
      start=dev
    else
      start=$(git ls-remote --symref origin HEAD | awk '$1 == "ref:" { sub("refs/heads/", "", $2); print $2 }')
      has "$start" || die "origin has no default branch"
    fi
    ;;
  *) die "$target is no target for workflow files" ;;
esac
base=$(git rev-parse "$origin/$start^{commit}")

read_tree() {
  : >"$2"
  [ -z "$1" ] || git ls-tree -z "$1" >"$2"
}

find_entry() {
  found=
  while IFS= read -r -d '' line; do
    [ "${line#*$'\t'}" != "$2" ] || found=${line%%$'\t'*}
  done <"$1"
}

find_folder() {
  find_entry "$1" "$2"
  case $found in
    '') tree= ;;
    '040000 tree '*) tree=${found##* } ;;
    *) die "$2 is not a folder on $start, nothing was written" ;;
  esac
}

put_entry() {
  {
    while IFS= read -r -d '' line; do
      [ "${line#*$'\t'}" = "$2" ] || printf '%s\0' "$line"
    done <"$1"
    [ -z "$3" ] || printf '%s\t%s\0' "$3" "$2"
  } >"$1.next"
  mv "$1.next" "$1"
}

write_tree() {
  tree=
  [ ! -s "$1" ] || tree=$(git mktree -z --missing <"$1")
}

read_tree "$base^{tree}" .git/tree-root
find_folder .git/tree-root .github
read_tree "$tree" .git/tree-github
find_folder .git/tree-github workflows
read_tree "$tree" .git/tree-workflows

for file in "$DIVOID_FILES"/*/; do
  path=$(<"${file}path")
  find_entry .git/tree-workflows "${path##*/}"
  if [ -s "${file}old" ]; then
    case $found in
      '100644 blob '* | '100755 blob '*) ;;
      *) die "$path is not a file on $start, nothing was written" ;;
    esac
    git cat-file blob "${found##* }" >.git/current-text
    cmp -s .git/current-text "${file}old" || die "$path on $start is not the old text of the request, nothing was written"
  else
    [ -z "$found" ] || die "$path already exists on $start, nothing was written"
  fi
done

printf 'Change workflow files\n\n' >.git/commit-message
changes=()
for file in "$DIVOID_FILES"/*/; do
  path=$(<"${file}path")
  entry=
  change=Deleted
  if [ -s "${file}new" ]; then
    blob=$(git hash-object -w --no-filters "${file}new")
    entry="100644 blob $blob"
    change=Added
    [ ! -s "${file}old" ] || change=Changed
  fi
  put_entry .git/tree-workflows "${path##*/}" "$entry"
  printf -- '- %s\n' "$path" >>.git/commit-message
  changes+=("$change $path")
done

write_tree .git/tree-workflows
put_entry .git/tree-github workflows "${tree:+040000 tree $tree}"
write_tree .git/tree-github
put_entry .git/tree-root .github "${tree:+040000 tree $tree}"
tree=$(git mktree -z --missing <.git/tree-root)
new=$(GIT_AUTHOR_NAME=DiVoid GIT_AUTHOR_EMAIL=divoid@invalid GIT_COMMITTER_NAME=DiVoid GIT_COMMITTER_EMAIL=divoid@invalid \
  git commit-tree "$tree" -p "$base" -F .git/commit-message)

echo "Repository: $(git remote get-url origin | sed 's#//[^/@]*@#//#')"
echo "Target:     $target, on top of $start at ${base:0:8}"
echo
printf '  %s\n' "${changes[@]}"
echo

: > "$DIVOID_UNCONFIRMED"
if ! report=$(git push --porcelain origin "$new:refs/heads/$target"); then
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
echo "Done: $target is at $new."
