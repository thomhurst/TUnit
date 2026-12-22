$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($env:IMPACT_FORK -eq 'true' -or $env:GITHUB_EVENT_NAME -eq 'pull_request_target') {
    throw 'Impact evaluates MSBuild projects. Only run this action in trusted checkouts.'
}
if ((git rev-parse --is-shallow-repository) -eq 'true') {
    throw 'Use actions/checkout with fetch-depth set to 0 so Impact can compute the merge base.'
}
$destination = Join-Path $env:RUNNER_TEMP "impact-$([guid]::NewGuid())"
$impact = if ($env:IMPACT_HOST) {
    @((Resolve-Path -LiteralPath $env:IMPACT_HOST).Path, 'impact', '--action')
} else {
    @('tool', 'run', 'tunit-impact', '--')
}
New-Item -ItemType Directory -Path $destination | Out-Null
$options = @('--base', $env:IMPACT_BASE, '--mode', $env:IMPACT_MODE)
$cacheOptions = @()
if ($env:IMPACT_CONFIGURATION) {
    $options += @('--configuration', $env:IMPACT_CONFIGURATION)
    $cacheOptions += @('--configuration', $env:IMPACT_CONFIGURATION)
}
if ($env:IMPACT_SEMANTIC -eq 'true') { $options += '--semantic' }
if ($env:IMPACT_REACHABLE -eq 'true') { $options += '--reachable' }
if ($env:IMPACT_PROJECT) { $options += @('--project', $env:IMPACT_PROJECT) }
if ($env:IMPACT_OBSERVATIONS -and (Test-Path -LiteralPath $env:IMPACT_OBSERVATIONS)) {
    dotnet @impact cache --cache import --archive $env:IMPACT_OBSERVATIONS @cacheOptions
}
$plan = @(dotnet @impact list --json @options | ConvertFrom-Json)
$allProjects = @($plan | ForEach-Object project)
$projects = @($plan | Where-Object isTest | ForEach-Object project)
$confidence = @($plan | ForEach-Object confidence | Sort-Object -Unique)
# A build-only project has no affected tests. Build it instead of running dotnet test.
$matrix = @{ include = @($plan | Where-Object isTest | ForEach-Object {
    @{
        project = $_.project
        buildOnly = [bool]$_.buildOnly
        targetFrameworks = $_.targetFrameworks ?? @('*')
        activeComponents = $_.activeComponents ?? @()
        # Older hosts lack component details. Keep all test shards in that case.
        runAll = $_.runAll ?? (-not $_.buildOnly)
    }
}) }
"matrix=$(ConvertTo-Json -InputObject $matrix -Depth 4 -Compress)" >> $env:GITHUB_OUTPUT
"all-projects=$(ConvertTo-Json -InputObject $allProjects -Compress)" >> $env:GITHUB_OUTPUT
"projects=$(ConvertTo-Json -InputObject $projects -Compress)" >> $env:GITHUB_OUTPUT
"confidence=$(ConvertTo-Json -InputObject $confidence -Compress)" >> $env:GITHUB_OUTPUT
"count=$($projects.Count)" >> $env:GITHUB_OUTPUT
"Impact selected $($projects.Count) test projects. Confidence categories include $($confidence -join ', ')." >> $env:GITHUB_STEP_SUMMARY
function Export-Observations {
    if ($env:IMPACT_OBSERVATIONS) {
        $PSNativeCommandUseErrorActionPreference = $true
        dotnet @impact cache --cache export --archive $env:IMPACT_OBSERVATIONS @cacheOptions
    }
}
if ($env:IMPACT_SHADOW -eq 'true') {
    $report = Join-Path $destination 'validation.json'
    $PSNativeCommandUseErrorActionPreference = $false
    dotnet @impact run --shadow --parallel $env:IMPACT_PARALLEL --report $report @options
    $code = $LASTEXITCODE
    $failure = $null
    try {
        if (Test-Path -LiteralPath $report) {
            $result = Get-Content -Raw $report | ConvertFrom-Json
            "report=$report" >> $env:GITHUB_OUTPUT
            "execution-wall-ms=$($result.executionWallMs)" >> $env:GITHUB_OUTPUT
            "estimated-avoidable-wall-ms=$($result.estimatedAvoidableWallMs)" >> $env:GITHUB_OUTPUT
            "avoided-test-ms=$($result.avoidableTestMs)" >> $env:GITHUB_OUTPUT
            if (!$result.complete) { throw 'Incomplete Impact validation.' }
        }
    } catch {
        $failure = $_
    }
    # Export after the shadow run so the archive carries the recordings and call indexes it produced.
    try {
        Export-Observations
    } catch {
        # When validation already failed, its result is the one to report; an export failure must not replace it.
        if ($failure -or $code -ne 0) {
            Write-Host "::error::Impact cache export failed after a failed validation: $($_.Exception.Message)"
        } else {
            throw
        }
    }
    if ($failure) { throw $failure }
    exit $code
}
Export-Observations
