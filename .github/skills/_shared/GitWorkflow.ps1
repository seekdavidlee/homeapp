$HomeAppRepository = 'seekdavidlee/homeapp'
$ReleasePattern = '^release/(?<version>(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))\z'

function Invoke-WorkflowCommand {
    param([string]$Command, [string[]]$Arguments)

    $PSNativeCommandUseErrorActionPreference = $false
    $output = & $Command @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "$Command $($Arguments[0]) failed (exit ${LASTEXITCODE}): $($output -join "`n")"
    }
    $output | Where-Object { $_ -is [string] }
}

function Invoke-WorkflowGit {
    param([string[]]$Arguments)
    Invoke-WorkflowCommand git (@('--no-pager') + $Arguments)
}

function Invoke-WorkflowGitHub {
    param([string[]]$Arguments)
    $json = (Invoke-WorkflowCommand gh (@('api', '--hostname', 'github.com') + $Arguments)) -join "`n"
    ConvertFrom-Json -InputObject $json -NoEnumerate
}

function Get-WorkflowContext {
    param([switch]$VerifyPush, [switch]$AllowMain)

    $allowed = @("https://github.com/$HomeAppRepository", "https://github.com/$HomeAppRepository.git",
        "git@github.com:$HomeAppRepository", "git@github.com:$HomeAppRepository.git")
    $fetchUrls = @(Invoke-WorkflowGit @('remote', 'get-url', '--all', 'origin'))
    if ($fetchUrls.Count -ne 1 -or $fetchUrls[0] -cnotin $allowed) {
        throw "Expected a single origin fetch URL for $HomeAppRepository."
    }
    $pushUrl = $null
    if ($VerifyPush) {
        $pushUrls = @(Invoke-WorkflowGit @('remote', 'get-url', '--push', '--all', 'origin'))
        if ($pushUrls.Count -ne 1 -or $pushUrls[0] -cnotin $allowed) {
            throw "Expected a single origin push URL for $HomeAppRepository."
        }
        $pushUrl = $pushUrls[0]
    }
    $branch = Invoke-WorkflowGit @('branch', '--show-current')
    if (-not $branch -or ($branch -ceq 'main' -and -not $AllowMain)) {
        if ($AllowMain) { throw 'Switch to an attached branch before proceeding.' }
        throw 'Switch to an attached feature or release branch before proceeding.'
    }
    foreach ($state in 'MERGE_HEAD', 'rebase-apply', 'rebase-merge', 'CHERRY_PICK_HEAD', 'REVERT_HEAD', 'sequencer') {
        $path = Invoke-WorkflowGit @('rev-parse', '--git-path', $state)
        if (Test-Path -LiteralPath $path) { throw "Finish the in-progress Git operation ($state) first." }
    }
    if (Invoke-WorkflowGit @('ls-files', '--unmerged')) { throw 'Resolve Git conflicts first.' }

    [pscustomobject]@{
        Repository = $HomeAppRepository
        Branch = $branch
        Head = Invoke-WorkflowGit @('rev-parse', 'HEAD')
        FetchUrl = $fetchUrls[0]
        PushUrl = $pushUrl
    }
}

function Get-WorkflowRemoteBranches {
    $null = Invoke-WorkflowGit @('fetch', '--no-tags', '--no-recurse-submodules', '--prune', 'origin',
        '+refs/heads/*:refs/remotes/origin/*')
    $branches = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($line in (Invoke-WorkflowGit @('for-each-ref', '--format=%(objectname) %(refname:strip=3) %(symref)',
                'refs/remotes/origin/'))) {
        $sha, $name, $symbolicTarget = $line -split ' ', 3
        if (-not $symbolicTarget) { $branches.Add($name, $sha) }
    }
    return ,$branches
}

function Get-WorkflowActiveReleases {
    param($RemoteBranches)

    if (-not $RemoteBranches.ContainsKey('main')) { throw 'Required origin/main branch was not found.' }
    Invoke-WorkflowGit @('for-each-ref', "--no-merged=$($RemoteBranches['main'])",
        '--format=%(refname:strip=3)', 'refs/remotes/origin/release/') |
        Where-Object { $_ -cmatch $ReleasePattern }
}

function Get-WorkflowFingerprint {
    param($Snapshot)

    $json = ConvertTo-Json -InputObject $Snapshot -Depth 8 -Compress
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($json)))
}

function Confirm-WorkflowIssue {
    param([int]$Number, [switch]$PassThru)

    $issue = Invoke-WorkflowGitHub @("repos/$HomeAppRepository/issues/$Number")
    if ($issue.number -ne $Number -or $issue.pull_request) {
        throw "#$Number is not an issue in $HomeAppRepository."
    }
    if ($PassThru) { return $issue }
}
