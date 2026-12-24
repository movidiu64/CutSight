#!/usr/bin/env bash
# Gets the source of SolidCraft, with solidcore in it, at the commit below, into solidcraft/ (not in the repository).
# For a newer one: change the commit, run this, `cargo update --workspace`, and compare the parts again (README.md).
set -euo pipefail
commit=5e09a037e684ba0503a624de3187fb3f0c15f1f2 # 2026-12-24, 0.71.0
cd "$(dirname "$0")"
if [ "$(git -C solidcraft rev-parse HEAD 2>/dev/null)" = "$commit" ] && [ -e solidcraft/.git ]; then
  exit 0
fi
rm -rf solidcraft
git init -q solidcraft
cd solidcraft
git remote add origin https://github.com/tangency-labs/solidcraft
# tests and xtask: files that its build looks for
git sparse-checkout set crates solidcore tests xtask
GIT_LFS_SKIP_SMUDGE=1 git fetch -q --depth 1 --filter=blob:none origin "$commit"
GIT_LFS_SKIP_SMUDGE=1 git checkout -q FETCH_HEAD
