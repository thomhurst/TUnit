#!/usr/bin/env pwsh
# Start-IssuePrLoop.ps1
# Runs the issue-pr-loop skill one unit at a time, each in a fresh agent process.
# A long-lived agent session keeps growing its context, and model latency grows with
# it. Starting a new process per unit keeps every unit's context small.
#
# The script, not the agent, does the cheap deterministic work of each unit:
#   1. Checks that the lock Redis answers. When it does not (for example Docker is
#      down), it backs off without starting an agent.
#   2. Schedules shared maintenance and surveys open PRs and issues with `gh`. When
#      the latest push CI run of any workflow on main failed, fixing main comes first.
#   3. Includes draft PRs for review processing. Skips `needs-human` and `on-hold`
#      items, PRs whose checks are still running (unless they conflict, have unresolved
#      review threads, or have a changes-requested review newer than the last push), and items whose GitHub state is
#      unchanged since an agent last deferred them. Also skips issues that cannot be worked yet: issues with open native
#      sub-issues or open `blocked_by` dependencies, issues that already have an open
#      closing PR, and bot-owned tracking issues. Stranded branches follow the same
#      rules. Ranks local `issue-*` branches with unpublished commits and no open PR
#      above new issues. Starts no new issue while -MaxOpenPrs or more of the loop's
#      PRs are open and not parked, because every PR in flight is another chance of a
#      conflict; existing PRs, stranded branches, and stale claims still run. Takes issues by `priority:*` tier (critical, high, medium or
#      unlabelled, low), `ci` first within a tier, then parents whose sub-issues are all
#      closed, then issues that block the most other issues. An item that a deferral
#      named as its blocker goes first, so the next unit works the blocker instead of
#      the blocked item.
#   4. Acquires the item's Redis lock, moving on to the next candidate when another
#      worker holds it.
#   5. Starts the agent on that one item, with lower reasoning effort for PRs that
#      look ready to merge. When nothing is actionable, or every -TriageEvery units,
#      it starts a triage unit instead: the agent audits a batch of open issues and
#      parked PRs with changed evidence or expired audits. Parked audits start at
#      -ParkedAuditHours and back off to a week. When triage has nothing due either, it starts a discovery unit at
#      most every -DiscoveryHours, which files new claimable issues, and otherwise lists
#      the items that wait for a person before it sleeps. Triage revisits parents with parked children.
# After the agent ends, the script releases the lock if the agent left it held. On a
# deferred, waiting, failed, or missing result it records the item's current fingerprint
# with `AgentLocks.ps1 defer`, so later units skip it until its head, checks,
# mergeability, comments, or labels change, or until the deferral expires. Comments
# marked with `<!-- issue-pr-loop -->` are the loop's own and do not count as a change.
# Each repeat deferral of an unchanged item doubles its expiry, starting at -DeferSeconds
# and capped at -MaxDeferSeconds. A deferral whose blocker is parked (`needs-human` or
# `on-hold`) does not expire while that blocker stays parked. A `waiting` result names a
# workflow run, and the item returns when the newest run of that workflow on the same head
# completes. A deferral without a category gets a short expiry. The deferral record keeps
# the reason, and the next unit on the unchanged item receives it, so it can start from
# that blocker. Any other result drops the record. Every unit appends one JSON line to
# units.jsonl in the log directory; -Report summarizes it.
#
# AGENT SELECTION (-Agent auto):
#   - CLAUDECODE=1        -> launched from Claude Code, so run `claude -p`.
#   - CODEX_THREAD_ID set -> launched from Codex, so run `codex exec`.
#   - otherwise           -> the only agent CLI on PATH; Codex when both are present.
#
# Each run gets its own lock owner (the *_AGENT_LOCK_OWNER_ID variable that
# scripts/AgentLocks.ps1 reads), so ownership never leaks between units. Claude units
# stream JSON events: each event goes to the unit log and each tool call prints one
# progress line, because plain `claude -p` prints nothing until the unit exits. The agent
# ends with a `RESULT: ...` line (see the skill's single-unit mode). When nothing is
# actionable the loop waits -IdleSeconds before the next survey, because pending CI and
# reviews make new work appear later.
#
# Run several copies in separate terminals for parallel workers; Redis locks keep
# them on different items.
#
# Stop:   pwsh scripts/Start-IssuePrLoop.ps1 -Stop touches the stop file (checked between units),
#         or Ctrl+C. One touch stops every running copy; copies started after it ignore it.
# -InitialPrompt is passed to every worker. Start with "Prioritise", "Prioritize",
# "Prefer" or "Focus on" to steer issue selection through the first sentence or line.
# Explicit #numbers come first, then distinct matching words in titles and labels.
# Ties and unmatched issues keep the usual order. Preview the assignment with -DryRun.
# Example: pwsh scripts/Start-IssuePrLoop.ps1 -InitialPrompt "Prioritise test coverage and documentation issues."
# Usage:  pwsh scripts/Start-IssuePrLoop.ps1 [-Agent auto|claude|codex] [-InitialPrompt text] [-IdleSeconds n] [-MaxUnits n]
#           [-DeferSeconds n] [-MaxDeferSeconds n] [-MaxOpenPrs n] [-LightEffort level] [-HeavyEffort level]
#           [-TriageEvery n] [-TriageBatch n] [-AuditDays n] [-ParkedAuditHours n] [-DiscoveryHours n] [-DryRun]
#         pwsh scripts/Start-IssuePrLoop.ps1 -Report [-ReportHours n]
#         pwsh scripts/Start-IssuePrLoop.ps1 -Stop

[CmdletBinding()]
param(
    [ValidateSet('auto', 'claude', 'codex')]
    [string]$Agent = 'auto',
    [ValidateRange(0, 86400)]
    [int]$IdleSeconds = 600,
    # 0 means no limit.
    [ValidateRange(0, [int]::MaxValue)]
    [int]$MaxUnits = 0,
    # How long a deferral suppresses an item whose GitHub state has not changed.
    [ValidateRange(60, 604800)]
    [int]$DeferSeconds = 21600,
    # Upper bound for a repeatedly deferred item's backoff.
    [ValidateRange(60, 604800)]
    [int]$MaxDeferSeconds = 259200,
    # Open, unparked loop PRs at which no new issue is started. 0 means no limit.
    [ValidateRange(0, 1000)]
    [int]$MaxOpenPrs = 15,
    # Reasoning effort for PRs that look ready to merge, and for all other units.
    # An empty value keeps the agent's configured default.
    [string]$LightEffort = 'medium',
    [string]$HeavyEffort = '',
    [string]$LogDirectory = (Join-Path ([IO.Path]::GetTempPath()) 'issue-pr-loop'),
    # Run a triage unit after this many work units even when work is queued. 0 disables it.
    [ValidateRange(0, 1000)]
    [int]$TriageEvery = 10,
    # Most issues and PRs that one triage unit audits.
    [ValidateRange(1, 50)]
    [int]$TriageBatch = 8,
    # Days before triage audits an item again.
    [ValidateRange(1, 90)]
    [int]$AuditDays = 3,
    # Hours before triage audits a parked (`needs-human` or `on-hold`) item again.
    [ValidateRange(1, 168)]
    [int]$ParkedAuditHours = 24,
    # Least hours between discovery units, which run only when nothing else is due. 0 disables them.
    [ValidateRange(0, 168)]
    [int]$DiscoveryHours = 6,
    # Survey and claim once, print the chosen item and its prompt, release, and exit.
    [switch]$DryRun,
    # Summarize units.jsonl for this repository over the last -ReportHours, and exit.
    [switch]$Report,
    [int]$ReportPr,
    [ValidateRange(1, 8760)]
    [int]$ReportHours = 24,
    # Ask every running copy to stop after its current unit, and exit.
    [switch]$Stop,
    [string]$InitialPrompt = ''
)

$ErrorActionPreference = 'Stop'

function Resolve-Agent([string]$Requested) {
    if ($Requested -ne 'auto') { return $Requested }
    if ($env:CLAUDECODE -eq '1') { return 'claude' }
    if (-not [string]::IsNullOrWhiteSpace($env:CODEX_THREAD_ID)) { return 'codex' }
    $hasCodex = [bool](Get-Command codex -ErrorAction SilentlyContinue)
    $hasClaude = [bool](Get-Command claude -ErrorAction SilentlyContinue)
    if ($hasCodex) { return 'codex' }
    if ($hasClaude) { return 'claude' }
    throw 'Neither codex nor claude is on PATH. Install one or pass -Agent.'
}

# Appends one stream-json line to the log, prints a progress line for each tool call,
# and returns the final answer text from the `result` event.
function Write-ClaudeEvent([string]$Line, [string]$Log, [hashtable]$Usage = @{}) {
    Add-Content -LiteralPath $Log -Value $Line
    try { $streamEvent = $Line | ConvertFrom-Json -ErrorAction Stop }
    catch {
        # stderr and other non-JSON output.
        if ($Line.Trim()) { Write-Host "  $Line" }
        return
    }
    if ($streamEvent.type -eq 'result') { $Usage.Value = $streamEvent.usage; return [string]$streamEvent.result }
    if ($streamEvent.type -ne 'assistant') { return }
    foreach ($block in @($streamEvent.message.content)) {
        if ($block.type -ne 'tool_use') { continue }
        $toolInput = $block.input
        $detail = @($toolInput.description, $toolInput.command, $toolInput.file_path, $toolInput.pattern, $toolInput.skill, $toolInput.prompt) |
            Where-Object { $_ } |
            Select-Object -First 1
        $detail = ([string]$detail -replace '\s+', ' ').Trim()
        if ($detail.Length -gt 120) { $detail = $detail.Substring(0, 117) + '...' }
        Write-Host ('  {0:HH:mm:ss} {1}: {2}' -f (Get-Date), $block.name, $detail)
    }
}

$repo = git -C $PSScriptRoot rev-parse --show-toplevel
if ($LASTEXITCODE -ne 0 -or -not $repo) { throw 'Start-IssuePrLoop.ps1 must run from a Git checkout.' }
$repo = $repo.Trim()
$unitsFile = Join-Path $LogDirectory 'units.jsonl'

function Get-DeliveryReport($Slug, $Number, $Records) {
    $pr = gh pr view $Number --repo $Slug --json state,headRefOid,mergedAt,createdAt,closingIssuesReferences | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw "Cannot read PR #$Number" }
    $units = @($Records | Where-Object { $_.deliveryPr -eq $Number })
    $worker = [double]($units | Measure-Object seconds -Sum).Sum
    Write-Host "#$Number $($pr.state) merged=$($pr.mergedAt) head=$($pr.headRefOid) issues=$($pr.closingIssuesReferences.number -join ',') windowWorkerSeconds=$worker"
    $runs = @($units.workflowRun | Where-Object { $_ } | Sort-Object -Unique)
    foreach ($id in $runs) {
        $jobs = @(gh api "repos/$Slug/actions/runs/$id/jobs?filter=all&per_page=100" --paginate --jq '.jobs[] | select(.started_at and .completed_at and .conclusion != "skipped") | {started_at,completed_at,labels}' |
            ForEach-Object { $_ | ConvertFrom-Json })
        if ($LASTEXITCODE -ne 0) { throw "Cannot read run $id" }
        if (-not $jobs.Count) { Write-Host "Run $id has no completed jobs"; continue }
        $cpu = 0.0
        $unknown = 0
        foreach ($job in $jobs) {
            if (($job.labels -join ' ') -match '\bubicloud-standard-(\d+)\b') {
                $cpu += [int]$Matches[1] * ([datetime]$job.completed_at - [datetime]$job.started_at).TotalMinutes
            } else { $unknown++ }
        }
        $span = ([datetime]@($jobs.completed_at | Sort-Object)[-1] - [datetime]@($jobs.started_at | Sort-Object)[0]).TotalMinutes
        Write-Host ('Recorded run {0}: job span {1:N1} min, known vCPU-minutes {2:N1}, unknown runner jobs {3}' -f $id,$span,$cpu,$unknown)
    }
}

function Get-LoopRecords($File) {
    if (-not (Test-Path -LiteralPath $File)) { return }
    Get-Content -LiteralPath $File | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } } |
        Where-Object { $_.repo -eq $reportSlug -and [datetime]$_.endedAt -ge $since }
}

function Write-LoopRecord($File, $Record) {
    try { Add-Content -LiteralPath $File -Value ($Record | ConvertTo-Json -Depth 8 -Compress) }
    catch { Write-Warning "Cannot append to ${File}: $_" }
}

if ($Report -or $ReportPr) {
    Push-Location $repo
    try { $reportSlug = gh repo view --json nameWithOwner --jq .nameWithOwner }
    finally { Pop-Location }
    $since = [datetime]::UtcNow.AddHours(-$ReportHours)
    $records = @(Get-LoopRecords $unitsFile)
    if ($ReportPr) { Get-DeliveryReport $reportSlug $ReportPr $records }
    foreach ($file in 'surveys','maintenance') {
        $source = Join-Path $LogDirectory "$file.jsonl"
        if (-not (Test-Path -LiteralPath $source)) { continue }
        $rows = @(Get-LoopRecords $source)
        if ($file -eq 'surveys') {
            Write-Host "Surveys $($rows.Count), idle $(@($rows | Where-Object idle).Count), preflight seconds $(($rows | Measure-Object preflightSeconds -Sum).Sum), survey seconds $(($rows | Measure-Object surveySeconds -Sum).Sum)"
        } else { Write-Host "Background sweeps $($rows.Count), seconds $(($rows | Measure-Object sweepSeconds -Sum).Sum)" }
    }
    $total = [Math]::Max(1, ($records | Measure-Object seconds -Sum).Sum)
    Write-Host "issue-pr-loop: $($records.Count) unit(s) for $reportSlug in the last $ReportHours h"
    $records | Group-Object outcome | Sort-Object Count -Descending | ForEach-Object {
        $sum = ($_.Group | Measure-Object seconds -Sum).Sum
        Write-Host ('  {0,-10} {1,5} units  {2,6:N1} min avg  {3,5:N1} h  {4,3:N0}% of agent time' -f $_.Name, $_.Count, ($sum / $_.Count / 60), ($sum / 3600), (100 * $sum / $total))
    }
    $repeats = @($records | Where-Object outcome -eq 'deferred' | Group-Object { "$($_.kind) #$($_.number)" } | Where-Object Count -gt 1 | Sort-Object Count -Descending | Select-Object -First 10)
    if ($repeats.Count -gt 0) {
        Write-Host '  repeat deferrals:'
        foreach ($g in $repeats) { Write-Host ('    {0,-14} {1,3}x  {2}' -f $g.Name, $g.Count, ($g.Group | Select-Object -Last 1).result) }
    }
    exit 0
}

$commonDir = git -C $repo rev-parse --path-format=absolute --git-common-dir
if ($LASTEXITCODE -ne 0 -or -not $commonDir) { throw 'Cannot locate shared checkout state' }
$stopFile = Join-Path $commonDir 'issue-pr-loop.stop'
$startedUtc = [datetime]::UtcNow

# Concurrent copies share one stop file, so no copy deletes it: a request is any write
# after this copy started, which stops every running copy and leaves later starts alone.
function Test-StopRequested([string]$Path, [datetime]$SinceUtc) {
    $file = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    return [bool]$file -and $file.LastWriteTimeUtc -ge $SinceUtc
}

function Request-LoopStop([string]$Path) {
    if (Test-Path -LiteralPath $Path) { (Get-Item -LiteralPath $Path).LastWriteTimeUtc = [datetime]::UtcNow }
    else { New-Item -ItemType File -Path $Path | Out-Null }
}
if ($Stop) {
    Request-LoopStop $stopFile
    Write-Host "issue-pr-loop: touched $stopFile; every running copy stops after its current unit"
    exit 0
}
$selected = Resolve-Agent $Agent
$agentLocks = Join-Path $repo 'scripts/AgentLocks.ps1'
$sweepScript = Join-Path $repo 'scripts/Remove-MergedWorktrees.ps1'

# Each repository's lock script names its own owner variable (for example RESPIRE_AGENT_LOCK_OWNER_ID).
$ownerVariable = Select-String -LiteralPath $agentLocks -CaseSensitive -Pattern '\b([A-Z][A-Z0-9_]*_AGENT_LOCK_OWNER_ID)\b' |
    Select-Object -First 1 |
    ForEach-Object { $_.Matches[0].Groups[1].Value }
if (-not $ownerVariable) { throw 'scripts/AgentLocks.ps1 does not name an *_AGENT_LOCK_OWNER_ID variable.' }

# The skill lives under .claude or .agents depending on the repository; name it by path so either agent finds it.
# With core.symlinks=false a symlinked SKILL.md checks out as a one-line path stub, so require real content.
$skill = @('.agents/skills/issue-pr-loop/SKILL.md', '.claude/skills/issue-pr-loop/SKILL.md') |
    Where-Object {
        $candidate = Join-Path $repo $_
        (Test-Path -LiteralPath $candidate) -and (Select-String -LiteralPath $candidate -Pattern '^name:\s*issue-pr-loop' -Quiet)
    } |
    Select-Object -First 1
if (-not $skill) { throw 'issue-pr-loop SKILL.md not found under .claude/skills or .agents/skills.' }
New-Item -ItemType Directory -Force $LogDirectory | Out-Null

Push-Location $repo
try { $repoSlug = gh repo view --json nameWithOwner --jq .nameWithOwner }
finally { Pop-Location }
if ($LASTEXITCODE -ne 0 -or -not $repoSlug) { throw 'gh repo view failed; check gh auth status.' }
$repoSlug = $repoSlug.Trim()

function Invoke-Locks([string[]]$Arguments, [int]$TimeoutSeconds = 120) {
    # Docker Desktop can hang `docker` calls indefinitely, so bound every lock call.
    # A thread job avoids the child-session handshake. The lock script still runs in its own process.
    $job = Start-ThreadJob -ScriptBlock {
        param($Script, $LockArgs)
        $out = @(& pwsh -NoProfile -File $Script @LockArgs 2>&1 | ForEach-Object { $_.ToString() })
        [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = ($out -join "`n").Trim() }
    } -ArgumentList $agentLocks, $Arguments
    try {
        if (-not (Wait-Job $job -Timeout $TimeoutSeconds)) {
            return [pscustomobject]@{ ExitCode = 124; Output = "timed out after $TimeoutSeconds s" }
        }
        return Receive-Job $job
    }
    finally { Remove-Job $job -Force }
}

function Get-Hash([string]$Text) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text))).ToLowerInvariant()
}

function Get-CheckState($Check) {
    if ($Check.PSObject.Properties['conclusion'] -and $Check.conclusion) { return [string]$Check.conclusion }
    if ($Check.PSObject.Properties['state'] -and $Check.state) { return [string]$Check.state }
    return [string]$Check.status
}

# Agents mark every comment they post with this, so the loop's own blocker comments do
# not make a deferred item look changed.
$loopMarker = '<!-- issue-pr-loop -->'

# Returns the newest creation time among comments the loop did not write.
function Get-LatestOutsideComment($Comments) {
    @($Comments | Where-Object { $_ -and -not ([string]$_.body).Contains($loopMarker) } |
        ForEach-Object { [string]$_.createdAt } | Sort-Object) | Select-Object -Last 1
}

# The fingerprint covers everything that can make a deferred item worth another look.
# Survey and post-unit fingerprints use the same fields, so they compare directly.
# They leave out updatedAt, which every loop comment and cross-reference changes.
function Get-PrFingerprint($Pr, [switch]$ReviewWait) {
    $checks = @($Pr.statusCheckRollup | ForEach-Object {
            $name = if ($_.PSObject.Properties['name'] -and $_.name) { $_.name } else { $_.context }
            $state = Get-CheckState $_
            if (-not $ReviewWait -or $state -in 'FAILURE', 'ERROR', 'TIMED_OUT', 'CANCELLED', 'ACTION_REQUIRED', 'STARTUP_FAILURE') {
                '{0}={1}' -f $name, $state
            }
        } | Sort-Object)
    $labels = @($Pr.labels | ForEach-Object { $_.name } | Sort-Object)
    # The loop replies to review threads as the PR author, which GitHub records as reviews.
    $review = @($Pr.reviews | Where-Object { $_.author.login -ne $Pr.author.login } |
        ForEach-Object { [string]$_.submittedAt } | Sort-Object) | Select-Object -Last 1
    # Reviewers can edit a verdict in place without changing the comment creation time.
    $comment = Get-Hash ((@($Pr.comments | Where-Object { $_ -and -not ([string]$_.body).Contains($loopMarker) } |
                ForEach-Object { "$($_.id)|$($_.createdAt)|$($_.body)" })) -join [char]0)
    # Codex can approve with a reaction on our request instead of posting a review.
    # Wake the agent on reaction changes; it verifies the reacting account and verdict.
    $codexReactions = @($Pr.comments | Where-Object {
            ([string]$_.body).Contains("<!-- codex-review:$($Pr.headRefOid) -->")
        } | ForEach-Object {
            '{0}={1}' -f $_.id, (ConvertTo-Json -InputObject $_.reactionGroups -Compress -Depth 10)
        } | Sort-Object)
    $mergeState = if (-not $ReviewWait) { $Pr.mergeStateStatus }
    Get-Hash ((@($Pr.state, $Pr.headRefOid, [bool]$Pr.autoMergeRequest, $Pr.isDraft, $Pr.mergeable, $mergeState, ($labels -join ','), $review, $comment) + $checks + $codexReactions) -join '|')
}

function ConvertTo-Instant($Value) {
    if ($Value -is [datetime]) { return [DateTimeOffset]$Value }
    if ($Value) { return [DateTimeOffset]::Parse([string]$Value, [Globalization.CultureInfo]::InvariantCulture) }
    return $null
}

# True when a PR has review feedback that no unit has dispositioned: an unresolved review
# thread (units resolve each thread they disposition), or a changes-requested review newer
# than both the last push and the loop's last reply. Such feedback can be handled while
# checks still run. Conversation comments do not count: a finished review with no
# findings is also a comment, and would send units to PRs with nothing to do.
function Test-HasNewFeedback($Pr, $Activity) {
    if (-not $Activity) { return $false }
    if ($Activity.UnresolvedThreads -gt 0) { return $true }
    $since = ConvertTo-Instant $Activity.HeadCommittedAt
    if (-not $since) { return $false }
    $requested = [Collections.Generic.List[object]]::new()
    foreach ($review in @($Pr.reviews)) {
        if (-not $review -or -not $review.submittedAt) { continue }
        $at = ConvertTo-Instant $review.submittedAt
        # The loop replies to review threads as the PR author, which GitHub records as reviews.
        if ($review.author.login -eq $Pr.author.login) { if ($at -gt $since) { $since = $at } }
        elseif ($review.state -eq 'CHANGES_REQUESTED') { $requested.Add($at) }
    }
    foreach ($comment in @($Pr.comments)) {
        if ($comment -and $comment.createdAt -and ([string]$comment.body).Contains($loopMarker)) {
            $at = ConvertTo-Instant $comment.createdAt
            if ($at -gt $since) { $since = $at }
        }
    }
    @($requested | Where-Object { $_ -gt $since }).Count -gt 0
}

# Returns PR number -> head commit time and unresolved review thread count for open PRs.
# `gh pr list --json commits` asks for every commit's authors and exceeds GitHub's
# GraphQL node limit, so this asks only for the head commit.
function Get-PrActivity {
    $query = 'query($owner: String!, $name: String!, $cursor: String) { repository(owner: $owner, name: $name) { ' +
        'pullRequests(states: OPEN, first: 100, after: $cursor) { pageInfo { hasNextPage endCursor } ' +
        'nodes { number commits(last: 1) { nodes { commit { committedDate } } } reviewThreads(first: 100) { nodes { isResolved } } } } } }'
    $activity = @{}
    $cursor = $null
    do {
        $variables = if ($cursor) { @('-f', "cursor=$cursor") } else { @() }
        $page = (Invoke-GraphQl $query $variables).pullRequests
        foreach ($node in @($page.nodes)) {
            $activity[[int]$node.number] = [pscustomobject]@{
                HeadCommittedAt   = @($node.commits.nodes)[0].commit.committedDate
                UnresolvedThreads = @($node.reviewThreads.nodes | Where-Object { -not $_.isResolved }).Count
            }
        }
        $cursor = $page.pageInfo.endCursor
    } while ($page.pageInfo.hasNextPage)
    return $activity
}

function Get-IssueFingerprint($Issue) {
    $labels = @($Issue.labels.nodes | ForEach-Object { $_.name } | Sort-Object)
    $assignees = @($Issue.assignees.nodes | ForEach-Object { $_.login } | Sort-Object)
    $prs = @($Issue.closedByPullRequestsReferences.nodes | ForEach-Object { '{0}:{1}' -f $_.number, $_.state } | Sort-Object)
    # A child closing is no new evidence for its parent, since native sub-issue links are the
    # only record of a parent's children. A new child, or the last open one closing, is.
    $children = '{0}/{1}' -f $Issue.subIssuesSummary.total, ($Issue.subIssuesSummary.total -gt $Issue.subIssuesSummary.completed)
    Get-Hash ((@($Issue.lastEditedAt, ($labels -join ','), ($assignees -join ','), (Get-LatestOutsideComment $Issue.comments.nodes),
                $children, $Issue.issueDependenciesSummary.blockedBy, ($prs -join ','))) -join '|')
}

# Returns number -> state (OPEN, PARKED, CLOSED, MERGED, MISSING) for issues and PRs, in
# one query. PARKED is an open item labelled `needs-human` or `on-hold`: no unit works it,
# so an item blocked on it waits for a person or for the label to go. Returns $null when
# the lookup fails, so callers can fall back to the item's own fingerprint.
function Get-ReferenceStates([int[]]$Numbers) {
    $Numbers = @($Numbers | Sort-Object -Unique)
    $states = @{}
    if ($Numbers.Count -eq 0) { return $states }
    $owner, $name = $repoSlug -split '/', 2
    $item = 'state labels(first: 30) { nodes { name } }'
    $fields = ($Numbers | ForEach-Object { "n${_}: issueOrPullRequest(number: $_) { ... on Issue { $item } ... on PullRequest { $item } }" }) -join ' '
    $query = 'query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) { ' + $fields + ' } }'
    # A missing number makes gh exit 1, but stdout still carries the data for the rest.
    $json = gh api graphql -f "query=$query" -f "owner=$owner" -f "name=$name" 2>$null
    try { $repository = ($json | ConvertFrom-Json -ErrorAction Stop).data.repository }
    catch { return $null }
    if (-not $repository) { return $null }
    foreach ($n in $Numbers) {
        $node = $repository."n$n"
        $states[$n] = if (-not $node) { 'MISSING' }
        elseif ($node.state -eq 'OPEN' -and @($node.labels.nodes | Where-Object { $_.name -in $parkedLabels }).Count -gt 0) { 'PARKED' }
        else { [string]$node.state }
    }
    return $states
}

# A deferral reason names its blockers as #N. Recording their states lets a survey retry
# the item as soon as a blocker closes or merges, even though the item itself is unchanged.
# Longer digit runs after # are run, job or comment ids, not issue numbers, and overflow [int].
function Get-ReasonReferences([string]$Reason, [int]$Self) {
    @([regex]::Matches($Reason, '#(\d{1,7})(?!\d)') | ForEach-Object { [int]$_.Groups[1].Value } |
        Where-Object { $_ -ne $Self } | Sort-Object -Unique | Select-Object -First 20)
}

function Format-References([int[]]$Numbers, [hashtable]$States) {
    ($Numbers | ForEach-Object { '{0}:{1}' -f $_, $States[$_] }) -join ','
}

$prFields = 'number,state,autoMergeRequest,title,author,headRefName,headRefOid,mergeable,mergeStateStatus,statusCheckRollup,isDraft,labels,comments,reviews'
$issueNodeFields = 'number title lastEditedAt author { login __typename } labels(first: 50) { nodes { name } } ' +
    'assignees(first: 10) { nodes { login } } comments(last: 20) { totalCount nodes { createdAt body } } ' +
    'subIssuesSummary { total completed } subIssues(first: 50) { nodes { number state } } issueDependenciesSummary { blockedBy blocking } ' +
    'closedByPullRequestsReferences(first: 10, includeClosedPrs: false) { nodes { number state } }'

# Labels that take an issue out of the queue. `in-progress` is handled separately.
$excludedIssueLabels = @('wontfix', 'duplicate', 'question', 'needs-human', 'on-hold')
# Labels that take a PR out of the queue until a human removes them.
$excludedPrLabels = @('needs-human', 'on-hold')
# Labels that park an item: an item blocked on a parked item waits until the label goes.
$parkedLabels = @('needs-human', 'on-hold')
# Deferral categories the skill allows. A deferral without one gets a short expiry.
$deferCategories = @('human', 'upstream', 'credentials', 'locked')

# Counts why the last survey skipped items, so an idle survey can say why nothing was actionable.
$surveyStats = [ordered]@{}

function Reset-SurveyStats {
    foreach ($key in 'issues', 'issue-wip', 'issue-deferred', 'issue-locked', 'issue-excluded', 'issue-parent', 'issue-blocked', 'issue-has-pr', 'issue-claimed',
        'prs', 'pr-deferred', 'pr-locked', 'pr-pending', 'pr-excluded', 'pr-draft') {
        $surveyStats[$key] = 0
    }
}

function Format-SurveyStats {
    $s = $surveyStats
    ('issues: {0} open, {1} deferred, {2} locked, {3} excluded by label/assignee/bot, {4} with open sub-issues, {5} blocked, {6} with open PR, {7} claimed, ' +
        '{14} held by the open-PR limit; PRs: {8} open, {9} deferred, {10} locked, {11} pending checks, {12} needs-human/on-hold, {13} draft') -f `
        $s['issues'], $s['issue-deferred'], $s['issue-locked'], $s['issue-excluded'], $s['issue-parent'], $s['issue-blocked'], $s['issue-has-pr'], $s['issue-claimed'],
        $s['prs'], $s['pr-deferred'], $s['pr-locked'], $s['pr-pending'], $s['pr-excluded'], $s['pr-draft'], $s['issue-wip']
}

function Invoke-GraphQl([string]$Query, [string[]]$Variables) {
    $owner, $name = $repoSlug -split '/', 2
    $json = gh api graphql -f "query=$Query" -f "owner=$owner" -f "name=$name" @Variables
    if ($LASTEXITCODE -ne 0) { throw 'gh api graphql failed.' }
    return ($json | ConvertFrom-Json).data.repository
}

function Get-OpenIssues {
    $query = 'query($owner: String!, $name: String!, $cursor: String) { repository(owner: $owner, name: $name) { ' +
        'issues(states: OPEN, first: 50, after: $cursor) { pageInfo { hasNextPage endCursor } nodes { ' + $issueNodeFields + ' } } } }'
    $issues = [Collections.Generic.List[object]]::new()
    $cursor = $null
    do {
        $variables = if ($cursor) { @('-f', "cursor=$cursor") } else { @() }
        $page = (Invoke-GraphQl $query $variables).issues
        foreach ($node in @($page.nodes)) { $issues.Add($node) }
        $cursor = $page.pageInfo.endCursor
    } while ($page.pageInfo.hasNextPage)
    return $issues
}

function Get-Issue([int]$Number) {
    $query = 'query($owner: String!, $name: String!, $number: Int!) { repository(owner: $owner, name: $name) { issue(number: $number) { ' +
        $issueNodeFields + ' } } }'
    return (Invoke-GraphQl $query @('-F', "number=$Number")).issue
}

function Test-HasLabel($Issue, [string[]]$Names) {
    @($Issue.labels.nodes | Where-Object { $_.name -in $Names }).Count -gt 0
}

# Parse once, locally. Only an explicit preference steers the queue so that
# instructions about how to do the work cannot accidentally select a topic.
function Get-FocusTerms([string]$Text) {
    $terms = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    if ($Text -match '^\s*(?:please\s+)?(?:prioriti[sz]e|prefer|focus on)\b((?:[^.!?;\r\n]|\.(?=\w))*)') {
        foreach ($token in [regex]::Matches($Matches[1], '#\d+|[\p{L}\p{N}]+')) {
            if ($token.Value -notin 'a','an','the','and','or','on','for','in','to','with','issue','issues','work','first') {
                $null = $terms.Add($token.Value)
            }
        }
    }
    return ,$terms
}
$focusTerms = Get-FocusTerms $InitialPrompt

function Get-FocusScore($Issue) {
    if ($focusTerms.Contains("#$($Issue.number)")) { return $focusTerms.Count }
    $words = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($token in [regex]::Matches("$($Issue.title) $($Issue.labels.nodes.name -join ' ')", '[\p{L}\p{N}]+')) {
        if ($focusTerms.Contains($token.Value)) { $null = $words.Add($token.Value) }
    }
    return $words.Count
}

# Lower sorts first. An issue without a priority label ranks as medium.
function Get-IssuePriority($Issue) {
    if (Test-HasLabel $Issue @('priority:critical')) { 0 }
    elseif (Test-HasLabel $Issue @('priority:high')) { 1 }
    elseif (Test-HasLabel $Issue @('priority:low')) { 3 }
    else { 2 }
}

# An open PR on an issue's `issue-<N>-*` branch owns that issue's work even when it delivers
# only part of it and does not close it, so the issue is worked under the PR's lock and
# returns to the queue when the PR ends.
function Test-HasOpenPr($Issue) {
    @($Issue.closedByPullRequestsReferences.nodes | Where-Object { $_.state -eq 'OPEN' }).Count -gt 0 -or
        @($script:lastPrs | Where-Object { "$($_.headRefName)" -like "issue-$($Issue.number)-*" }).Count -gt 0
}

# Local issue branches with commits that are not on origin/main, for open issues that have
# no open PR. A unit that could not push (for example because the lock service hung)
# leaves finished work here, and nothing else would publish it. A branch that ever had a
# PR is skipped: it was merged, split, or closed on purpose.
function Get-StrandedBranches([hashtable]$OpenIssues) {
    $byIssue = @{}
    foreach ($line in @(git -C $repo for-each-ref --format='%(refname:short) %(objectname)' 'refs/heads/issue-*' 2>$null)) {
        $branch, $sha = ([string]$line).Trim() -split ' ', 2
        if ($branch -notmatch '^issue-(\d+)-') { continue }
        $number = [int]$Matches[1]
        $issue = $OpenIssues[$number]
        if (-not $issue -or $byIssue.ContainsKey($number) -or (Test-HasOpenPr $issue)) { continue }
        # `git cherry` prefixes commits whose patch is already upstream with '-'.
        $unpublished = @(git -C $repo cherry origin/main $branch 2>$null | Where-Object { $_ -like '+*' }).Count
        if ($unpublished -eq 0) { continue }
        $prs = gh pr list --repo $repoSlug --state all --head $branch --json number --jq 'length'
        if ($LASTEXITCODE -ne 0 -or [int]$prs -gt 0) { continue }
        $byIssue[$number] = [pscustomobject]@{ Branch = $branch; Commits = $unpublished; Issue = $issue }
    }
    return $byIssue
}

function Get-StrandedFingerprint([string]$Branch, $Issue) {
    $sha = git -C $repo rev-parse --verify --quiet "refs/heads/$Branch"
    Get-Hash ('{0}|{1}' -f $sha, (Get-IssueFingerprint $Issue))
}

function New-Candidate([string]$Kind, [int]$Number, [int]$Rank, [string]$Fingerprint, [bool]$Light, [string]$Hint = '', [string]$Branch = '') {
    $lockKind = if ($Kind -eq 'pr') { 'pr' } else { 'issue' }
    $label = if ($Kind -eq 'pr') { "PR #$Number" } elseif ($Kind -eq 'stranded') { "stranded branch $Branch" } else { "issue #$Number" }
    [pscustomobject]@{
        Kind        = $Kind
        Number      = $Number
        LockName    = "$lockKind-$Number"
        Label       = $label
        Rank        = $Rank
        Fingerprint = $Fingerprint
        Light       = $Light
        Hint        = $Hint
        Branch      = $Branch
        Blocking    = 0
        Comments    = 0
    }
}

# Returns the latest completed push run of each workflow on main that failed. A newer
# run still in progress hides an older failure, because it may already carry the fix.
# A dispatched run of a push workflow counts as well: a fix outside the workflow's push
# path filter starts no push run, so an agent dispatches it on main to re-validate the
# fixed head. Workflows that never run on push (scheduled or manual jobs) stay out.
# Each event is a separate query, so comment-triggered and scheduled runs cannot push the
# push runs out of a shared --limit window.
function Get-MainRuns([string]$Event) {
    $runs = gh run list --repo $repoSlug --branch main --event $Event --limit 50 `
        --json databaseId,workflowName,status,conclusion,headSha,url,createdAt | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw "gh run list --event $Event failed." }
    @($runs)
}

function Get-MainFailures {
    $pushRuns = Get-MainRuns 'push'
    $pushWorkflows = @($pushRuns | ForEach-Object workflowName | Select-Object -Unique)
    $dispatchRuns = @(Get-MainRuns 'workflow_dispatch' | Where-Object workflowName -in $pushWorkflows)
    @(@($pushRuns) + $dispatchRuns |
        Group-Object workflowName | ForEach-Object { $_.Group | Sort-Object createdAt | Select-Object -Last 1 } |
        Where-Object { $_.status -eq 'completed' -and $_.conclusion -in 'failure', 'timed_out', 'startup_failure' } |
        Sort-Object workflowName)
}

function Get-MainFingerprint([object[]]$Failures) {
    if ($Failures.Count -eq 0) { return $null }
    Get-Hash (($Failures | ForEach-Object { '{0}={1}' -f $_.workflowName, $_.databaseId }) -join '|')
}

# A red main fails every PR for the same reason, so fixing it comes before PR repairs.
function Get-MainCandidate {
    $failures = @(Get-MainFailures)
    if ($failures.Count -eq 0) { return $null }
    $list = ($failures | ForEach-Object { "$($_.workflowName) run $($_.databaseId) at $($_.headSha.Substring(0, 10)) ($($_.url))" }) -join '; '
    [pscustomobject]@{
        Kind        = 'main'
        Number      = 0
        LockName    = 'main-ci'
        Label       = 'red main'
        Rank        = -1
        Fingerprint = Get-MainFingerprint $failures
        Light       = $false
        Hint        = "The latest push CI on main failed: $list."
        Branch      = ''
        Blocking    = 0
        Comments    = 0
    }
}

# `gh pr list` returns at most 100 status checks, comments and reviews per PR, while
# `gh pr view` returns them all. A truncated survey misses checks past the first 100, and
# its fingerprint never matches the full one that Select-Item reads after the claim, so
# the PR would be released as changed on every survey and never dispatched. Re-read a PR
# with `gh pr view` when any of those lists may be truncated.
function Test-PrListTruncated($Pr) {
    @($Pr.statusCheckRollup).Count -ge 100 -or @($Pr.comments).Count -ge 100 -or @($Pr.reviews).Count -ge 100
}

function Get-OpenPrs {
    $prs = gh pr list --repo $repoSlug --author '@me' --state open --limit 500 --json $prFields | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'gh pr list failed.' }
    foreach ($pr in @($prs)) {
        if (-not (Test-PrListTruncated $pr)) { $pr; continue }
        $full = gh pr view $pr.number --repo $repoSlug --json $prFields | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0) { throw "gh pr view $($pr.number) failed." }
        $full
    }
}

function Get-Candidates {
    $candidates = [Collections.Generic.List[object]]::new()

    $main = Get-MainCandidate
    if ($main) { $candidates.Add($main) }

    $prs = @(Get-OpenPrs)
    # An open search can still return a node that already merged.
    $prs = @($prs | Where-Object state -eq OPEN)
    $script:lastPrs = $prs
    $surveyStats['prs'] = $prs.Count
    $inFlight = 0
    $prActivity = if (@($prs).Count -gt 0) { Get-PrActivity } else { @{} }
    $ranked = foreach ($pr in $prs) {
        if ($pr.isDraft) { $surveyStats['pr-draft']++ }
        if (@($pr.labels | Where-Object { $_.name -in $excludedPrLabels }).Count -gt 0) { $surveyStats['pr-excluded']++; continue }
        $inFlight++
        $checks = @($pr.statusCheckRollup)
        $pending = @($checks | Where-Object { (Get-CheckState $_) -in 'PENDING', 'EXPECTED', 'QUEUED', 'IN_PROGRESS', 'WAITING', 'REQUESTED', '' })
        $failed = @($checks | Where-Object { (Get-CheckState $_) -in 'FAILURE', 'ERROR', 'TIMED_OUT', 'CANCELLED', 'ACTION_REQUIRED', 'STARTUP_FAILURE' })
        $conflicting = $pr.mergeable -eq 'CONFLICTING'
        $feedback = Test-HasNewFeedback $pr $prActivity[[int]$pr.number]
        # Running checks leave nothing to do yet, unless the PR conflicts or has new review
        # feedback: finishing open PRs beats starting new ones. The next survey picks it up.
        if ($pending.Count -gt 0 -and -not $conflicting -and -not $feedback) { $surveyStats['pr-pending']++; continue }
        $rank = if (-not $pr.isDraft -and $pr.mergeStateStatus -eq 'CLEAN' -and $failed.Count -eq 0 -and -not $feedback) { 0 }
        elseif ($conflicting) { 1 }
        elseif ($failed.Count -gt 0 -or $feedback) { 2 }
        else { 3 }
        $hint = if ($feedback -and $pending.Count -gt 0) {
            "PR #$($pr.number) has review feedback without a disposition while checks are still running. Handle the feedback now instead of waiting for the checks."
        }
        else { '' }
        # A green, clean PR usually needs only the merge gate or a disposition reply.
        New-Candidate 'pr' ([int]$pr.number) $rank (Get-PrFingerprint $pr) ($rank -eq 0) $hint |
            Add-Member -NotePropertyName ReviewFingerprint -NotePropertyValue (Get-PrFingerprint $pr -ReviewWait) -PassThru
    }
    foreach ($c in @($ranked | Sort-Object Rank, Number)) { $candidates.Add($c) }

    $issues = @(Get-OpenIssues)
    $surveyStats['issues'] = $issues.Count
    $openIssues = @{}
    foreach ($issue in $issues) { $openIssues[[int]$issue.number] = $issue }
    $script:lastIssues = $issues
    # Every open PR is another chance of a conflict, so finish existing work before
    # starting more once enough PRs are in flight.
    $atPrLimit = $MaxOpenPrs -gt 0 -and $inFlight -ge $MaxOpenPrs
    foreach ($snapshot in $script:recoveryItems) { $candidates.Add($snapshot) }
    $stranded = Get-StrandedBranches $openIssues
    foreach ($number in @($stranded.Keys | Sort-Object)) {
        $s = $stranded[$number]
        # A stranded branch waits under the same rules as its issue. The branch stays on
        # disk, and the issue's own candidate is skipped below while the branch exists.
        if (Test-HasLabel $s.Issue $excludedIssueLabels) { $surveyStats['issue-excluded']++; continue }
        if ($s.Issue.issueDependenciesSummary.blockedBy -gt 0) { $surveyStats['issue-blocked']++; continue }
        $hint = "Local branch $($s.Branch) holds $($s.Commits) commit(s) for issue #$number that are not on origin/main, and no PR exists for it. " +
            'Follow the stranded-branch procedure in the recovery guidance: publish the finished work as a PR, or record why it cannot ship.'
        $candidates.Add((New-Candidate 'stranded' $number 4 (Get-StrandedFingerprint $s.Branch $s.Issue) $false $hint $s.Branch))
    }

    $ranked = foreach ($issue in $issues) {
        $number = [int]$issue.number
        if ($stranded.ContainsKey($number)) { continue }
        $tracking = $issue.author.__typename -eq 'Bot' -or $issue.title -eq 'Dependency Dashboard'
        if ($tracking -or @($issue.assignees.nodes).Count -gt 0 -or (Test-HasLabel $issue $excludedIssueLabels)) { $surveyStats['issue-excluded']++; continue }
        # Work on an issue with an open closing PR happens on the PR.
        if (Test-HasOpenPr $issue) { $surveyStats['issue-has-pr']++; continue }
        # A blocked issue returns to the queue on its own when its blockers close.
        if ($issue.issueDependenciesSummary.blockedBy -gt 0) { $surveyStats['issue-blocked']++; continue }
        $children = $issue.subIssuesSummary
        $fingerprint = Get-IssueFingerprint $issue
        if ($children.total -gt $children.completed) {
            # Triage owns parked and blocked children.
            $surveyStats['issue-parent']++
            continue
        }
        if (Test-HasLabel $issue @('in-progress')) {
            # A claim with no open PR is stale unless a worker holds its lock; the acquire
            # in Select-Item skips it while one does.
            $surveyStats['issue-claimed']++
            $hint = "Issue #$number carries an in-progress claim, but it has no open PR and no lock holder. Look for its branch or worktree and publish that work; " +
                'otherwise remove the stale claim and implement the issue.'
            New-Candidate 'issue' $number 7 $fingerprint $false $hint
            continue
        }
        if ($children.total -gt 0) {
            $hint = "All $($children.total) native sub-issues of #$number are closed. Check the parent's remaining acceptance criteria against origin/main, " +
                'then close it with evidence or implement what is left.'
            New-Candidate 'issue' $number 5 $fingerprint $true $hint
            continue
        }
        if ($atPrLimit) { $surveyStats['issue-wip']++; continue }
        $candidate = New-Candidate 'issue' $number 6 $fingerprint $false
        $candidate.Blocking = [int]$issue.issueDependenciesSummary.blocking
        $candidate.Comments = [int]$issue.comments.totalCount
        $candidate
    }
    # Take the highest priority tier first, pipeline health first within a tier, since
    # every later PR pays for it. Then unblock the most other issues, then prefer less
    # discussion: such issues are usually smaller and clearer.
    $byFocus = @{ Expression = { if ($focusTerms.Count) { Get-FocusScore $openIssues[$_.Number] } }; Descending = $true }
    $ordered = $ranked | Sort-Object $byFocus, @{ Expression = { Get-IssuePriority $openIssues[$_.Number] } },
        @{ Expression = { -not (Test-HasLabel $openIssues[$_.Number] @('ci')) } },
        Rank, @{ Expression = 'Blocking'; Descending = $true }, Comments, Number
    foreach ($c in @($ordered)) { $candidates.Add($c) }

    # A deferral that named an open blocker promotes it: working the blocker is the only
    # way the blocked item moves. Red main still comes first.
    $promotedFirst = @($candidates | Where-Object { $_.Kind -ne 'main' -and $script:promoted.Contains($_.Number) })
    if ($promotedFirst.Count -eq 0) { return $candidates }
    foreach ($c in $promotedFirst) { $c.Hint = (("A previous unit deferred another item because #$($c.Number) blocks it. " +
                'Resolve this item so the blocked work can move.') + $(if ($c.Hint) { " $($c.Hint)" } else { '' })) }
    return @(@($candidates | Where-Object Kind -eq 'main') + $promotedFirst +
        @($candidates | Where-Object { $_.Kind -ne 'main' -and -not $script:promoted.Contains($_.Number) }))
}

function Get-CurrentFingerprint($Item, [switch]$ReviewWait) {
    try {
        switch ($Item.Kind) {
            'pr' {
                $pr = gh pr view $Item.Number --repo $repoSlug --json $prFields | ConvertFrom-Json
                if ($LASTEXITCODE -ne 0) { return $null }
                return Get-PrFingerprint $pr -ReviewWait:$ReviewWait
            }
            'stranded' { return Get-StrandedFingerprint $Item.Branch (Get-Issue $Item.Number) }
            # A main that turned green needs no deferral record.
            'main' { return Get-MainFingerprint @(Get-MainFailures) }
            default { return Get-IssueFingerprint (Get-Issue $Item.Number) }
        }
    }
    catch { return $null }
}

# Returns lock name -> fingerprint for every recorded deferral among the given items.
function Get-Deferrals([object[]]$Items) {
    $deferrals = @{}
    if ($Items.Count -eq 0) { return $deferrals }
    $r = Invoke-Locks @('deferred', '-LockName', (($Items | ForEach-Object LockName) -join ','))
    if ($r.ExitCode -ne 0) { throw "deferral lookup failed (exit $($r.ExitCode)): $($r.Output)" }
    foreach ($line in ($r.Output -split "`n")) {
        $name, $fingerprint = $line.Trim() -split '=', 2
        if ($fingerprint) { $deferrals[$name] = $fingerprint }
    }
    return $deferrals
}

# A recorded deferral is `<fingerprint>` followed by optional `|key=value` fields:
# `until=<unix seconds>` ends the deferral, `n=<count>` counts consecutive deferrals of
# the same fingerprint, `refs=<n>:<state>,...` records blocker states, and `run=<id>`
# names the workflow run a `waiting` item waits for, `wait=review` marks a review wait keyed
# on the narrower -ReviewWait fingerprint, and a final `reason=<text>` keeps the unit's
# result for the next unit. The Redis record outlives `until`, so a repeat deferral can
# still read the count.
function Split-Deferral([string]$Recorded) {
    $head, $reason = $Recorded -split '\|reason=', 2
    $fingerprint, $fields = $head -split '\|'
    $values = @{}
    foreach ($field in @($fields)) {
        $key, $value = $field -split '=', 2
        if ($key) { $values[$key] = $value }
    }
    $refs = $values['refs']
    $numbers = @(if ($refs) { $refs -split ',' | ForEach-Object { [int]($_ -split ':', 2)[0] } })
    [pscustomobject]@{
        Fingerprint = $fingerprint
        Refs        = $refs
        Numbers     = $numbers
        Until       = if ($values['until']) { [long]$values['until'] } else { [long]::MaxValue }
        Count       = if ($values['n']) { [int]$values['n'] } else { 1 }
        Run         = $values['run']
        Wait        = $values['wait']
        Reason      = $reason
    }
}

# Caches run id -> completed for one survey, so several items waiting on one run cost one call.
$runCompleted = @{}

# Arming auto-merge cancels the run a unit reported, and a later run of the same workflow on
# the same head supersedes it, so a wait follows the newest such run. A push changes the
# item's fingerprint, which ends the wait on its own.
function Test-RunCompleted([string]$RunId) {
    if (-not $runCompleted.ContainsKey($RunId)) {
        $run = gh run view $RunId --repo $repoSlug --json headSha,workflowDatabaseId 2>$null | ConvertFrom-Json
        $newest = if ($LASTEXITCODE -eq 0 -and $run) {
            gh run list --repo $repoSlug --commit $run.headSha --workflow $run.workflowDatabaseId --limit 1 --json status 2>$null | ConvertFrom-Json
        }
        # A run that cannot be read cannot be waited on; let the item return.
        $runCompleted[$RunId] = $LASTEXITCODE -ne 0 -or -not $newest -or @($newest)[0].status -eq 'completed'
    }
    return $runCompleted[$RunId]
}

# A unit result that waits only for a reviewer's verdict on the current head. The skill's
# result grammar gives this state one form.
function Test-ReviewWait([string]$Result) {
    $Result -match '^waiting #\d+: review$'
}

function Test-Deferred($Item, [hashtable]$Deferrals, $States) {
    if (-not $Item.Fingerprint -or -not $Deferrals[$Item.LockName]) { return $false }
    $deferral = Split-Deferral $Deferrals[$Item.LockName]
    $current = if ($deferral.Wait -eq 'review') { $Item.ReviewFingerprint } else { $Item.Fingerprint }
    if ($deferral.Fingerprint -ne $current) { return $false }
    # A waiting item returns when its run completes, or when the deferral expires.
    if ($deferral.Run -and (Test-RunCompleted $deferral.Run)) { return $false }
    # Without fresh blocker states, fall back to the item's own fingerprint.
    $refsKnown = $deferral.Refs -and $null -ne $States
    if ($refsKnown -and (Format-References $deferral.Numbers $States) -ne $deferral.Refs) { return $false }
    # A parked blocker is not worked by any unit, so the expiry would only buy a repeat
    # deferral. The item returns when the blocker closes or loses its parking label.
    if ($refsKnown -and $deferral.Refs -match ':PARKED(,|$)') { return $true }
    return [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() -lt $deferral.Until
}

# Returns the claimed item, $null when nothing is actionable, or throws when the lock
# service fails mid-survey.
function Select-Item {
    Reset-SurveyStats
    $runCompleted.Clear()
    $candidates = @(Get-Candidates)
    $deferrals = Get-Deferrals $candidates
    $states = Get-ReferenceStates @($deferrals.Values | ForEach-Object { (Split-Deferral $_).Numbers })
    foreach ($item in $candidates) {
        if (Test-Deferred $item $deferrals $states) { $surveyStats["$($item.Kind)-deferred"]++; continue }
        $r = Invoke-Locks @('acquire', '-LockName', $item.LockName)
        if ($r.ExitCode -eq 3) { $surveyStats["$($item.Kind)-locked"]++; continue }
        if ($r.ExitCode -ne 0) { throw "lock acquire for $($item.LockName) failed (exit $($r.ExitCode)): $($r.Output)" }
        $current = if ($item.Kind -eq 'pr') { Get-CurrentFingerprint $item }
        if ($item.Kind -eq 'pr' -and $current -ne $item.Fingerprint) {
            $release = Invoke-Locks @('release', '-LockName', $item.LockName)
            if ($release.ExitCode -ne 0) { throw "Could not release stale claim $($item.LockName): $($release.Output)" }
            if (-not $current) { throw "Could not refresh PR #$($item.Number) after claiming it." }
            continue
        }
        $null = $script:promoted.Remove($item.Number)
        # A deferral reason describes the state it was recorded in; a changed item gets none.
        $previous = Split-Deferral $deferrals[$item.LockName]
        if ($previous.Reason -and $previous.Fingerprint -in $item.Fingerprint, $item.ReviewFingerprint) {
            $item | Add-Member -NotePropertyName PreviousReason -NotePropertyValue $previous.Reason -Force
        }
        return $item
    }
    return $null
}

# `deferred #N [category]: reason`. A deferral without an allowed category names no
# blocker that an agent cannot remove, so the item comes back soon.
function Get-DeferCategory([string]$Result) {
    if ($Result -match '^deferred\s+(#\d+|main)\s*\[([a-z-]+)\]') { $Matches[2] } else { '' }
}

# Records what a unit's result means for its item. A deferral (deferred, failed, waiting,
# or no result) keeps an unchanged item out of the queue and keeps the reason for the next
# unit. Any other result is progress, which makes the record and its reason stale: drop it.
function Save-UnitOutcome($Item, [string]$Result) {
    if ($Item.Kind -in 'triage', 'discovery') { return }
    if ($Result -and $Result -notmatch '^(deferred|failed|waiting)\b') {
        if ($Item.Kind -ne 'recovery') {
            $null = Invoke-Locks @('undefer', '-LockName', $Item.LockName)
            return
        }
        # A published branch snapshot is acknowledged by its local ref instead.
        if ($Item.Branch) { return }
    }
    $uncategorized = $Result -match '^deferred\b' -and (Get-DeferCategory $Result) -notin $deferCategories
    $waitRun = if ($Result -match '^waiting\b' -and $Result -match '\brun\s+(\d{6,})') { $Matches[1] } else { '' }
    $reviewWait = $Item.Kind -eq 'pr' -and (Test-ReviewWait $Result)
    $fingerprint = if ($Item.Kind -eq 'recovery') { $Item.Fingerprint } else { Get-CurrentFingerprint $Item -ReviewWait:$reviewWait }
    if (-not $fingerprint) { return }
    # Each repeat deferral of an unchanged item doubles its expiry. A crash says nothing
    # about the item, so it neither counts nor waits long. A wait ends when its run
    # completes, so it neither counts nor needs a short expiry.
    $previous = try { (Get-Deferrals @($Item))[$Item.LockName] } catch { $null }
    $previous = if ($previous) { Split-Deferral $previous } else { $null }
    $count = if ($previous -and $previous.Fingerprint -eq $fingerprint) { $previous.Count } else { 0 }
    if ($Result -and -not $waitRun) { $count++ }
    $seconds = if (-not $Result -or $uncategorized) { [Math]::Min($DeferSeconds, 3600) }
    elseif ($waitRun) { $MaxDeferSeconds }
    else { [Math]::Min([double]$MaxDeferSeconds, $DeferSeconds * [Math]::Pow(2, [Math]::Min($count - 1, 20))) }
    $until = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + [long]$seconds
    $record = '{0}|until={1}|n={2}' -f $fingerprint, $until, [Math]::Max($count, 1)
    if ($waitRun) { $record += "|run=$waitRun" }
    if ($reviewWait) { $record += '|wait=review' }
    $refs = if ($Item.Kind -ne 'recovery') { Get-ReasonReferences $Result $Item.Number } else { @() }
    if ($refs.Count -gt 0) {
        $refStates = Get-ReferenceStates $refs
        if ($refStates) {
            $record += '|refs=' + (Format-References $refs $refStates)
            # Work the open blockers next. Parked ones wait for a person.
            foreach ($n in $refs) { if ($refStates[$n] -eq 'OPEN') { $null = $script:promoted.Add($n) } }
        }
    }
    # A crash says nothing about the item, so an unchanged item keeps the earlier reason.
    $reason = if ($Result) { ($Result -replace '\s+', ' ' -replace '"', "'").Trim() } elseif ($count -gt 0) { $previous.Reason }
    if ($reason) {
        # The record is one line of plain text in Redis; keep the reason on one line and bounded.
        if ($reason.Length -gt 400) { $reason = $reason.Substring(0, 397) + '...' }
        $record += "|reason=$reason"
    }
    # The record outlives `until` so the next deferral can read the count.
    $ttl = [Math]::Min(604800, [long]$seconds + $MaxDeferSeconds)
    $null = Invoke-Locks @('defer', '-LockName', $Item.LockName, '-Fingerprint', $record, '-DeferSeconds', $ttl)
    if ($waitRun) { Write-Host "issue-pr-loop: $($Item.Label) waits for run $waitRun" }
    elseif ($uncategorized) { Write-Host "issue-pr-loop: $($Item.Label) deferred without an allowed category ($($deferCategories -join '|')); next look in 1 h" }
    elseif ($Result) { Write-Host ('issue-pr-loop: {0} deferred {1} time(s) unchanged; next look in {2:N1} h' -f $Item.Label, $count, ($seconds / 3600)) }
}

# Builds a triage unit: open issues and parked PRs that no unit audited in -AuditDays,
# parked and blocked items first because nothing else looks at them.
function Select-FreeAuditItems($Due) {
    if (-not $Due) { return }
    $names = @($Due | ForEach-Object { "$($_.Kind)-$($_.Number)" })
    $busy = Invoke-Locks @('held', '-LockName', ($names -join ','))
    if ($busy.ExitCode -ne 0) { throw 'Cannot inspect triage ownership' }
    $held = [Collections.Generic.HashSet[string]]::new([string[]]($busy.Output -split '\r?\n'))
    $Due | Where-Object { -not $held.Contains("$($_.Kind)-$($_.Number)") } | Select-Object -First $TriageBatch
}

function Get-TriageItem {
    if ($null -eq $script:lastIssues -and -not $script:lastPrs) { return $null }
    $prs = @($script:lastPrs | Where-Object { @($_.labels | Where-Object { $_.name -in $parkedLabels }).Count -gt 0 })
    $pool = @(
        foreach ($issue in $script:lastIssues) {
            if ($issue.author.__typename -eq 'Bot' -or $issue.title -eq 'Dependency Dashboard') { continue }
            $order = if (Test-HasLabel $issue $parkedLabels) { 0 }
            elseif ($issue.issueDependenciesSummary.blockedBy -gt 0 -or $issue.subIssuesSummary.total -gt $issue.subIssuesSummary.completed) { 1 }
            elseif (Test-HasLabel $issue @('in-progress')) { 2 }
            else { 3 }
            [pscustomobject]@{ Number = [int]$issue.number; Kind = 'issue'; Order = $order
                LockName = "audit-$($issue.number)"; Fingerprint = Get-IssueFingerprint $issue; Count = 0 }
        }
        foreach ($pr in $prs) { [pscustomobject]@{ Number = [int]$pr.number; Kind = 'pr'; Order = 0
                LockName = "audit-$($pr.number)"; Fingerprint = Get-PrFingerprint $pr -ReviewWait; Count = 0 } }
    )
    if ($pool.Count -eq 0) { return $null }
    $audited = Get-Deferrals $pool
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $due = @($pool | Where-Object {
            $previous = Split-Deferral $audited[$_.LockName]
            if ($previous.Fingerprint -ne $_.Fingerprint) { return $true }
            $_.Count = $previous.Count
            return $now -ge $previous.Until
        } | Sort-Object Order, Number)
    $due = @(Select-FreeAuditItems $due)
    if ($due.Count -eq 0) { return $null }
    $r = Invoke-Locks @('acquire', '-LockName', 'triage')
    if ($r.ExitCode -ne 0) { return $null }
    [pscustomobject]@{
        Kind        = 'triage'
        Number      = 0
        LockName    = 'triage'
        Label       = "triage of $($due.Count) item(s)"
        Rank        = 8
        Fingerprint = $null
        Light       = $true
        Items       = $due
        Queueable   = Get-QueueableCount
    }
}

function Save-TriageAudits($Items, [string]$Result) {
    # Only a complete, unambiguous partition of the assignment can advance audits.
    $done = @()
    $skipped = @()
    if ($Result -match '; audited (?<done>none|#\d+(?: #\d+)*); skipped (?<skip>none|#\d+(?: #\d+)*)$') {
        $ids = @([regex]::Matches("$($Matches.done) $($Matches.skip)", '\d+') | ForEach-Object Value)
        if (($ids | Sort-Object) -join ',' -eq (($Items.Number | ForEach-Object { "$_" } | Sort-Object) -join ',')) {
            $done = @([regex]::Matches($Matches.done, '\d+') | ForEach-Object Value)
            $skipped = @([regex]::Matches($Matches.skip, '\d+') | ForEach-Object Value)
        }
    }
    $script:auditCount = $done.Count
    foreach ($audited in $Items) {
        # A unit skips an item whose lock another worker holds. Leaving its record alone
        # keeps it due, and Select-FreeAuditItems offers it again once the lock is released.
        if ([string]$audited.Number -in $skipped) { continue }
        if ([string]$audited.Number -notin $done) {
            # Inspection was unconfirmed. Retry briefly without advancing the audit interval.
            $until = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + 300
            $record = "$($audited.Fingerprint)|until=$until|n=$($audited.Count)"
            $saved = Invoke-Locks @('defer', '-LockName', $audited.LockName, '-Fingerprint', $record, '-DeferSeconds', 86400)
            if ($saved.ExitCode -ne 0) { throw "Could not record contention on #$($audited.Number)." }
            continue
        }
        if (($Result -split '; audited ')[0] -match "#$($audited.Number)\b") {
            $fingerprint = Get-CurrentFingerprint $audited -ReviewWait
            if (-not $fingerprint) { continue }
            if ($fingerprint -ne $audited.Fingerprint) { $audited.Count = 0; $audited.Fingerprint = $fingerprint }
        }
        $count = $audited.Count + 1
        $seconds = if ($audited.Order -eq 0) {
            [long][Math]::Min(604800, $ParkedAuditHours * 3600 * [Math]::Pow(2, [Math]::Min($count - 1, 8)))
        } else { $AuditDays * 86400 }
        $until = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + $seconds
        $record = "$($audited.Fingerprint)|until=$until|n=$count"
        $saved = Invoke-Locks @('defer', '-LockName', $audited.LockName, '-Fingerprint', $record, '-DeferSeconds', ($seconds + 86400))
        if ($saved.ExitCode -ne 0) { throw "Could not record audit of #$($audited.Number)." }
    }
}

# Issues that a unit can claim now: not parked, claimed, blocked, or already on a PR.
function Get-QueueableCount {
    @($script:lastIssues | Where-Object {
            -not (Test-HasLabel $_ ($excludedIssueLabels + 'in-progress')) -and $_.issueDependenciesSummary.blockedBy -eq 0 -and -not (Test-HasOpenPr $_)
        }).Count
}

# Builds a discovery unit, which files new claimable issues, when the last one ran more
# than -DiscoveryHours ago. The `discovery-ran` record spaces them out across workers.
function Get-DiscoveryItem {
    if ($DiscoveryHours -eq 0 -or -not $script:lastIssues) { return $null }
    $r = Invoke-Locks @('deferred', '-LockName', 'discovery-ran')
    if ($r.ExitCode -ne 0 -or ([string]$r.Output).Trim()) { return $null }
    $r = Invoke-Locks @('acquire', '-LockName', 'discovery')
    if ($r.ExitCode -ne 0) { return $null }
    [pscustomobject]@{
        Kind        = 'discovery'
        Number      = 0
        LockName    = 'discovery'
        Label       = 'discovery'
        Rank        = 9
        Fingerprint = $null
        Light       = $false
        Queueable   = Get-QueueableCount
    }
}

# Lists the items that only a person can move, so an idle loop says what it waits for.
function Write-HumanDigest {
    $issues = @($script:lastIssues | Where-Object { Test-HasLabel $_ @('needs-human', 'question') } | ForEach-Object { "#$($_.number)" })
    $prs = @(gh pr list --repo $repoSlug --state open --label needs-human --json number --jq '.[].number' 2>$null | ForEach-Object { "PR #$_" })
    $all = @($issues + $prs)
    if ($all.Count -gt 0) { Write-Host "issue-pr-loop: waiting on a person: $($all -join ', ')" }
}

# A preserved worktree with new source may hold unpublished work worth recovering.
function Get-RecoveryItems {
    $pending = Join-Path $commonDir 'issue-pr-loop.recovery'
    if (Test-Path -LiteralPath $pending) {
        foreach ($line in Get-Content -LiteralPath $pending) {
            $id = Get-Hash $line
            $item = New-Candidate 'recovery' 0 4 $id $false $line
            $item.LockName = "recovery-$id"
            $item.Label = 'preserved worktree'
            $item
        }
    }
    $refs = git -C $repo for-each-ref --format='%(objectname) %(refname)' 'refs/heads/retained-worktrees/*-wip-*' refs/loop-reviewed
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect retained work' }
    $reviewed = @{}
    foreach ($line in $refs) {
        if ($line -match '^(\w+) refs/loop-reviewed/') { $reviewed[$Matches[1]] = $true }
    }
    foreach ($line in $refs) {
        $oid, $branch = $line -split ' ', 2
        if ($reviewed[$oid]) { continue }
        $branch = $branch -replace '^refs/heads/', ''
        $item = New-Candidate 'recovery' 0 4 $oid $false '' $branch
        $item.LockName = "recovery-$oid"
        $item.Label = "recover $branch"
        $item
    }
}

# The OS closes this checkout-wide handle on process exit. Item locks stay independent.
function Invoke-LoopMaintenance($Directory, $Sweep, $Log, $Slug) {
    $marker = Join-Path $Directory 'issue-pr-loop.maintenance'
    try { $handle = [IO.File]::Open($marker, 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] { return }
    try {
        if ($handle.Length -and [IO.File]::GetLastWriteTimeUtc($marker) -gt [datetime]::UtcNow.AddMinutes(-15)) { return }
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $output = @(& pwsh -NoProfile -WorkingDirectory (Split-Path (Split-Path $Sweep)) -File $Sweep 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
        $output | Set-Content -LiteralPath $Log
        $ok = $code -eq 0 -and [bool]($output -match '^sweep: removed .*worktree')
        if ($ok) {
            # Publish only complete scans. Keep the previous handoff if the scan fails.
            $pending = Join-Path $Directory 'issue-pr-loop.recovery'
            $dirty = [string[]]@($output -match '^Preserving (dirty )?worktree .*\((new source|uncommitted work)')
            [IO.File]::WriteAllLines("$pending.tmp", $dirty)
            [IO.File]::Move("$pending.tmp", $pending, $true)
        }
        $handle.WriteByte(1)
        try { @{repo=$Slug; sweepSeconds=$watch.Elapsed.TotalSeconds; endedAt=[datetime]::UtcNow; success=$ok; log=$Log} |
            ConvertTo-Json -Compress | Add-Content -LiteralPath (Join-Path (Split-Path $Log) 'maintenance.jsonl') }
        catch { Write-Warning "Maintenance reporting failed: $_" }
        if (-not $ok) { Write-Warning "Incomplete sweep, see $Log" }
    } finally { $handle.Dispose() }
}

function Get-Prompt($Item) {
    $head = "Read $skill and follow the issue-pr-loop skill in single-unit mode for an assigned item."
    $references = [IO.Path]::Combine((Split-Path $skill), 'references')
    if ($Item.Kind -eq 'triage') {
        $head = "Single assigned unit. Read $references/queue-units.md (Triage), $references/repository.md and $skill section Isolation and ownership."
    } elseif ($Item.Kind -eq 'pr' -and ($Item.Light -or $Item.Rank -eq 3)) {
        $head = "Single assigned PR. Read $skill sections Single-unit mode, Rework budget and Isolation and ownership, and $references/repository.md for review and merge policy. Inspect via pwsh scripts/Read-PrFeedback.ps1 -Pr $($Item.Number). Load the full skill for implementation or conflict work."
    }
    if (-not [string]::IsNullOrWhiteSpace($InitialPrompt)) {
        $head += "`nRun guidance for this assigned unit:`n$InitialPrompt`nKeep the driver's assignment, lock and result instructions.`n"
    }
    # An earlier deferral reason lets this unit start from the blocker it named.
    if ($Item.PSObject.Properties['PreviousReason'] -and $Item.PreviousReason) {
        $head += " An earlier unit deferred this item with the reason: `"$($Item.PreviousReason)`". Check whether that blocker still holds, and try every route in Resolve, do not defer before you defer it again."
    }
    switch ($Item.Kind) {
        'pr' {
            $hint = if ($Item.Hint) { " $($Item.Hint)" } else { '' }
            return "$head The loop driver already surveyed the queue, and it holds lock pr-$($Item.Number) for you through `$env:$ownerVariable. Skip the sweep, the survey and the acquire.$hint Start from PR #$($Item.Number). Include the reason in RESULT: pushed fixes to #$($Item.Number): <reason>. Append (armed) after a run ID when you armed auto-merge. Act on linked items under their own locks when the skill allows it. Release every lock and print the RESULT line."
        }
        'discovery' {
            return "$head This is a discovery unit. The loop driver holds lock discovery for you through `$env:$ownerVariable. Skip the sweep and the survey. Nothing is actionable and every open item was audited recently, so follow the discovery procedure in the skill. The queue has $($Item.Queueable) issue(s) that a unit can claim now. Release every lock and print the RESULT line."
        }
        'triage' {
            $list = ($Item.Items | ForEach-Object { if ($_.Kind -eq 'pr') { "PR #$($_.Number)" } else { "#$($_.Number)" } }) -join ', '
            return "$head This is a triage unit. The loop driver holds lock triage for you through `$env:$ownerVariable. Skip the sweep and the survey. Follow the triage procedure in the skill for these items: $list. The queue has $($Item.Queueable) issue(s) that a unit can claim now. Release only the item locks you acquired. The driver releases triage after recording progress. Print RESULT: triaged: <summary>; audited #12 #15; skipped #18 with every assigned ID exactly once. Use none for an empty group."
        }
        'issue' {
            $hint = if ($Item.Hint) { " $($Item.Hint)" } else { '' }
            return "$head The loop driver already surveyed the queue, and it holds lock issue-$($Item.Number) for you through `$env:$ownerVariable. Skip the sweep, the survey and the acquire.$hint Re-check and claim issue #$($Item.Number). Before branching, inspect closing PRs and search the open issues for ones that overlap it or touch similar functionality. Bundle those into the same PR as Related issues in the skill describes: claim each under its own lock and validate every included issue together. Release every lock and print the RESULT line."
        }
        'stranded' {
            return "$head The loop driver already surveyed the queue, and it holds lock issue-$($Item.Number) for you through `$env:$ownerVariable. Skip the sweep, the survey and the acquire. $($Item.Hint) Release the lock and print the RESULT line."
        }
        'main' {
            return "$head The loop driver already surveyed the queue, and it holds lock main-ci for you through `$env:$ownerVariable. Skip the sweep and the survey. $($Item.Hint) Follow the red-main procedure in the skill, release every lock, and print the RESULT line."
        }
        default {
            return "$head The driver holds $($Item.LockName). Skip the sweep and survey. Follow the recovery procedure for $($Item.Branch) $($Item.Hint) under the original item lock. Verify the source against the current checkout and main first. Report queue-empty only after confirming no work remains."
        }
    }
}

# Runs one agent unit and returns its exit code and final answer text.
function Invoke-Agent([string]$Prompt, [string]$Effort, [string]$Log) {
    $usage = @{}
    $finalText = $null
    if ($selected -eq 'codex') {
        $effortArgs = if ($Effort) { @('-c', "model_reasoning_effort=$Effort") } else { @() }
        codex exec --json --dangerously-bypass-approvals-and-sandbox @effortArgs -C $repo -o $Log $Prompt |
            ForEach-Object {
                try { $eventData = $_ | ConvertFrom-Json }
                catch { Write-Host $_; return }
                if ($eventData.type -eq 'turn.completed') { $usage.Value = $eventData.usage }
                elseif ($eventData.type -eq 'item.completed') { Write-Host "  $($eventData.item.type) $($eventData.item.status)" }
                elseif ($eventData.type -in 'error','turn.failed') { Write-Warning $_ }
            }
        $exitCode = $LASTEXITCODE
        if (Test-Path -LiteralPath $Log) { $finalText = Get-Content -LiteralPath $Log -Raw }
    }
    else {
        $effortArgs = if ($Effort) { @('--effort', $Effort) } else { @() }
        Push-Location $repo
        try {
            # The empty pipe closes stdin; otherwise claude waits 3 s for piped input.
            $finalText = @() | claude -p $Prompt --dangerously-skip-permissions @effortArgs --output-format stream-json --verbose 2>&1 |
                ForEach-Object { Write-ClaudeEvent -Line "$_" -Log $Log -Usage $usage }
            $exitCode = $LASTEXITCODE
        }
        finally { Pop-Location }
    }
    return [pscustomobject]@{ ExitCode = $exitCode; Text = ($finalText -join "`n"); Usage = $usage.Value }
}

function Wait-Backoff([string]$Reason) {
    $seconds = [Math]::Max(60, [Math]::Min($IdleSeconds, 300))
    Write-Host "issue-pr-loop: $Reason; retrying in $seconds s"
    Start-Sleep -Seconds $seconds
}

# Codex leaks a full marketplace clone into .staging on every failed auto-upgrade
# (openai/codex#38770), and every `codex exec` unit can start one. An upgrade times out
# after 30 s, so a directory older than -MinutesOld belongs to no running upgrade. Git
# marks pack files read-only, which blocks Remove-Item on Windows until it is cleared.
function Remove-CodexMarketplaceStaging([int]$MinutesOld = 10) {
    $codexHome = if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path $HOME '.codex' }
    $staging = Join-Path $codexHome '.tmp/marketplaces/.staging'
    if (-not (Test-Path -LiteralPath $staging)) { return }
    $cutoff = (Get-Date).AddMinutes(-$MinutesOld)
    $stale = @(Get-ChildItem -LiteralPath $staging -Directory -Filter 'marketplace-upgrade-*' -Force -ErrorAction SilentlyContinue |
        Where-Object LastWriteTime -lt $cutoff)
    $removed = 0
    foreach ($dir in $stale) {
        try {
            Get-ChildItem -LiteralPath $dir.FullName -Recurse -File -Force -ErrorAction SilentlyContinue |
                Where-Object IsReadOnly |
                ForEach-Object { $_.IsReadOnly = $false }
            Remove-Item -LiteralPath $dir.FullName -Recurse -Force -ErrorAction Stop
            $removed++
        }
        catch { Write-Host "issue-pr-loop: could not remove $($dir.FullName): $($_.Exception.Message)" }
    }
    if ($removed -gt 0) { Write-Host "issue-pr-loop: removed $removed stale Codex marketplace staging dir(s)" }
}

# One JSON line per unit. The log directory is shared by every repository's loop, so each
# record names its repository.
function Write-UnitRecord([string]$RunId, $Item, [string]$Result, [string]$Category, [int]$ExitCode, [double]$Seconds) {
    $outcome = if ($Result -match '^([a-z-]+)') { $Matches[1] } else { 'no-result' }
    $assigned = $script:lastPrs | Where-Object number -eq $Item.Number | Select-Object -First 1
    $record = [ordered]@{
        deliveryPr = if ($Result -match '^(?:opened|merged|pushed fixes to) #(\d+)') { [int]$Matches[1] } elseif ($Item.Kind -eq 'pr') { $Item.Number }
        closingIssue = if ($Result -match 'closing #(\d+)') { [int]$Matches[1] }
        workflowRun = if ($Result -match '^waiting .*?run (\d+)') { $Matches[1] }
        surveyedHead = $assigned.headRefOid
        # Every review or comment from an automated reviewer is a round: Claude posts as
        # `github-actions`, Codex as `chatgpt-codex-connector` (`gh --json` drops `[bot]`).
        reviewRounds = if ($assigned) { @(@($assigned.reviews) + @($assigned.comments) | Where-Object { $_.author.login -in 'github-actions', 'chatgpt-codex-connector' }).Count }
        pushReason = if ($Result -match '^pushed fixes to #\d+: (.+)') { $Matches[1] }
        usage = $run.Usage
        audited = if ($Item.Kind -eq 'triage') { $script:auditCount }
        unconfirmed = if ($Item.Kind -eq 'triage') { $Item.Items.Count - $script:auditCount }
        runId    = $RunId
        repo     = $repoSlug
        agent    = $selected
        kind     = $Item.Kind
        number   = $Item.Number
        outcome  = $outcome
        category = $Category
        result   = $Result
        exitCode = $ExitCode
        seconds  = [Math]::Round($Seconds)
        endedAt  = (Get-Date).ToUniversalTime().ToString('o')
    }
    Write-LoopRecord $unitsFile $record
}

Write-Host "issue-pr-loop: agent=$selected repo=$repo"
Write-Host "issue-pr-loop: logs in $LogDirectory"
Write-Host "issue-pr-loop: run with -Stop (or touch $stopFile) to stop all running copies after their current unit"

# A nested `claude -p` refuses to start when it inherits CLAUDECODE from a parent session.
Remove-Item Env:CLAUDECODE -ErrorAction SilentlyContinue

$maintenance = $null
$units = 0
$sinceTriage = 0
# Item numbers that a deferral named as open blockers; the next survey ranks them first.
$script:promoted = [Collections.Generic.HashSet[int]]::new()
$script:lastIssues = $null
while (-not (Test-StopRequested $stopFile $startedUtc)) {
    if ($MaxUnits -gt 0 -and $units -ge $MaxUnits) { break }

    $clock = [Diagnostics.Stopwatch]::StartNew()
    $runId = '{0:yyyyMMdd-HHmmss}-{1}' -f (Get-Date), ([guid]::NewGuid().ToString('N').Substring(0, 8))
    $log = Join-Path $LogDirectory "$runId.log"
    Set-Item -Path "Env:$ownerVariable" -Value "issue-pr-loop-$runId"
    Remove-CodexMarketplaceStaging

    $ping = Invoke-Locks @('ping') -TimeoutSeconds 90
    if ($ping.ExitCode -ne 0) {
        Wait-Backoff "lock Redis unavailable (exit $($ping.ExitCode): $($ping.Output))"
        continue
    }

    if ($maintenance -and $maintenance.State -in 'Completed','Failed','Stopped') {
        Receive-Job $maintenance -Wait -AutoRemoveJob -ErrorAction Continue
        $maintenance = $null
    }
    if (-not $maintenance -and -not $DryRun) {
        $maintenance = Start-ThreadJob -ScriptBlock ${function:Invoke-LoopMaintenance} -ArgumentList $commonDir,$sweepScript,(Join-Path $LogDirectory "$runId.sweep.log"),$repoSlug
    }
    $preflight = $clock.Elapsed.TotalSeconds
    $clock.Restart()

    try {
        $script:recoveryItems = @(Get-RecoveryItems)
        # A periodic triage unit keeps issue state current while work is queued. It uses
        # the previous survey's issue list, which is at most one unit old.
        $item = if ($TriageEvery -gt 0 -and $sinceTriage -ge $TriageEvery) { Get-TriageItem } else { $null }
        if (-not $item) { $item = Select-Item }
        # Idle time goes to triage instead of sleep.
        if (-not $item) { $item = Get-TriageItem }
        # With every item audited, look for new work before sleeping.
        if (-not $item) { $item = Get-DiscoveryItem }
    }
    catch {
        Wait-Backoff "survey failed: $($_.Exception.Message)"
        continue
    }
    Write-LoopRecord (Join-Path $LogDirectory 'surveys.jsonl') @{runId=$runId; repo=$repoSlug; preflightSeconds=$preflight; surveySeconds=$clock.Elapsed.TotalSeconds; idle=(-not $item); endedAt=[datetime]::UtcNow}
    if (-not $item) {
        Write-Host "issue-pr-loop: nothing actionable ($(Format-SurveyStats))"
        Write-HumanDigest
        if ($IdleSeconds -gt 0) {
            Write-Host "issue-pr-loop: next survey in $IdleSeconds s"
            Start-Sleep -Seconds $IdleSeconds
        }
        continue
    }

    try {
        if ($DryRun) {
            Write-Host "issue-pr-loop: dry run would start $($item.Label) (light=$($item.Light))"
            Write-Host (Get-Prompt $item)
            break
        }

        $units++
        if ($item.Kind -in 'triage', 'discovery') { $sinceTriage = 0 } else { $sinceTriage++ }
        $effort = if ($item.Light) { $LightEffort } else { $HeavyEffort }
        Write-Host "issue-pr-loop: unit $units ($runId) $($item.Label)$(if ($effort) { " effort=$effort" })"
        $script:auditCount = 0
        $started = Get-Date
        $run = Invoke-Agent (Get-Prompt $item) $effort $log
        $agentSeconds = ((Get-Date) - $started).TotalSeconds
        $exitCode = $run.ExitCode
        $result = [regex]::Matches([string]$run.Text, '(?m)^\s*RESULT:\s*(.+)$') |
            Select-Object -Last 1 |
            ForEach-Object { $_.Groups[1].Value.Trim() }

        if ($item.Kind -eq 'recovery' -and $item.Branch -and $exitCode -eq 0 -and $result -match '^(queue-empty$|opened #\d+ closing #\d+|pushed fixes to #\d+\b)') {
            # Acknowledge the immutable snapshot locally without moving its backup.
            git -C $repo update-ref "refs/loop-reviewed/$($item.Fingerprint)" $item.Fingerprint
            if ($LASTEXITCODE -ne 0) { Write-Warning "Could not acknowledge $($item.Branch)" }
        }

        try {
            if ($item.Kind -eq 'triage' -and $exitCode -eq 0 -and $result -match '^triaged:') { Save-TriageAudits $item.Items $result }
        } catch { Write-Warning "Could not save triage progress: $_" }
    } finally {
        $status = Invoke-Locks @('status', '-LockName', $item.LockName)
        if ($status.Output -eq 'HELD-BY-ME') { $null = Invoke-Locks @('release', '-LockName', $item.LockName) }
    }
    # A discovery unit ran, whatever it found; the next one waits -DiscoveryHours. A crash
    # still waits an hour, so a broken unit cannot spin.
    if ($item.Kind -eq 'discovery') {
        $wait = if ($result) { $DiscoveryHours * 3600 } else { 3600 }
        $null = Invoke-Locks @('defer', '-LockName', 'discovery-ran', '-Fingerprint', [string][DateTimeOffset]::UtcNow.ToUnixTimeSeconds(), '-DeferSeconds', $wait)
    }

    $category = Get-DeferCategory $result
    Save-UnitOutcome $item $result

    Write-UnitRecord $runId $item $result $category $exitCode $agentSeconds

    if (-not $result) {
        # A crashed or misconfigured agent must not spin; back off before retrying.
        Write-Host "issue-pr-loop: unit $units ($runId) no RESULT line (agent exit $exitCode), see $log"
        Wait-Backoff 'agent ended without a result'
        continue
    }
    Write-Host "issue-pr-loop: unit $units ($runId) $result"
}

Remove-Item -Path "Env:$ownerVariable" -ErrorAction SilentlyContinue
if ($maintenance) { Receive-Job $maintenance -Wait -AutoRemoveJob -ErrorAction Continue }
Write-Host "issue-pr-loop: stopped after $units unit(s)"
