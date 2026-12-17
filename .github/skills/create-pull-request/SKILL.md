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
  association and draft status are optional
* `ApprovedFingerprint`, `CreateAuthorized`: pass only after approval

Review the resolved branch comparison and report actual validation results
and limitations in the PR body. Exclude secrets and machine-local details.
Show the full preview to the user and obtain separate approval for PR creation.
If `PromotesRelease` is true, explain that merging publishes a container
image and GitHub Release. Use issue-closing keywords only if requested.
If the source is unpublished, use [commit and push](../commit-and-push/SKILL.md)
as a separate operation.

## Outputs

* `Resolved`: repository, source and base, routing reason, and commit SHAs
* `BaseSelectionRequired`: ask the user to select a base; do not guess
* `Preview`: exact PR content, changed files, commits, and fingerprint
* `Created` or `Reused`: verified PR URL; register the created PR as an
  artifact or the existing PR as a reference
* `PullRequestSelectionRequired`: ask the user which matching PR to use

Report script errors without retrying a write blindly. Creation does not
authorize editing an existing PR, merging, or publishing a release.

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
