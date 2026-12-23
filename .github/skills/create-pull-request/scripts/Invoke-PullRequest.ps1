#Requires -Version 7.4

[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Resolve', 'Preview', 'Create')][string]$Action = 'Resolve',
    [string]$Base,
    [string]$Title,
    [string]$Body,
    [switch]$Draft,
    [ValidateRange(0, [int]::MaxValue)][int]$IssueNumber,
    [string]$ApprovedFingerprint,
    [switch]$CreateAuthorized,
    [string]$RepoRoot = (Join-Path $PSScriptRoot '..' '..' '..' '..')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..' '..' '_shared' 'GitWorkflow.ps1')

function Get-MatchingPullRequests {
    param([string]$Source, [string]$Target)

    $owner = ($HomeAppRepository -split '/')[0]
    $pages = Invoke-WorkflowGitHub @('--method', 'GET', '--paginate', '--slurp', "repos/$HomeAppRepository/pulls",
        '-f', 'state=open', '-f', "head=${owner}:$Source", '-f', "base=$Target", '-f', 'per_page=100')
    foreach ($page in $pages) {
        foreach ($pr in $page) {
            if ($pr.head.repo.full_name -ieq $HomeAppRepository -and $pr.base.repo.full_name -ieq $HomeAppRepository -and
                $pr.head.ref -ceq $Source -and $pr.base.ref -ceq $Target) { $pr }
        }
    }
}

function Get-BodyIssueReferences {
    param([string]$Text, [switch]$ClosingOnly)

    $verbs = 'close[sd]?|fix(?:e[sd])?|resolve[sd]?'
    if (-not $ClosingOnly) { $verbs += '|refs' }
    $repository = [regex]::Escape($HomeAppRepository)
    $textWithoutCode = $Text -replace '(?ms)<!--.*?(?:-->|\z)|^ {0,3}(?<fence>`{3,}|~{3,})[^\r\n]*\r?\n.*?(?:^ {0,3}\k<fence>[`~]*[ \t]*\r?$|\z)', ''
    foreach ($match in [regex]::Matches($textWithoutCode, "(?im)^ {0,3}(?:$verbs)[ \t]+(?:$repository)?#([1-9][0-9]*)[ \t]*\r?$")) {
        [int]$match.Groups[1].Value
    }
}

function Get-ReleaseClosingIssues {
    param($Snapshot, [string]$CommitRange)

    $commits = [Collections.Generic.HashSet[string]]::new(
        [string[]]@(Invoke-WorkflowGit @('rev-list', $CommitRange)))
    $bodyIssues = [Collections.Generic.HashSet[int]]::new()
    $openIssues = [Collections.Generic.SortedSet[int]]::new()
    $owner, $repo = $HomeAppRepository -split '/', 2
    $query = @'
query($owner: String!, $repo: String!, $number: Int!, $endCursor: String) {
    repository(owner: $owner, name: $repo) {
        pullRequest(number: $number) {
            closingIssuesReferences(first: 100, after: $endCursor) {
                nodes { number state repository { nameWithOwner } }
                pageInfo { hasNextPage endCursor }
            }
        }
    }
}
'@
    $pages = Invoke-WorkflowGitHub @('--method', 'GET', '--paginate', '--slurp', "repos/$HomeAppRepository/pulls",
        '-f', 'state=closed', '-f', "base=$($Snapshot.Source)", '-f', 'per_page=100')
    foreach ($page in $pages) {
        foreach ($pr in $page) {
            if ($pr.base.repo.full_name -ine $HomeAppRepository -or $pr.base.ref -cne $Snapshot.Source -or
                -not $pr.merged_at -or -not $commits.Contains($pr.merge_commit_sha)) { continue }
            $bodyIssues.UnionWith([int[]]@(Get-BodyIssueReferences $pr.body))
            $linkedPages = Invoke-WorkflowGitHub @('graphql', '--paginate', '--slurp', '-f', "query=$query",
                '-f', "owner=$owner", '-f', "repo=$repo", '-F', "number=$($pr.number)")
            foreach ($linkedPage in $linkedPages) {
                $linked = $linkedPage.data.repository.pullRequest.closingIssuesReferences
                if (-not $linked) { throw "Cannot verify linked issues for pull request #$($pr.number)." }
                foreach ($issue in $linked.nodes) {
                    if ($issue.repository.nameWithOwner -ieq $HomeAppRepository -and $issue.state -ceq 'OPEN') {
                        [void]$openIssues.Add($issue.number)
                    }
                }
            }
        }
    }
    $bodyIssues.ExceptWith($openIssues)
    foreach ($number in ($bodyIssues | Sort-Object)) {
        $issue = Invoke-WorkflowGitHub @("repos/$HomeAppRepository/issues/$number")
        if ($issue.number -ne $number -or $issue.state -cnotin @('open', 'closed')) {
            throw "Cannot verify issue #$number in $HomeAppRepository."
        }
        if (-not $issue.pull_request -and $issue.state -ceq 'open') { [void]$openIssues.Add($number) }
    }
    $openIssues
}

function Assert-PullRequest {
    param($PullRequest, $Snapshot)

    $expectedUrl = "https://github.com/$HomeAppRepository/pull/$($PullRequest.number)"
    if (-not $PullRequest.number -or $PullRequest.html_url -ine $expectedUrl -or
        $PullRequest.state -cne 'open' -or
        $PullRequest.head.repo.full_name -ine $HomeAppRepository -or
        $PullRequest.base.repo.full_name -ine $HomeAppRepository -or
        $PullRequest.head.ref -cne $Snapshot.Source -or $PullRequest.base.ref -cne $Snapshot.Base -or
        $PullRequest.head.sha -cne $Snapshot.Head) {
        throw "Cannot verify the open pull request against the published snapshot. Inspect $expectedUrl before retrying."
    }
}

Push-Location -LiteralPath $RepoRoot
try {
    $context = Get-WorkflowContext
    $source = $context.Branch
    $remote = Get-WorkflowRemoteBranches
    $releaseVersion = $null
    $reason = 'Explicit base'
    if ($source -clike 'release/*') {
        if ($source -cnotmatch $ReleasePattern) { throw 'Use release/MAJOR.MINOR.PATCH with no leading zeroes.' }
        $releaseVersion = $Matches.version
        if ($Base -and $Base -cne 'main') { throw 'Release branches must target main.' }
        $Base = 'main'
        $reason = 'Release branch targets main'
    }
    elseif (-not $Base) {
        $candidates = @(Get-WorkflowActiveReleases $remote)
        if ($candidates.Count -ne 1) {
            return [pscustomobject]@{
                Status = 'BaseSelectionRequired'; Repository = $context.Repository; Source = $source
                Candidates = $candidates
            }
        }
        $Base = $candidates[0]
        $reason = 'Only active release branch'
    }
    if ($Base -ceq $source -or -not $remote.ContainsKey($Base)) {
        throw 'The base must be an existing origin branch distinct from the source.'
    }
    $snapshot = [pscustomobject]@{
        Status = 'Resolved'; Repository = $context.Repository; Source = $source; Base = $Base
        Reason = $reason; Head = $context.Head; BaseHead = $remote[$Base]; PromotesRelease = [bool]$releaseVersion
    }
    if ($Action -eq 'Resolve') { return $snapshot }
    if (Invoke-WorkflowGit @('status', '--porcelain', '--untracked-files=all', '--ignore-submodules=none')) {
        throw 'PR preview requires a clean working tree. Publish task changes separately.'
    }
    if ($context.Head -cne $remote[$source]) {
        throw 'Local HEAD is not the published source tip. Publish it separately before opening a PR.'
    }
    $range = "$($snapshot.BaseHead)...$($snapshot.Head)"
    $files = @(Invoke-WorkflowGit @('diff', '--name-status', $range, '--'))
    if (-not $files.Count) { throw 'No changes remain against the selected base.' }
    if ($releaseVersion) {
        $blob = "$($context.Head):VERSION.txt"
        $versionLines = @(Invoke-WorkflowGit @('show', $blob))
        $size = Invoke-WorkflowGit @('cat-file', '-s', $blob)
        if ($versionLines.Count -ne 1 -or $versionLines[0] -cne $releaseVersion -or
            [int]$size -notin @((1 + $releaseVersion.Length), (2 + $releaseVersion.Length))) {
            throw "Published VERSION.txt must match $releaseVersion and end with a newline."
        }
    }

    $matching = @(Get-MatchingPullRequests $source $Base)
    if ($matching.Count -gt 1) {
        $snapshot.Status = 'PullRequestSelectionRequired'
        $snapshot | Add-Member -NotePropertyName PullRequests -NotePropertyValue @($matching.html_url)
        return $snapshot
    }
    if ($matching.Count -eq 1) {
        Assert-PullRequest $matching[0] $snapshot
        $snapshot.Status = 'Reused'
        $snapshot | Add-Member -NotePropertyName Url -NotePropertyValue $matching[0].html_url
        return $snapshot
    }
    if ([string]::IsNullOrWhiteSpace($Title) -or $Title -match '[\r\n]' -or [string]::IsNullOrWhiteSpace($Body)) {
        throw 'Supply a single-line title and non-empty body for the preview.'
    }
    $Title = $Title.Trim()
    $Body = ($Body -replace "`r`n", "`n").Trim()
    if ($IssueNumber) {
        Confirm-WorkflowIssue $IssueNumber
        if ($Body -cnotmatch "(?m)^Refs #$IssueNumber$") { $Body += "`n`nRefs #$IssueNumber" }
    }
    $commitRange = "$($snapshot.BaseHead)..$($snapshot.Head)"
    if ($snapshot.PromotesRelease) {
        $alreadyClosing = @(Get-BodyIssueReferences $Body -ClosingOnly)
        $closingLines = @(Get-ReleaseClosingIssues $snapshot $commitRange | Where-Object { $_ -notin $alreadyClosing } |
            ForEach-Object { "Closes #$_" })
        if ($closingLines.Count) { $Body += "`n`n" + ($closingLines -join "`n") }
    }
    $snapshot.Status = 'Preview'
    $snapshot | Add-Member -NotePropertyMembers @{
        Title = $Title; Body = $Body; Draft = [bool]$Draft; Files = $files
        Commits = @(Invoke-WorkflowGit @('log', '--format=%h %s', $commitRange, '--'))
    }
    # Hash a fixed field order, independent of how PowerShell enumerates the note properties.
    $fingerprint = Get-WorkflowFingerprint -Snapshot @($snapshot.Repository, $source, $Base, $snapshot.Head,
        $snapshot.BaseHead, $Title, $Body, [bool]$Draft)
    $snapshot | Add-Member -NotePropertyName Fingerprint -NotePropertyValue $fingerprint
    if ($Action -eq 'Preview') { return $snapshot }
    if (-not $CreateAuthorized -or $ApprovedFingerprint -cne $fingerprint) {
        throw 'Creating a pull request requires its current preview fingerprint and explicit authorization.'
    }
    if (-not $PSCmdlet.ShouldProcess("$HomeAppRepository $source -> $Base", 'Create approved pull request')) {
        return $snapshot
    }

    $payload = [IO.Path]::GetTempFileName()
    try {
        $request = @{ head = $source; base = $Base; title = $Title; body = $Body; draft = [bool]$Draft }
        [IO.File]::WriteAllText($payload, (ConvertTo-Json -InputObject $request -Compress))
        $created = Invoke-WorkflowGitHub @('--method', 'POST', "repos/$HomeAppRepository/pulls", '--input', $payload)
        $live = Invoke-WorkflowGitHub @("repos/$HomeAppRepository/pulls/$($created.number)")
        Assert-PullRequest $live $snapshot
        if ($live.title -cne $Title -or ($live.body -replace "`r`n", "`n") -cne $Body -or $live.draft -ne [bool]$Draft) {
            throw "The live title, body, or draft status differs from the approval: $($live.html_url)"
        }
    }
    catch {
        throw "PR creation was not verified. Run Preview to inspect for an existing PR before retrying. $($_.Exception.Message)"
    }
    finally { Remove-Item -LiteralPath $payload }

    $snapshot.Status = 'Created'
    $snapshot | Add-Member -NotePropertyName Url -NotePropertyValue $live.html_url
    $snapshot
}
finally { Pop-Location }
