---
name: create-release
description: "Prepare and push a HomeApp release branch from origin/main. Use when asked to prepare a release using a version or a major, minor, or patch bump."
argument-hint: "<version|major|minor|patch>"
user-invocable: true
---

# Create a HomeApp Release Branch

Use [New-ReleaseBranch.ps1](scripts/New-ReleaseBranch.ps1) with PowerShell
7.4+, Git, and push access to HomeApp. Opening the release PR is separate.

## Inputs

* `Version`: explicit `MAJOR.MINOR.PATCH`, `major`, `minor`, or `patch`.
* `Action`: `Preview` (default) or `Publish`.
* `ApprovedFingerprint`, `PublishAuthorized`: use only after approval for
  the previewed commit and push. Pass `NoCoAuthor` if the user opts out.

## Outputs

* `Preview`: show the version, base SHA, branch, destination, file change,
  and commit message. Obtain approval before publishing.
* `FirstVersionRequired`: ask for an explicit version.
* `Published`: report the verified branch and commit. If `UpstreamConfigured`
  is false, report the local tracking warning separately; do not retry the push. Use
  [create-pull-request](../create-pull-request/SKILL.md) if separately requested.
* Error: report the blocker and any verified partial state. Preview again if
  stale; do not automatically retry a write.

## Example

```powershell
$script = '.\.github\skills\create-release\scripts\New-ReleaseBranch.ps1'
$preview = & $script -Version patch

# After approval of this Preview:
& $script -Action Publish -Version patch -ApprovedFingerprint $preview.Fingerprint -PublishAuthorized
```
