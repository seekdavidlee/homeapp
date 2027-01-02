#!/usr/bin/env pwsh
# Copyright (c) 2026 ENG KEONG DAVID LEE
# SPDX-License-Identifier: MIT
#Requires -Version 7.4

[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Preview', 'Publish')][string]$Action = 'Preview',
    [Parameter(Mandatory)][string]$Version,
    [string]$ApprovedFingerprint,
    [switch]$PublishAuthorized,
    [switch]$NoCoAuthor,
    [string]$RepoRoot = (Join-Path $PSScriptRoot '..' '..' '..' '..')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..' '..' '_shared' 'GitWorkflow.ps1')

function Compare-ReleaseVersion {
    param([string]$Left, [string]$Right)

    $leftParts = $Left.Split('.')
    $rightParts = $Right.Split('.')
    for ($i = 0; $i -lt 3; $i++) {
        $comparison = ([bigint]$leftParts[$i]).CompareTo([bigint]$rightParts[$i])
        if ($comparison) { return $comparison }
    }
    0
}

$isBump = $Version -cin @('major', 'minor', 'patch')
if (-not $isBump -and "release/$Version" -cnotmatch $ReleasePattern) {
    throw 'Supply a bare MAJOR.MINOR.PATCH version or a major, minor, or patch bump.'
}

Push-Location -LiteralPath $RepoRoot
try {
    if (Test-Path Env:\GIT_INDEX_FILE) { throw 'Unset GIT_INDEX_FILE before running this workflow.' }
    Set-Location -LiteralPath (Invoke-WorkflowGit @('rev-parse', '--show-toplevel'))
    $context = Get-WorkflowContext -AllowMain -VerifyPush
    if (Get-WorkflowWorktreeStatus) { throw 'Release branch preparation requires a clean working tree.' }

    $refs = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $latest = $null
    foreach ($line in (Invoke-WorkflowGit @('ls-remote', '--refs', 'origin'))) {
        $sha, $name = $line -split "`t", 2
        $refs.Add($name, $sha)
        if ($name.StartsWith('refs/tags/', [StringComparison]::Ordinal)) {
            $tag = $name.Substring('refs/tags/'.Length)
            if ("release/$tag" -cmatch $ReleasePattern -and
                (-not $latest -or (Compare-ReleaseVersion $tag $latest) -gt 0)) { $latest = $tag }
        }
    }
    if (-not $refs.ContainsKey('refs/heads/main')) { throw 'Required origin/main branch was not found.' }
    if ($isBump) {
        if (-not $latest) { return [pscustomobject]@{ Status = 'FirstVersionRequired' } }
        $major, $minor, $patch = $latest.Split('.') | ForEach-Object { [bigint]$_ }
        $Version = switch -CaseSensitive ($Version) {
            'major' { "$($major + 1).0.0" }
            'minor' { "$major.$($minor + 1).0" }
            'patch' { "$major.$minor.$($patch + 1)" }
        }
    }
    if ($latest -and (Compare-ReleaseVersion $Version $latest) -le 0) {
        throw "Release $Version must be newer than the latest stable tag $latest."
    }

    $branch = "release/$Version"
    $branchRef = "refs/heads/$branch"
    $tagRef = "refs/tags/$Version"
    if ($refs.ContainsKey($branchRef) -or $refs.ContainsKey($tagRef) -or
        (Invoke-WorkflowGit @('for-each-ref', '--format=%(refname)', $branchRef, $tagRef))) {
        throw "Release $Version already has a local or remote branch or tag."
    }
    $baseSha = $refs['refs/heads/main']
    $null = Invoke-WorkflowGit @('fetch', '--no-tags', '--no-recurse-submodules', 'origin', 'refs/heads/main')
    if ((Invoke-WorkflowGit @('rev-parse', 'FETCH_HEAD^{commit}')) -cne $baseSha) {
        throw 'origin/main changed during preparation. Run Preview again.'
    }

    $entry = Invoke-WorkflowGit @('ls-tree', $baseSha, '--', 'VERSION.txt')
    if ($entry -and $entry -cnotmatch '^100(644|755) blob ') {
        throw 'VERSION.txt at origin/main must be a regular file if present.'
    }
    if ($entry -and (Test-WorkflowVersionFile "${baseSha}:VERSION.txt" $Version)) {
        throw "VERSION.txt at origin/main already contains $Version; no release commit is needed."
    }
    $fileChange = if ($entry) { 'Update' } else { 'Add' }
    $message = Add-WorkflowCommitTrailers "Release HomeApp $Version" -NoCoAuthor:$NoCoAuthor
    $preview = [pscustomobject]@{
        Status = 'Preview'; Repository = $context.Repository; Version = $Version; LatestStable = $latest
        Branch = $branch; BaseSha = $baseSha; PushUrl = $context.PushUrl
        OriginalBranch = $context.Branch; OriginalHead = $context.Head
        File = 'VERSION.txt'; FileChange = $fileChange; CommitMessage = $message
    }
    $preview | Add-Member -NotePropertyName Fingerprint -NotePropertyValue (Get-WorkflowFingerprint $preview)
    if ($Action -eq 'Preview') { return $preview }
    if (-not $PublishAuthorized -or $ApprovedFingerprint -cne $preview.Fingerprint) {
        throw 'Publishing a release branch requires its current preview fingerprint and explicit authorization.'
    }
    if (-not $PSCmdlet.ShouldProcess("$($context.PushUrl) $branch", 'Create, commit, and push the approved release branch')) {
        return $preview
    }
    if (Get-WorkflowWorktreeStatus) { throw 'The working tree changed after the preview. No branch was created.' }

    $progress = 'Local branch creation not verified.'
    try {
        $null = Invoke-WorkflowGit @('switch', '--no-track', '-c', $branch, $baseSha)
        $progress = 'Local branch created; commit not verified.'
        if (Get-WorkflowWorktreeStatus) { throw 'The working tree changed during checkout.' }
        $versionFile = Get-ChildItem -LiteralPath . -Filter 'VERSION.txt' -Force
        if ([bool]$versionFile -ne [bool]$entry -or
            ($versionFile -and ($versionFile.PSIsContainer -or ($versionFile.Attributes -band [IO.FileAttributes]::ReparsePoint)))) {
            throw 'VERSION.txt does not match the expected regular-file state after checkout.'
        }
        [IO.File]::WriteAllText((Join-Path (Get-Location).Path 'VERSION.txt'), "$Version`n")
        $null = Invoke-WorkflowGit @('add', '--', 'VERSION.txt')
        if ((@(Invoke-WorkflowGit @('diff', '--cached', '--name-only', '--no-renames', $baseSha, '--')) -join "`n") -cne 'VERSION.txt' -or
            -not (Test-WorkflowVersionFile ':VERSION.txt' $Version)) {
            throw 'The staged change does not match the preview.'
        }
        $tree = Invoke-WorkflowGit @('write-tree')
        $null = Invoke-WorkflowGit @('commit', '--cleanup=verbatim', '-m', $message)
        $commit = Invoke-WorkflowGit @('rev-parse', 'HEAD')
        $progress = "Local commit $commit exists; push not verified."
        $parent, $committedTree = Invoke-WorkflowGit @('show', '-s', '--format=%P%n%T', $commit)
        $committedMessage = ((Invoke-WorkflowGit @('show', '-s', '--format=%B', $commit)) -join "`n").TrimEnd("`n")
        $current = Get-WorkflowContext -VerifyPush
        if ($parent -cne $baseSha -or $committedTree -cne $tree -or $committedMessage -cne $message -or
            $current.Branch -cne $branch -or $current.Head -cne $commit -or
            $current.FetchUrl -cne $context.FetchUrl -or $current.PushUrl -cne $context.PushUrl) {
            throw 'The local commit or push destination differs from the preview.'
        }
        $remoteBeforePush = Invoke-WorkflowGit @('ls-remote', '--refs', 'origin', 'refs/heads/main', $tagRef)
        if (($remoteBeforePush -join "`n") -cne "$baseSha`trefs/heads/main") {
            throw 'origin/main moved or the release tag appeared after approval.'
        }
        # The empty lease permits creating the ref, never updating an existing one.
        $null = Invoke-WorkflowGit @('-c', 'remote.origin.mirror=false', 'push', '--porcelain', '--no-follow-tags',
            '--recurse-submodules=no', "--force-with-lease=${branchRef}:", 'origin', "${commit}:$branchRef")
        if ((Invoke-WorkflowGit @('ls-remote', '--refs', 'origin', $branchRef)) -cne "$commit`t$branchRef") {
            throw 'Remote branch verification failed.'
        }
        $upstreamConfigured = $true
        try {
            $null = Invoke-WorkflowGit @('branch', '--set-upstream-to', "origin/$branch", $branch)
        }
        catch {
            $upstreamConfigured = $false
            Write-Warning "Release branch was published, but local upstream setup failed. $($_.Exception.Message)"
        }
        [pscustomobject]@{
            Status = 'Published'; Repository = $context.Repository; Version = $Version
            Branch = $branch; BaseSha = $baseSha; Commit = $commit; UpstreamConfigured = $upstreamConfigured
        }
    }
    catch {
        throw "Release branch $branch. $progress Inspect state before retrying. $($_.Exception.Message)"
    }
}
finally { Pop-Location }
