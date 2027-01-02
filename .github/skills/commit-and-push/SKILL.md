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

## Outputs

* `Preview`: review the selected files and outgoing commits for secrets and
  unrelated work, and run relevant checks. Show the files, full message, check
  results, and named destination; obtain approval for the commit, if any,
  and the push.
* `NothingToPublish` or `Published`: report the result, including any returned
  remaining local changes.
* Error: report the blocker and any verified partial state.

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
