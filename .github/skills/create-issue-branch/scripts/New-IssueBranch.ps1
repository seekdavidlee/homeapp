#Requires -Version 7.4

[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Inspect', 'Resolve', 'Create')][string]$Action = 'Resolve',
    [string]$Issue,
    [string]$Type,
    [string]$Slug,
    [string]$Base,
    [string]$ExpectedBaseSha,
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
if ($Action -eq 'Inspect') {
    $issueDetails = Confirm-WorkflowIssue $issueNumber -PassThru
    return [pscustomobject]@{
        Status = 'Inspected'; Repository = $HomeAppRepository; IssueNumber = $issueNumber
        Title = $issueDetails.title; Body = $issueDetails.body
        Labels = @($issueDetails.labels | ForEach-Object { $_.name })
    }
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

Push-Location -LiteralPath $RepoRoot
try {
    $context = Get-WorkflowContext -AllowMain
    Confirm-WorkflowIssue $issueNumber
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
    if (Invoke-WorkflowGit @('status', '--porcelain', '--untracked-files=all', '--ignore-submodules=none')) {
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
    $result.Status = 'Created'
    return $result
}
finally {
    Pop-Location
}
