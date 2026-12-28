---
name: ship-cutsight
description: Take a CutSight change from branch to test build, main and release. Use when starting a branch, before any push, when the maintainer says a branch is good or asks for a merge, and when they ask for a new version.
---

# From branch to release

## Branch

Start from a fresh `origin/main`: `feature/…`, `fix/…`, `docs/…`, `perf/…`, `chore/…`. In a new clone:

```bash
git config user.name movidiu64
git config user.email movidiu64@users.noreply.github.com
```

Commit messages: one line on what changes for the user or the code, then a short why. No Claude lines.

## Push = test build

Run `tools/check.sh` first. **Every push of a branch replaces the one prerelease "Test build"**, which the maintainer
gets to try things, from its page or with Settings → Updates → Test builds in the viewer (which knows it by that name). Before pushing, see whose it is:

```bash
gh api 'repos/movidiu64/CutSight/releases?per_page=5' --jq '.[] | select(.name == "Test build") | .body'
gh api 'repos/movidiu64/CutSight/actions/runs?per_page=5' --jq '.workflow_runs[] | [.head_branch, .status, .conclusion] | @tsv'
```

- If another branch is waiting there to be tried, leave it: ask first, or push with `[skip ci]` in the last commit message. That push
  is not built, so never use it for a branch that changes `src`, and leave it out of the merge commit.
- The branch needs the signing of updates from `main` (`docs/signed-updates.md` is there): merge `main` first, or the viewer of the maintainer refuses the
  test build as not signed ([signed updates](../../../docs/signed-updates.md)).
- When the run is green, tell the maintainer that the test build is ready, with a short list of what to click and what should
  happen, and a sample program if one helps. No pull request unless they ask.

A small fix found while they try a branch goes on top of that branch.

## Merge, only after their yes

```bash
git fetch origin
git switch main && git merge --ff-only origin/main
git merge --no-ff feature/x -m "Merge branch 'feature/x': what it brings"
tools/check.sh && git push origin main
```

If `main` moved meanwhile, look at `CHANGELOG.md`, `README.md` and `docs/roadmap.md` in particular: both sides usually added to them. Then
watch the run on `main` until it is green.

## Release, only when they ask

On `main`, in one commit named `Release x.y.z`:

1. `<Version>` in `Directory.Build.props`. New features raise the middle number, fixes alone the last one.
2. In `CHANGELOG.md`, a new `## [x.y.z] - yyyy-mm-dd` under `## [Unreleased]`, so that the unreleased entries fall under it and
   `[Unreleased]` stays empty above.

Push. The run on `main` finds a version with a changelog section and no release, tags it `vx.y.z` and publishes the installer and the three ZIPs with
that section as notes. Without the section nothing is released, and without the secret `CUTSIGHT_UPDATE_KEY` the run fails instead ([signed updates](../../../docs/signed-updates.md)). Check the release page afterwards; a published version is never replaced, the next one fixes it.
