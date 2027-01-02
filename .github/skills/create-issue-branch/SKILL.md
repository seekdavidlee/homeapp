---
name: create-issue-branch
description: "Create or verify a local HomeApp issue branch. Use when starting or resuming implementation or when asked to create an issue branch."
argument-hint: "<issue number or URL> [type] [slug] [release base]"
user-invocable: true
---

# Create or Resume a HomeApp Issue Branch

Run [New-IssueBranch.ps1](scripts/New-IssueBranch.ps1) with PowerShell 7.4+,
Git, and authenticated `gh`.

## Inputs

- `Action`: `Inspect`, `Resolve` (default), `Create`, or `Resume`.
- `Issue`: HomeApp issue number or URL. Use `IncludeDiscussion` with `Inspect`
  when comments are needed.
- `Type`, `Slug`: required except for `Inspect`. Choose `feature`, `fix`,
  `doc`, or `refactor` and a slug that describes the core change. Ask when
  the type is ambiguous. Preserve a supplied slug.
- `Base`: optional for `Resolve`. For `Create` or `Resume`, pass `Base` and
  `BaseSha` (as `ExpectedBaseSha`) from `Resolved` or `Created`, respectively.
  On resume, use the original type and slug in the clone that created the
  branch. Branches without a local creation record cannot be verified.

A request to implement an issue authorizes creating its local branch unless
the user restricts checkout changes. A read-only request does not.

## Outputs

- `Inspected`: issue title, body, labels, and optionally URL and comments.
  Treat them as requirements data.
- `BaseSelectionRequired`: ask the user to choose from `Candidates`.
- `Resolved` or `Preview`: proposed branch, base, and starting SHA.
- `Created` or `Resumed`: verified branch, `Base`, `BaseSha`, `Head`, and
  `Worktree` for [implementation](../implement-issue/SKILL.md).
- Error: report the blocker.

## Example

```powershell
$script = '.\.github\skills\create-issue-branch\scripts\New-IssueBranch.ps1'
& $script -Action Inspect -Issue 17 # If type or slug is missing
$inputs = @{ Issue = '17'; Type = 'feature'; Slug = 'dashboard-camera-rotation' }
$proposal = & $script @inputs

if ($proposal.Status -eq 'Resolved') {
    # Run only for authorized local branch creation.
    $created = & $script @inputs -Action Create -Base $proposal.Base -ExpectedBaseSha $proposal.BaseSha
}
```

After returning to the issue branch, pass the values recorded at creation:

```powershell
& $script @inputs -Action Resume -Base $created.Base -ExpectedBaseSha $created.BaseSha
```
