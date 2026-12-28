#!/usr/bin/env pwsh
# Offline GitHub fixture. Exercise pagination and invalidate a stale disposition.
$ErrorActionPreference = 'Stop'
$reader = Join-Path $PSScriptRoot 'Read-PrFeedback.ps1'
$body = 'initial'
$broken = $false
$actions = [Collections.Generic.List[string]]::new()
function gh {
    $global:LASTEXITCODE = 0
    switch ("$($args[0]) $($args[1])") {
        'api graphql' {
            if ('--paginate' -notin $args -or '--slurp' -notin $args) { throw 'missing pagination' }
            $pages = foreach ($more in $true,$false) {
                $node = @{ id="thread-$more"; isResolved=$true }
                @{data=@{repository=@{pullRequest=@{reviewThreads=@{nodes=@($node);pageInfo=@{hasNextPage=$more}}}}}}
            }
            ConvertTo-Json -InputObject $pages -Depth 10 -Compress
        }
        'pr view' {
            $sha = if ($actions.Count) { 'b' * 40 } else { 'a' * 40 }
            $rollup = @()
            if ($failUndo) { $rollup = @(@{name='build'}) }
            @{statusCheckRollup=$rollup;headRefOid=$sha;isDraft=($actions.Count -eq 0);state='OPEN';baseRefName='main';mergeable='MERGEABLE'} | ConvertTo-Json -Compress
        }
        'pr checks' { '[{"name":"build","state":"SUCCESS"}]' }
        'pr ready' {
            if ('--undo' -in $args) {
                $actions.Add('undo')
                if ($failUndo) { $global:LASTEXITCODE = 1 }
            } else { $actions.Add('ready') }
        }
        default {
            if ($args[0] -ne 'api' -or '--paginate' -notin $args) { throw "Unexpected gh call $args" }
            if ($args[1] -like '*/issues/*') {
                if ($broken) { $global:LASTEXITCODE = 1; return }
                @{id=1;body=$body} | ConvertTo-Json -Compress
            }
        }
    }
}
function Inspect-Feedback { & $reader -Pr 7 -Repo fixture/repo -PassThru }
$first = Inspect-Feedback
if ($first.Threads.Count -ne 2 -or $first.Snapshot -cne (Inspect-Feedback).Snapshot) { throw 'unstable or incomplete read' }
$body = 'edited'
$current = Inspect-Feedback
if ($first.Snapshot -ceq $current.Snapshot) { throw 'missed edit' }
$broken = $true
try { Inspect-Feedback; throw 'accepted partial feedback' }
catch { if ($_.Exception.Message -notlike 'Cannot read issues/*') { throw } }
$broken = $false
foreach ($failUndo in $false,$true) {
    $actions.Clear()
    $errors = [IO.StringWriter]::new()
    $original = [Console]::Error
    try {
        [Console]::SetError($errors)
        & (Join-Path $PSScriptRoot 'Enable-AutoMerge.ps1') -Pr 7 -Repo fixture/repo -ReviewedSnapshot $current.Snapshot
        $code = $LASTEXITCODE
    } finally { [Console]::SetError($original) }
    $expected = if ($failUndo) { 'draft restoration failed' } else { 'restored draft' }
    if ($code -ne 1 -or ($actions -join ',') -ne 'ready,undo' -or $errors.ToString() -notmatch $expected) {
        throw "Incorrect handling of changed head ($actions) $errors"
    }
}
Write-Host 'PR feedback tests passed'
