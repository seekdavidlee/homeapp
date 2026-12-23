---
name: create-pull-request
description: "Create or reuse a release-aware HomeApp GitHub pull request. Use when opening a PR or choosing its base branch. - Brought to you by seekdavidlee/homeapp"
argument-hint: "[base branch] [title] [draft]"
user-invocable: true
---

# Create a HomeApp Pull Request

Use [Invoke-PullRequest.ps1](scripts/Invoke-PullRequest.ps1) with PowerShell
7.4+, Git, and authenticated GitHub CLI access to HomeApp.

## Inputs

* `Action`: `Resolve` (default), `Preview`, or `Create`
* `Base`: optional explicit remote base branch
* `Title`, `Body`, `Draft`, `IssueNumber`: proposed PR content; issue
  association and draft status are optional. Include actual validation results
  and limitations in `Body`, without secrets or machine-local details. For
  non-release PRs, use closing keywords only if requested; use a standalone
  `Refs #123` line to associate an issue without closing it.
* `ApprovedFingerprint`, `CreateAuthorized`: pass only after approval

## Outputs

* `Resolved`: repository, source and base, routing reason, and commit SHAs
* `BaseSelectionRequired`: ask the user to select a base; do not guess
* `Preview`: exact PR content, changed files, commits, and fingerprint. Show
  the full preview and obtain approval before creating the PR. If
  `PromotesRelease` is true, the body includes any generated `Closes #123`
  lines for open HomeApp issues from merged PRs. Explain that merging closes
  those issues and publishes a container image and GitHub Release.
* `Created` or `Reused`: verified PR URL; register the created PR as an
  artifact or the existing PR as a reference
* `PullRequestSelectionRequired`: ask the user which matching PR to use

Report script errors without retrying a write blindly. If the source is
unpublished, use [commit and push](../commit-and-push/SKILL.md) as a separate
operation. Do not edit an existing PR, merge, or publish a release as part of
PR creation.

## Example

From the HomeApp root:

```powershell
$script = '.\.github\skills\create-pull-request\scripts\Invoke-PullRequest.ps1'
& $script
$inputs = @{ Title = 'Clarify setup'; Body = "## Summary`nClarify setup steps." }
$preview = & $script @inputs -Action Preview

# If the result is Preview and the user approves creation:
& $script @inputs -Action Create -ApprovedFingerprint $preview.Fingerprint -CreateAuthorized
```

> Brought to you by seekdavidlee/homeapp
