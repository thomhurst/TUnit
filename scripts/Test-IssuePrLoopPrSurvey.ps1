#!/usr/bin/env pwsh
# `gh pr list` truncates status checks, comments and reviews at 100 per PR. The loop's
# survey must read such a PR in full, or its fingerprint never matches the one read after
# the claim and the PR is never dispatched.
$ErrorActionPreference = 'Stop'
$errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot 'Start-IssuePrLoop.ps1'), [ref]$null, [ref]$errors)
if ($errors.Count) { throw ($errors -join [Environment]::NewLine) }
foreach ($definition in $ast.EndBlock.Statements) {
    if ($definition -is [Management.Automation.Language.FunctionDefinitionAst] -and $definition.Name -in 'Test-PrListTruncated', 'Get-OpenPrs') {
        . ([scriptblock]::Create($definition.Extent.Text))
    }
}

$repoSlug = 'owner/repo'
$prFields = 'number,statusCheckRollup,comments,reviews'
function New-TestPr([int]$Number, [int]$Checks) {
    [pscustomobject]@{
        number            = $Number
        state             = 'OPEN'
        statusCheckRollup = @(1..$Checks | ForEach-Object { [pscustomobject]@{ name = "check-$_"; conclusion = 'SKIPPED' } })
        comments          = @()
        reviews           = @()
    }
}

$script:viewed = @()
function gh {
    $global:LASTEXITCODE = 0
    if ($args[1] -eq 'list') { return ConvertTo-Json -Depth 5 -InputObject @((New-TestPr 1 100), (New-TestPr 2 3)) }
    $script:viewed += [int]$args[2]
    ConvertTo-Json -Depth 5 -InputObject (New-TestPr ([int]$args[2]) 150)
}

$surveyed = @(Get-OpenPrs)
if (($script:viewed -join ',') -ne '1') { throw 'Only a PR whose list result may be truncated must be re-read.' }
if (@($surveyed[0].statusCheckRollup).Count -ne 150) { throw 'A PR with 100 listed checks must be surveyed with all of its checks.' }
if (@($surveyed[1].statusCheckRollup).Count -ne 3) { throw 'A complete list result must be used as is.' }

Write-Host 'Issue/PR loop PR survey tests passed.'
