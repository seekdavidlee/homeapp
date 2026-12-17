---
name: commit-and-push
description: "Commit and push selected HomeApp changes after review and approval. Use when asked to commit and push or publish local commits. - Brought to you by seekdavidlee/homeapp"
argument-hint: "[task files] [commit message]"
user-invocable: true
---

# Commit and Push HomeApp Changes

Use [Invoke-CommitAndPush.ps1](scripts/Invoke-CommitAndPush.ps1) with PowerShell
7.4+, Git, and push access to HomeApp. A supplied issue number also requires
GitHub CLI access.

## Inputs

* `Action`: `Preview` (default) or `Publish`
* `TaskFiles`, `Subject`, `Body`: exact task paths, Conventional Commit
  subject, and optional body. Omit these for push-only work.
* `Base`: remote comparison branch for an unpublished source branch
* `IssueNumber`, `NoCoAuthor`: optional issue association and trailer opt-out
* `ApprovedFingerprint`, `CommitAuthorized`, `PushAuthorized`: pass only
  after approval; omit `CommitAuthorized` for push-only work

Confirm the intended files and outgoing commits, review the content for
secrets and unrelated work, and run relevant checks. Show the user the
previewed files, full message, check results, and destination. Obtain approval
for the commit (when applicable) and the push to that named branch.

## Outputs

`Preview` contains the exact message, changed files, approved-tree candidate,
outgoing commits, destination, and fingerprint. `NothingToPublish` means
there is no work to publish. `Published` returns the verified commit, branch,
and remaining local changes. If publication fails, report the error and any
local or remote state the script could verify.

## Example

From the HomeApp root:

```powershell
$script = '.\.github\skills\commit-and-push\scripts\Invoke-CommitAndPush.ps1'
$inputs = @{ TaskFiles = @('README.md'); Subject = 'docs: clarify setup'; Base = 'main' }
$preview = & $script @inputs

# After commit and named-branch push approval:
& $script @inputs -Action Publish -ApprovedFingerprint $preview.Fingerprint `
    -CommitAuthorized -PushAuthorized
```

> Brought to you by seekdavidlee/homeapp
