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

* `Action`: `Resolve` (default), `Preview`, `Create`, or `SquashMerge`
* `Base`: optional explicit remote base branch
* `Title`, `Body`, `Draft`, `IssueNumber`: proposed PR content; issue
  association and draft status are optional. Include actual validation results
  and limitations in `Body`, without secrets or machine-local details. For
  non-release PRs, use closing keywords only if requested.
* `ApprovedFingerprint`, `CreateAuthorized`: pass only after approval
* `PullRequestNumber`, `ReviewId`, `CleanReviewFingerprint`: pass to
  `SquashMerge` only from this run's `Created` result after confirming the
  Copilot overview contains no findings and the preview authorized merging

## Outputs

* `Resolved`: report source, base, commit SHAs, and routing reason.
* `BaseSelectionRequired` or `PullRequestSelectionRequired`: ask the user to
  choose from the returned options.
* `Preview`: show the full preview, including `ApprovalSummary`, and obtain
  approval before calling `Create`.
* `Reused` or `Created`: register the PR as a reference or artifact,
  respectively. For a `Completed` review, assess the overview and comments as
  feedback against the diff. A routine overview is not a finding. Call
  `SquashMerge` only if there are no findings and a `CleanReviewFingerprint`
  was returned. Otherwise leave the PR and review threads unchanged, and
  report which findings are valid, invalid, or unverified and why. Report
  `NotVerified` as a blocker.
* `Merged`, `MergeNotVerified`, or `MergePreview`: report the result.
* Error: report the blocker without retrying a write. Use
  [commit-and-push](../commit-and-push/SKILL.md) for unpublished work.

## Example

From the HomeApp root:

```powershell
$script = '.\.github\skills\create-pull-request\scripts\Invoke-PullRequest.ps1'
& $script
$inputs = @{ Title = 'Clarify setup'; Body = "## Summary`nClarify setup steps." }
$preview = & $script @inputs -Action Preview

# If the result is Preview and the user approves creation:
$created = & $script @inputs -Action Create -ApprovedFingerprint $preview.Fingerprint -CreateAuthorized

# Only after assessing a Completed review with no findings:
& $script -Action SquashMerge -PullRequestNumber $created.Number -ReviewId $created.Review.Id `
    -CleanReviewFingerprint $created.Review.CleanReviewFingerprint
```

> Brought to you by seekdavidlee/homeapp
