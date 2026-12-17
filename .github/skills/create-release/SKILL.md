---
name: create-release
description: "Prepare and push a HomeApp release branch from origin/main. Use when asked to prepare a release using a version or a major, minor, or patch bump."
argument-hint: "<version|major|minor|patch>"
user-invocable: true
---

# Create a HomeApp Release Branch

Prepare `release/MAJOR.MINOR.PATCH` for review. This skill pushes the release
branch only. The [Release Promotion workflow](../../workflows/release-promotion.yml)
publishes the GHCR image and GitHub Release after a separate pull request
from that branch merges into `main`.

## Prerequisites

Use the HomeApp Git checkout with Git installed, a clean working tree, and
push access to the HomeApp GitHub repository through `origin`. Verify the
remote points to the intended repository. Do not initialize a repository or
change its remote to work around a missing prerequisite.

## Quick Start

Invoke `/create-release 1.2.3` for an explicit version or
`/create-release patch` to increment the latest stable release tag. If the
request omits the version or bump, ask for one before proceeding.

## Prepare the Branch

1. Check for local changes with `git status --porcelain`. Stop if it reports
   any changes. Fetch `main` from `origin` and resolve `origin/main` to its
   exact commit. Use that commit, not local `main` or the current branch.
2. Read remote tags and branches with `git ls-remote --refs origin`. Accept
   only bare `MAJOR.MINOR.PATCH` versions with nonnegative integers and no
   leading zeroes, except for zero itself. For a bump, find the highest
   matching tag by numeric version order, not creation date or text order.
   Reset lower components to zero for a `major` or `minor` bump. If no stable
   tag exists, ask for an explicit first version. Reject a version that is
   not greater than the highest stable tag or that already has a local or
   remote tag or a `release/<version>` branch.
3. Check `VERSION.txt` at the chosen base commit. The release commit must add or
   update this root file so it contains only the resolved version followed by
   a newline. If the file already has that exact content, stop instead of
   creating an empty commit.
4. Preview the version, base commit, branch, planned `VERSION.txt` change, and
   push destination. For a preview request, stop here. Otherwise, obtain
   confirmation before committing or pushing, then recheck the working tree,
   remote base commit, and version collisions. If the preview is stale,
   stop and present a new preview before making changes.
5. Create and switch to the new branch at the previewed commit. Write
   `VERSION.txt`, stage only that file, and confirm the staged diff contains
   only the intended change. Commit it using the repository's commit
   conventions, then push the new branch to `origin` with upstream tracking.
   Do not force-push or push `main`, and do not open a PR, create a milestone
   or tag, or publish a release or container.
6. Verify that `refs/heads/release/<version>` on `origin` points to the local
   release commit. Report the version, branch, and commit SHA. Leave the
   checkout on the release branch. Tell the user to open a PR into `main`
   when ready to start the publication process.

## Troubleshooting

If Git or the remote returns an error, report the error and whether the
branch, commit, or remote branch was created. Do not automatically retry,
delete a branch, or overwrite existing release state.
