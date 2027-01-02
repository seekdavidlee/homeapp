#Requires -Version 7.4

[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Preview', 'Publish')][string]$Action = 'Preview',
    [string[]]$TaskFiles = @(),
    [string]$Subject,
    [string]$Body,
    [string]$Base,
    [ValidateRange(0, [int]::MaxValue)][int]$IssueNumber,
    [switch]$NoCoAuthor,
    [string]$ApprovedFingerprint,
    [switch]$CommitAuthorized,
    [switch]$PushAuthorized,
    [string]$RepoRoot = (Join-Path $PSScriptRoot '..' '..' '..' '..')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..' '..' '_shared' 'GitWorkflow.ps1')

function Get-SelectedTree {
    param([string[]]$Paths, [string]$Head)

    $scratch = [IO.Directory]::CreateTempSubdirectory('homeapp-index-')
    $env:GIT_INDEX_FILE = Join-Path $scratch.FullName 'index'
    try {
        $null = Invoke-WorkflowGit @('read-tree', $Head)
        if ($Paths.Count) {
            $null = Invoke-WorkflowGit (@('--literal-pathspecs', 'add', '--') + $Paths)
        }
        Invoke-WorkflowGit @('write-tree')
    }
    finally {
        Remove-Item Env:\GIT_INDEX_FILE
        foreach ($name in 'index', 'index.lock') {
            $path = Join-Path $scratch.FullName $name
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
        }
        Remove-Item -LiteralPath $scratch.FullName
    }
}

function Assert-CleanIndex {
    param([string]$Head)

    if (Invoke-WorkflowGit @('diff', '--cached', '--name-only', $Head, '--')) {
        throw 'The index already has staged changes. Resolve them before proceeding.'
    }
}

Push-Location -LiteralPath $RepoRoot
try {
    if (Test-Path Env:\GIT_INDEX_FILE) { throw 'Unset GIT_INDEX_FILE before running this workflow.' }
    $root = Invoke-WorkflowGit @('rev-parse', '--show-toplevel')
    Set-Location -LiteralPath $root
    $context = Get-WorkflowContext -VerifyPush
    Assert-CleanIndex $context.Head

    $paths = @($TaskFiles | ForEach-Object { $_.Replace('\', '/') } | Sort-Object -CaseSensitive -Unique)
    foreach ($path in $paths) {
        if ([string]::IsNullOrWhiteSpace($path) -or $path -match '[:\p{Cc}]|^/|/$|//|(^|/)\.\.?(/|$)' -or
            (Test-Path -LiteralPath $path -PathType Container)) {
            throw 'Select explicit repository-relative files, not directories or path patterns.'
        }
    }

    $tree = Get-SelectedTree -Paths $paths -Head $context.Head
    $changed = @(((Invoke-WorkflowGit @('-c', 'core.quotePath=false', 'diff', '--name-only', '-z', '--no-renames',
                $context.Head, $tree, '--')) -join "`n") -split "`0" | Where-Object { $_ })
    if (@($changed | Where-Object { $_ -cnotin $paths }).Count) {
        throw 'Selected paths staged additional files in the preview index.'
    }
    $remote = Get-WorkflowRemoteBranches
    $destination = $remote[$context.Branch]
    $comparison = $destination
    if (-not $destination) {
        if (-not $Base -or $Base -ceq $context.Branch -or -not $remote.ContainsKey($Base)) {
            throw 'For an unpublished branch, supply -Base with an existing origin branch to review outgoing commits.'
        }
        $comparison = $remote[$Base]
    }
    elseif ((Invoke-WorkflowGit @('merge-base', $destination, $context.Head)) -cne $destination) {
        throw 'The destination is not an ancestor of local HEAD. Resolve the divergence without force-pushing.'
    }
    $range = "$comparison..$($context.Head)"
    $outgoing = @(Invoke-WorkflowGit @('log', '--format=%h %s', $range, '--'))
    $outgoingPaths = @(Invoke-WorkflowGit @('-c', 'core.quotePath=false', 'log', '--format=', '--name-only',
            '--diff-merges=first-parent', $range, '--') | Where-Object { $_ })
    foreach ($path in ($changed + $outgoingPaths)) {
        if ($path -match '(^|/)(\.env($|\.)|\.copilot-tracking(/|$)|(bin|obj)(/|$))') {
            throw "Refusing to publish local configuration, tracking, or build output: $path"
        }
    }
    if (-not $changed.Count -and -not $outgoing.Count) {
        return [pscustomobject]@{ Status = 'NothingToPublish'; Branch = $context.Branch; Head = $context.Head }
    }

    $message = $null
    if ($changed.Count) {
        if ($Subject -cnotmatch '^(feat|fix|refactor|perf|style|test|docs|build|ops|chore)(\([^()\r\n]+\))?!?: \S[^\r\n]*\z' -or
            [Text.Encoding]::UTF8.GetByteCount($Subject) -ge 100) {
            throw 'Supply a Conventional Commit subject under 100 UTF-8 bytes.'
        }
        $message = $Subject
        if ($Body) { $message += "`n`n" + ($Body.Trim() -replace "`r`n", "`n") }
        if ($IssueNumber) {
            Confirm-WorkflowIssue $IssueNumber
            $message += "`n`nRefs #$IssueNumber"
        }
        $message = Add-WorkflowCommitTrailers $message -NoCoAuthor:$NoCoAuthor
    }

    $preview = [pscustomobject]@{
        Status = 'Preview'; Repository = $context.Repository; Branch = $context.Branch
        Head = $context.Head; PushUrl = $context.PushUrl; DestinationHead = $destination
        ComparisonHead = $comparison; OutgoingCommits = $outgoing
        Files = $changed; Tree = $tree; Message = $message
    }
    $preview | Add-Member -NotePropertyName Fingerprint -NotePropertyValue (Get-WorkflowFingerprint $preview)
    if ($Action -eq 'Preview') { return $preview }
    if (-not $PushAuthorized -or ($changed.Count -and -not $CommitAuthorized) -or
        $ApprovedFingerprint -cne $preview.Fingerprint) {
        throw 'Publishing requires the current preview fingerprint and explicit authorization for the push and any commit.'
    }
    if (-not $PSCmdlet.ShouldProcess("$HomeAppRepository/$($context.Branch)", 'Publish approved changes')) {
        return $preview
    }

    $commit = $context.Head
    if ($changed.Count) {
        Assert-CleanIndex $context.Head
        $null = Invoke-WorkflowGit (@('--literal-pathspecs', 'add', '--') + $paths)
        if ((Invoke-WorkflowGit @('write-tree')) -cne $tree) {
            throw 'Staged content differs from the preview. No commit was made; inspect the index.'
        }
        $null = Invoke-WorkflowGit @('commit', '--cleanup=verbatim', '-m', $message)
        $commit = Invoke-WorkflowGit @('rev-parse', 'HEAD')
        $parent, $committedTree = Invoke-WorkflowGit @('show', '-s', '--format=%P%n%T', $commit)
        $committedMessage = ((Invoke-WorkflowGit @('show', '-s', '--format=%B', $commit)) -join "`n").TrimEnd("`n")
        if ($parent -cne $context.Head -or $committedTree -cne $tree -or $committedMessage -cne $message) {
            throw "Commit $commit differs from the preview and remains local."
        }
    }

    $ref = "refs/heads/$($context.Branch)"
    try {
        $current = Get-WorkflowContext -VerifyPush
        $remoteBeforePush = Invoke-WorkflowGit @('ls-remote', '--heads', 'origin', $ref)
        $remoteHead = if ($remoteBeforePush) { ($remoteBeforePush -split "`t")[0] } else { $null }
        if ($current.Branch -cne $context.Branch -or $current.Head -cne $commit -or
            $current.PushUrl -cne $context.PushUrl -or $current.FetchUrl -cne $context.FetchUrl -or
            $remoteHead -cne $destination) {
            throw 'Branch, HEAD, or destination changed after approval. No push was attempted.'
        }
        $null = Invoke-WorkflowGit @('-c', 'remote.origin.mirror=false', 'push', '--porcelain', '--no-follow-tags',
            '--recurse-submodules=no', 'origin', "${commit}:$ref")
        $published = Invoke-WorkflowGit @('ls-remote', '--heads', 'origin', $ref)
        if ($published -cne "$commit`t$ref") { throw 'Remote branch verification failed.' }
    }
    catch {
        throw "Local commit: $commit. Push not verified; inspect remote state before retrying. $($_.Exception.Message)"
    }
    try {
        $null = Invoke-WorkflowGit @('branch', '--set-upstream-to', "origin/$($context.Branch)", $context.Branch)
    }
    catch {
        throw "Push of $commit was verified, but upstream tracking could not be set. $($_.Exception.Message)"
    }
    [pscustomobject]@{
        Status = 'Published'; Repository = $context.Repository; Branch = $context.Branch; Commit = $commit
        RemainingChanges = @(Invoke-WorkflowGit @('status', '--short'))
    }
}
finally { Pop-Location }
