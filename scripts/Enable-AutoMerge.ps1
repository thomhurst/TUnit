#!/usr/bin/env pwsh
# Enable-AutoMerge.ps1
# Arms GitHub native auto-merge (squash) for PR #<N>, pinned to the reviewed head.
#
#   1. runs  Assert-PrGreen.ps1 -ForAutoMerge  (no failed checks, `claude-review` passed
#      on the current head, no unresolved threads) and stops on any denial
#   2. arms  gh pr merge --auto --squash --match-head-commit <head>
#
# GitHub then merges once main's branch protection passes: its required checks and
# resolved conversations. GitHub does NOT disarm auto-merge when a new commit is pushed,
# so disarm it (gh pr merge --disable-auto) before pushing to an armed PR, and run this
# script again only after the new head's review.
#
# The caller must read and address every review body, inline finding, and issue comment
# BEFORE running this; the gate cannot judge review-body content.
#
# Auto-merge leaves the PR's worktree in place. Clean it up after the merge with
# scripts/Remove-MergedWorktrees.ps1.
#
# Usage: pwsh scripts/Enable-AutoMerge.ps1 -Pr 1234 [-Repo owner/name]
# Exit:  0 = armed; 1 = not armed (reason printed to stderr).

[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$Pr,
    [ValidatePattern('^[A-F0-9]{64}$')][string]$ReviewedSnapshot,
    [string]$Repo
)

$ErrorActionPreference = 'Stop'

function Fail([string]$reason) {
    [Console]::Error.WriteLine("NOT ARMED #${Pr} -- $reason")
    exit 1
}

$repoArgs = @()
if ($Repo) { $repoArgs = @('--repo', $Repo) }

# Only use after all required reviewers approved and all findings were dispositioned.
if ($ReviewedSnapshot) {
    $inspection = & (Join-Path $PSScriptRoot 'Read-PrFeedback.ps1') -Pr $Pr -Repo $Repo -PassThru
    $draft = $inspection.View
    if ($inspection.Snapshot -cne $ReviewedSnapshot -or -not $draft.isDraft -or $draft.mergeable -ne 'MERGEABLE') {
        Fail 'draft or feedback changed, inspect again'
    }
    if ($inspection.Threads | Where-Object { $_.isResolved -isnot [bool] -or -not $_.isResolved }) { Fail 'unresolved feedback' }
    # CI can start only after promotion. An explicitly empty rollup is valid on a draft.
    if ($draft.statusCheckRollup -isnot [array]) { Fail 'cannot verify draft check inventory' }
    if ($draft.statusCheckRollup.Count) {
        $checks = @(gh pr checks $Pr @repoArgs --json name,state | ConvertFrom-Json)
        if ($LASTEXITCODE -notin 0,8 -or -not $checks.Count -or
            ($checks | Where-Object { $_.state -notin 'SUCCESS','SKIPPED','NEUTRAL','IN_PROGRESS','PENDING','QUEUED','WAITING','REQUESTED','EXPECTED' })) {
            Fail 'cannot verify draft checks'
        }
    }
    gh pr ready $Pr @repoArgs
    if ($LASTEXITCODE -ne 0) { Fail 'could not mark ready' }
    $ready = gh pr view $Pr @repoArgs --json headRefOid,isDraft | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $ready.headRefOid -notmatch '^[a-f0-9]{40}$' -or $ready.isDraft -isnot [bool] -or $ready.isDraft) { Fail 'cannot verify promotion' }
    if ($ready.headRefOid -cne $draft.headRefOid) {
        gh pr ready $Pr @repoArgs --undo
        if ($LASTEXITCODE -ne 0) { Fail 'head changed and draft restoration failed' }
        Fail 'head changed, restored draft'
    }
}


# Capture the head before the gate so a push racing the gate cannot be armed unreviewed:
# --match-head-commit makes GitHub refuse if the head moved since.
$head = gh pr view $Pr @repoArgs --json headRefOid --jq '.headRefOid' 2>$null
if ($LASTEXITCODE -ne 0 -or -not $head) { Fail "could not read PR head (exit $LASTEXITCODE)" }
$head = $head.Trim()
if ($ReviewedSnapshot -and $head -cne $draft.headRefOid) { Fail 'head moved before arming' }

$gateArgs = @('-Pr', $Pr, '-ForAutoMerge')
if ($Repo) { $gateArgs += @('-Repo', $Repo) }
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Assert-PrGreen.ps1') @gateArgs
if ($LASTEXITCODE -ne 0) { Fail "auto-merge gate denied (see above)" }

gh pr merge $Pr @repoArgs --auto --squash --match-head-commit $head
if ($LASTEXITCODE -ne 0) { Fail "gh pr merge --auto failed (exit $LASTEXITCODE)" }

Write-Host "Armed auto-merge for #${Pr} at $head."
exit 0
