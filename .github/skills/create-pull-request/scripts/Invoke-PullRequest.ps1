#Requires -Version 7.4

[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Resolve', 'Preview', 'Create', 'SquashMerge')][string]$Action = 'Resolve',
    [string]$Base,
    [string]$Title,
    [string]$Body,
    [switch]$Draft,
    [ValidateRange(0, [int]::MaxValue)][int]$IssueNumber,
    [string]$ApprovedFingerprint,
    [switch]$CreateAuthorized,
    [int]$PullRequestNumber,
    [long]$ReviewId,
    [string]$CleanReviewFingerprint,
    [string]$RepoRoot = (Join-Path $PSScriptRoot '..' '..' '..' '..')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..' '..' '_shared' 'GitWorkflow.ps1')

$reviewApiHeader = 'X-GitHub-Api-Version: 2026-03-10'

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

function Get-SubmittedCopilotReviews {
    param([string]$Endpoint)

    $pages = Invoke-WorkflowGitHub @('--paginate', '--slurp', '-H', $reviewApiHeader, "$Endpoint/reviews?per_page=100")
    foreach ($page in $pages) {
        foreach ($review in $page) {
            if ($review.is_copilot_code_review -eq $true -and $review.submitted_at) { $review }
        }
    }
}

function Get-CopilotReviewComments {
    param([string]$Endpoint, [long]$Id)

    $pages = Invoke-WorkflowGitHub @('--paginate', '--slurp', '-H', $reviewApiHeader,
        "$Endpoint/reviews/$Id/comments?per_page=100")
    foreach ($page in $pages) {
        foreach ($comment in $page) { $comment }
    }
}

function Get-CleanReviewFingerprint {
    param($PullRequest, $Review)

    Get-WorkflowFingerprint -Snapshot @($PullRequest.html_url, $PullRequest.base.ref, $Review.commit_id,
        $Review.id, $Review.state, $Review.body, $Review.copilot_code_review_effort)
}

function Wait-CopilotPullRequestReview {
    param($PullRequest, $Snapshot)

    $endpoint = "repos/$HomeAppRepository/pulls/$($PullRequest.number)"
    $previous = @(Get-SubmittedCopilotReviews $endpoint | ForEach-Object { $_.id })
    try {
        $request = Invoke-WorkflowGitHub @('--method', 'POST', '-H', $reviewApiHeader, "$endpoint/copilot-code-review",
            '-f', 'review_effort=balanced')
        if ($request.state -cne 'PENDING' -or -not $request.node_id) { throw 'Review request was not verified.' }
    }
    catch {
        # GitHub rejects duplicate requests with 409; the existing review still has to prove its effort.
        if ($_.Exception.Message -notmatch '\(HTTP 409\)') { throw }
    }

    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalMinutes -lt 15) {
        $current = Invoke-WorkflowGitHub @($endpoint)
        Assert-PullRequest $current $Snapshot
        if ($current.draft -ne $false) { throw 'The PR is no longer ready for review.' }

        $review = Get-SubmittedCopilotReviews $endpoint |
            Where-Object { $_.id -notin $previous -and $_.commit_id -ceq $Snapshot.Head } |
            Select-Object -Last 1
        if ($review) {
            if ($review.copilot_code_review_effort -cne 'balanced' -or
                $review.state -cnotin @('COMMENTED', 'APPROVED', 'CHANGES_REQUESTED')) {
                throw 'The new Copilot review is not a verifiable, completed Balanced review.'
            }
            $comments = @(Get-CopilotReviewComments $endpoint $review.id)
            $fingerprint = $null
            if (-not $comments.Count -and $review.state -cne 'CHANGES_REQUESTED') {
                $fingerprint = Get-CleanReviewFingerprint $current $review
            }
            return [pscustomobject]@{
                Status = 'Completed'; Id = $review.id; Url = $review.html_url; State = $review.state
                Overview = $review.body; Comments = $comments; CleanReviewFingerprint = $fingerprint
            }
        }
        Start-Sleep -Seconds 10
    }
    throw 'Timed out after 15 minutes waiting for a submitted Balanced Copilot review.'
}

function Get-VerifiedSquashMergeInput {
    param([string]$Endpoint, [long]$Id, [string]$Fingerprint)

    $current = Invoke-WorkflowGitHub @($Endpoint)
    $review = Get-SubmittedCopilotReviews $Endpoint |
        Where-Object { $_.commit_id -ceq $current.head.sha } |
        Select-Object -Last 1
    if (-not $review -or $review.id -ne $Id -or $review.copilot_code_review_effort -cne 'balanced' -or
        $review.state -cnotin @('COMMENTED', 'APPROVED') -or
        (Get-CleanReviewFingerprint $current $review) -cne $Fingerprint -or
        @(Get-CopilotReviewComments $Endpoint $Id).Count) {
        throw 'The assessed review is no longer the latest clean Balanced review of the current PR head.'
    }
    if ($current.state -cne 'open' -or $current.draft -ne $false -or
        $current.mergeable -ne $true -or $current.mergeable_state -cne 'clean') {
        throw "The PR is not ready for a direct squash merge (GitHub merge state: $($current.mergeable_state))."
    }
    $current
}

Push-Location -LiteralPath $RepoRoot
try {
    if ($Action -eq 'SquashMerge') {
        if ($PullRequestNumber -lt 1 -or $ReviewId -lt 1 -or -not $CleanReviewFingerprint) {
            throw 'SquashMerge requires the PR number, review ID, and an assessed clean review fingerprint.'
        }
        $endpoint = "repos/$HomeAppRepository/pulls/$PullRequestNumber"
        $url = "https://github.com/$HomeAppRepository/pull/$PullRequestNumber"
        try {
            $current = Get-VerifiedSquashMergeInput $endpoint $ReviewId $CleanReviewFingerprint
            if (-not $PSCmdlet.ShouldProcess($url, 'Squash-merge reviewed PR')) {
                return [pscustomobject]@{ Status = 'MergePreview'; Url = $url; Head = $current.head.sha }
            }
            $merge = Invoke-WorkflowGitHub @('--method', 'PUT', "$endpoint/merge",
                '-f', 'merge_method=squash', '-f', "sha=$($current.head.sha)")
            if ($merge.merged -ne $true -or -not $merge.sha) { throw "GitHub did not confirm the merge: $($merge.message)" }
            return [pscustomobject]@{ Status = 'Merged'; Url = $url; MergeCommit = $merge.sha }
        }
        catch {
            return [pscustomobject]@{ Status = 'MergeNotVerified'; Url = $url; Message = $_.Exception.Message }
        }
    }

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
    $approvalSummary = if ($Draft) {
        'Create this draft pull request.'
    } else {
        'Create this pull request, request a Balanced Copilot review, and squash-merge only if it reports no findings and GitHub permits the merge.'
    }
    if ($snapshot.PromotesRelease) {
        $approvalSummary += ' Merging closes the issues listed in the PR body and triggers container image and GitHub Release publication.'
    }
    $snapshot | Add-Member -NotePropertyMembers @{
        Title = $Title; Body = $Body; Draft = [bool]$Draft; Files = $files; ApprovalSummary = $approvalSummary
        Commits = @(Invoke-WorkflowGit @('log', '--format=%h %s', $commitRange, '--'))
    }
    # Hash a fixed field order, independent of how PowerShell enumerates the note properties.
    $fingerprint = Get-WorkflowFingerprint -Snapshot @($snapshot.Repository, $source, $Base, $snapshot.Head,
        $snapshot.BaseHead, $Title, $Body, [bool]$Draft, $approvalSummary)
    $snapshot | Add-Member -NotePropertyName Fingerprint -NotePropertyValue $fingerprint
    if ($Action -eq 'Preview') { return $snapshot }
    if (-not $CreateAuthorized -or $ApprovedFingerprint -cne $fingerprint) {
        throw 'Creating a pull request requires its current preview fingerprint and explicit authorization.'
    }
    if (-not $PSCmdlet.ShouldProcess("$HomeAppRepository $source -> $Base", $approvalSummary)) {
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
    $review = if (-not $Draft) {
        try { Wait-CopilotPullRequestReview $live $snapshot }
        catch { [pscustomobject]@{ Status = 'NotVerified'; Message = $_.Exception.Message } }
    }
    $snapshot | Add-Member -NotePropertyMembers @{ Url = $live.html_url; Number = $live.number; Review = $review }
    $snapshot
}
finally { Pop-Location }
