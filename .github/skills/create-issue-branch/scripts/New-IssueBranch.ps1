#Requires -Version 7.4

[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Inspect', 'Resolve', 'Create', 'Resume')][string]$Action = 'Resolve',
    [string]$Issue,
    [string]$Type,
    [string]$Slug,
    [string]$Base,
    [string]$ExpectedBaseSha,
    [switch]$IncludeDiscussion,
    [string]$RepoRoot = (Join-Path $PSScriptRoot '..' '..' '..' '..')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..' '..' '_shared' 'GitWorkflow.ps1')

$issuePrefix = [regex]::Escape("https://github.com/$HomeAppRepository/issues/")
$issueNumber = 0
if ($Issue -cnotmatch "^(?:$issuePrefix|#)?(?<number>[1-9][0-9]*)\z" -or
    -not [int]::TryParse($Matches.number, [ref]$issueNumber)) {
    throw "Supply a positive issue number or an issue URL for $HomeAppRepository."
}
if ($IncludeDiscussion -and $Action -ne 'Inspect') {
    throw 'IncludeDiscussion is only supported for Inspect.'
}
if ($Action -eq 'Inspect') {
    $issueDetails = Confirm-WorkflowIssue $issueNumber -PassThru
    $result = [pscustomobject]@{
        Status = 'Inspected'; Repository = $HomeAppRepository; IssueNumber = $issueNumber
        Title = $issueDetails.title; Body = $issueDetails.body
        Labels = @($issueDetails.labels | ForEach-Object { $_.name })
    }
    if ($IncludeDiscussion) {
        $issueUrl = "https://github.com/$HomeAppRepository/issues/$issueNumber"
        if ($issueDetails.html_url -ine $issueUrl) { throw "Cannot verify issue URL: $issueUrl." }
        $pages = Invoke-WorkflowGitHub @('--paginate', '--slurp',
            "repos/$HomeAppRepository/issues/$issueNumber/comments?per_page=100")
        $result | Add-Member -NotePropertyMembers @{
            Url = $issueUrl
            Comments = @(foreach ($page in $pages) { foreach ($comment in $page) { $comment } })
        }
    }
    return $result
}
if ($Type -cnotin @('feature', 'fix', 'doc', 'refactor')) {
    throw 'Supply a lowercase type: feature, fix, doc, or refactor.'
}
if ($Slug -cnotmatch '^[a-z0-9]+(?:-[a-z0-9]+)*\z') {
    throw 'Supply a lowercase slug with words separated by single hyphens.'
}
$branch = "$Type/$issueNumber-$Slug"
if ($branch.Length -gt 49) {
    throw "Branch name is $($branch.Length) characters; shorten the slug so the full name is at most 49."
}
if ($Base -and $Base -cnotmatch $ReleasePattern) {
    throw 'Supply a base in release/MAJOR.MINOR.PATCH format, without the origin/ prefix.'
}
if ($Action -eq 'Create' -and (-not $Base -or -not $ExpectedBaseSha)) {
    throw 'Creation requires the Base and BaseSha from a resolved proposal.'
}
if ($Action -eq 'Resume' -and (-not $Base -or $ExpectedBaseSha -cnotmatch '^(?:[0-9a-f]{40}|[0-9a-f]{64})\z')) {
    throw 'Resuming requires the release Base and full starting BaseSha recorded at branch creation.'
}

Push-Location -LiteralPath $RepoRoot
try {
    $context = Get-WorkflowContext -AllowMain
    Confirm-WorkflowIssue $issueNumber
    if ($Action -eq 'Resume') {
        if ($context.Branch -cne $branch) {
            throw "Expected issue branch $branch, but the current branch is $($context.Branch)."
        }
        $record = Invoke-WorkflowGit @('config', '--local', '--default', '', '--get', "branch.$branch.homeapp-base")
        if ($record -cne "$Base $ExpectedBaseSha") {
            throw "The supplied base and starting SHA do not match this clone's creation record for $branch."
        }
        $ancestor = Invoke-WorkflowGit @('merge-base', $ExpectedBaseSha, $context.Head)
        if ($ancestor -cne $ExpectedBaseSha) {
            throw "Recorded starting commit $ExpectedBaseSha is not an ancestor of $branch."
        }
        return [pscustomobject]@{
            Status = 'Resumed'; Repository = $context.Repository; IssueNumber = $issueNumber
            Branch = $branch; Base = $Base; BaseSha = $ExpectedBaseSha
            Head = $context.Head; Worktree = @(Get-WorkflowWorktreeStatus)
        }
    }
    $remote = Get-WorkflowRemoteBranches
    if (-not $Base) {
        $candidates = @(Get-WorkflowActiveReleases $remote)
        if ($candidates.Count -ne 1) {
            if ($candidates.Count -eq 0) {
                $candidates = @($remote.Keys | Where-Object { $_ -cmatch $ReleasePattern } | Sort-Object)
                if ($candidates.Count -eq 0) { throw 'No release/MAJOR.MINOR.PATCH branch exists on origin.' }
            }
            return [pscustomobject]@{
                Status = 'BaseSelectionRequired'; Repository = $context.Repository; IssueNumber = $issueNumber
                Branch = $branch; Candidates = $candidates
            }
        }
        $Base = $candidates[0]
    }
    if (-not $remote.ContainsKey($Base)) { throw "Required origin/$Base branch was not found." }
    $baseSha = $remote[$Base]
    if ($remote.ContainsKey($branch) -or
        (Invoke-WorkflowGit @('for-each-ref', '--format=%(refname)', "refs/heads/$branch"))) {
        throw "Branch $branch already exists locally or on origin. Inspect it before proceeding."
    }

    $result = [pscustomobject]@{
        Status = 'Resolved'; Repository = $context.Repository; IssueNumber = $issueNumber
        Branch = $branch; Base = $Base; BaseSha = $baseSha
    }
    if ($Action -eq 'Resolve') { return $result }
    if ($baseSha -cne $ExpectedBaseSha) {
        throw "origin/$Base moved since resolution. Resolve again before creating a branch."
    }
    if (Get-WorkflowWorktreeStatus) {
        throw 'Creating an issue branch requires a clean working tree.'
    }
    if (-not $PSCmdlet.ShouldProcess($branch, "Create and switch to branch at origin/$Base ($baseSha)")) {
        $result.Status = 'Preview'
        return $result
    }

    $null = Invoke-WorkflowGit @('switch', '--no-track', '-c', $branch, $baseSha)
    $current = Get-WorkflowContext
    if ($current.Branch -cne $branch -or $current.Head -cne $baseSha) {
        throw 'Branch creation could not be verified. Inspect the checkout before retrying.'
    }
    $null = Invoke-WorkflowGit @('config', '--local', "branch.$branch.homeapp-base", "$Base $baseSha")
    $result.Status = 'Created'
    $result | Add-Member -NotePropertyMembers @{ Head = $current.Head; Worktree = @(Get-WorkflowWorktreeStatus) }
    return $result
}
finally {
    Pop-Location
}
