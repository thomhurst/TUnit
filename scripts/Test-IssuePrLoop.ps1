#!/usr/bin/env pwsh
# Exercise the loop survey and deferral fingerprints without GitHub, Redis, or an agent process.
$ErrorActionPreference = 'Stop'

$parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot 'Start-IssuePrLoop.ps1'), [ref]$null, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors -join "`n") }
foreach ($definition in $ast.EndBlock.Statements) {
    if ($definition -is [Management.Automation.Language.FunctionDefinitionAst]) {
        . ([scriptblock]::Create($definition.Extent.Text))
    }
}

# Exercise the real issue sort without a live survey or starting a worker.
& {
    function Get-MainCandidate { }
    function Get-OpenPrs { }
    function Get-StrandedBranches { @{} }
    function Get-IssueFingerprint { 'unchanged' }
    function Get-OpenIssues {
        foreach ($number in 1..5) {
            [pscustomobject]@{
                number = $number
                title = @('', 'General', 'Logging', 'Fix .NET unread count', 'Other', 'Blocked')[$number]
                labels = @{ nodes = @(if ($number -eq 2) { @{ name = 'accessibility' } }) }
                assignees = @{ nodes = @() }
                issueDependenciesSummary = @{ blockedBy = [int]($number -eq 5); blocking = 0 }
                subIssuesSummary = @{ total = 0; completed = 0 }
                closedByPullRequestsReferences = @{ nodes = @() }
                comments = @{ totalCount = 0 }
            }
        }
    }
    $surveyStats = @{}
    $script:promoted = [Collections.Generic.HashSet[int]]::new()
    $skill = Join-Path $PSScriptRoot 'SKILL.md'
    $InitialPrompt = "Prioritise .NET unread count, accessibility and #4 and #5.`nCheck logging."
    $focusTerms = Get-FocusTerms $InitialPrompt
    $guided = @(Get-Candidates)
    if (($guided.Number -join ',') -ne '4,3,2,1') { throw "Unexpected prompt order: $($guided.Number)" }
    foreach ($item in $guided[0,1] + @([pscustomobject]@{ Kind = 'triage'; Items = $guided })) {
        if (-not (Get-Prompt $item).Contains($InitialPrompt)) { throw "Missing guidance for $($item.Kind)" }
    }
    foreach ($text in '', 'Check logging.', 'Prefer networking') {
        $focusTerms = Get-FocusTerms $text
        if (((Get-Candidates).Number -join ',') -ne '1,2,3,4') { throw "Unexpected priority for '$text'" }
    }
}

function Assert-Equal($Actual, $Expected, [string]$Message) {
    if (($Actual | ConvertTo-Json -Compress -Depth 10) -ne ($Expected | ConvertTo-Json -Compress -Depth 10)) {
        throw "$Message. Expected '$Expected', got '$Actual'."
    }
}

function Get-MainCandidate { }
function Get-OpenIssues { }
function Get-StrandedBranches { @{} }
$script:activity = @{}
function Get-PrActivity { $script:activity }
function gh { $global:LASTEXITCODE = 0; ConvertTo-Json -InputObject $script:prs -Depth 20 }

$repoSlug = 'test/repo'
$prFields = ''
$excludedPrLabels = @('needs-human', 'on-hold')
$loopMarker = '<!-- issue-pr-loop -->'
$surveyStats = [ordered]@{}
$script:promoted = [Collections.Generic.HashSet[int]]::new()
$draft = [pscustomobject]@{
    number = 1; state = 'OPEN'; title = 'Draft awaiting review'; isDraft = $true
    headRefOid = 'head-sha'; mergeable = 'MERGEABLE'; mergeStateStatus = 'CLEAN'
    author = @{ login = 'author' }; labels = @(); reviews = @(); comments = @()
    statusCheckRollup = @(@{ name = 'claude-review'; conclusion = 'SUCCESS' })
}
$ready = $draft.PSObject.Copy()
$ready.number = 2
$ready.isDraft = $false
$ready.mergeStateStatus = 'CLEAN'
$script:prs = @($draft, $ready)
Reset-SurveyStats
$candidates = @(Get-Candidates)
Assert-Equal @($candidates.Number | Sort-Object) @(1, 2) 'Draft and ready PRs must both enter the queue'
Assert-Equal $surveyStats['pr-draft'] 1 'Draft count must describe open drafts'
Assert-Equal ($candidates | Where-Object Number -eq 1).Light $false 'A draft requires review processing, not a merge'

$draft.statusCheckRollup = @(@{ name = 'claude-review'; status = 'IN_PROGRESS' })
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number) @(2) 'A draft waiting only for checks must yield to other work'
$draft.mergeable = 'CONFLICTING'
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number | Sort-Object) @(1, 2) 'Conflicting drafts remain actionable during pending checks'
$draft.statusCheckRollup = @(@{ name = 'claude-review'; conclusion = 'FAILURE' })
$draft.mergeable = 'MERGEABLE'
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number | Sort-Object) @(1, 2) 'Failed draft checks must enter the repair queue'
foreach ($label in $excludedPrLabels) {
    $draft.labels = @(@{ name = $label })
    Reset-SurveyStats
    Assert-Equal @((Get-Candidates).Number) @(2) "Drafts labelled $label must stay parked"
}
$draft.labels = @()

# Review feedback without a disposition is actionable while checks still run.
$draft.statusCheckRollup = @(@{ name = 'claude-review'; status = 'IN_PROGRESS' })
$script:activity = @{ 1 = [pscustomobject]@{ HeadCommittedAt = '2026-10-24T10:00:00Z'; UnresolvedThreads = 1 } }
Reset-SurveyStats
$feedbackCandidate = @(Get-Candidates) | Where-Object Number -eq 1
Assert-Equal $feedbackCandidate.Rank 2 'An unresolved review thread must make a pending PR actionable'
Assert-Equal ($feedbackCandidate.Hint -like '*review feedback*') $true 'A pending PR with feedback must say why it was chosen'
$script:activity[1].UnresolvedThreads = 0
$draft.reviews = @(@{ author = @{ login = 'reviewer' }; state = 'CHANGES_REQUESTED'; submittedAt = '2026-10-24T11:00:00Z' })
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number | Sort-Object) @(1, 2) 'A changes-requested review after the last push is feedback'
$draft.reviews += @{ author = @{ login = 'author' }; state = 'COMMENTED'; submittedAt = '2026-10-24T11:30:00Z' }
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number) @(2) 'Feedback the loop already answered must not wake a pending PR'
$draft.reviews = @(@{ author = @{ login = 'reviewer' }; state = 'CHANGES_REQUESTED'; submittedAt = '2026-10-24T09:00:00Z' })
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number) @(2) 'Feedback older than the last push must not wake a pending PR'
$draft.reviews = @(@{ author = @{ login = 'reviewer' }; state = 'COMMENTED'; submittedAt = '2026-10-24T11:00:00Z' })
$draft.comments = @(@{ body = 'Review: no blocking issues found.'; createdAt = '2026-10-24T11:00:00Z' })
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number) @(2) 'Comments and comment-only reviews without open threads must not wake a pending PR'
$script:activity[2] = [pscustomobject]@{ HeadCommittedAt = '2026-10-24T10:00:00Z'; UnresolvedThreads = 2 }
Reset-SurveyStats
Assert-Equal (@(Get-Candidates) | Where-Object Number -eq 2).Light $false 'A green PR with open threads needs full effort, not the merge gate'
$script:activity = @{}
$draft.comments = @()
$draft.reviews = @()
$draft.statusCheckRollup = @(@{ name = 'claude-review'; conclusion = 'FAILURE' })

$before = Get-PrFingerprint $draft
$draft.isDraft = $false
Assert-Equal ((Get-PrFingerprint $draft) -ne $before) $true 'Marking ready must invalidate a deferral'
$draft.isDraft = $true
$request = [pscustomobject]@{
    id = 'request'; createdAt = '2026-10-24T12:00:00Z'
    body = "<!-- issue-pr-loop -->`n<!-- codex-review:head-sha -->`n@codex review"
    reactionGroups = @()
}
$draft.comments = @($request)
$before = Get-PrFingerprint $draft
$request.reactionGroups = @(@{ content = 'THUMBS_UP'; users = @{ totalCount = 1 } })
Assert-Equal ((Get-PrFingerprint $draft) -ne $before) $true 'Codex reaction verdicts must wake a waiting draft'
$before = Get-PrFingerprint $draft
$draft.comments += @{ body = '<!-- issue-pr-loop --> Disposition'; createdAt = '2026-10-24T13:00:00Z' }
Assert-Equal (Get-PrFingerprint $draft) $before 'Ordinary loop comments must not invalidate a deferral'
$draft.headRefOid = 'new-head'
$before = Get-PrFingerprint $draft
$request.reactionGroups = @(@{ content = 'EYES'; users = @{ totalCount = 1 } })
Assert-Equal (Get-PrFingerprint $draft) $before 'Reactions on an old-head request must not wake the new head'

function New-TestIssue([int]$Number, [string[]]$Labels, [int]$Comments = 0, [int]$Blocking = 0) {
    [pscustomobject]@{
        number = $Number; title = "Issue $Number"; lastEditedAt = $null; author = @{ login = 'author'; __typename = 'User' }
        labels = @{ nodes = @($Labels | ForEach-Object { @{ name = $_ } }) }; assignees = @{ nodes = @() }
        comments = @{ totalCount = $Comments; nodes = @() }; subIssuesSummary = @{ total = 0; completed = 0 }; subIssues = @{ nodes = @() }
        issueDependenciesSummary = @{ blockedBy = 0; blocking = $Blocking }; closedByPullRequestsReferences = @{ nodes = @() }
    }
}
$parkedLabels = @('needs-human', 'on-hold')
$excludedIssueLabels = @('wontfix', 'duplicate', 'question', 'needs-human', 'on-hold')
$script:prs = @()
$script:issues = @(
    New-TestIssue 10 @('priority:low') -Blocking 5
    New-TestIssue 11 @()
    New-TestIssue 12 @('priority:medium')
    New-TestIssue 13 @('priority:high') -Comments 9
    New-TestIssue 14 @('priority:high', 'ci') -Comments 20
    New-TestIssue 15 @('priority:critical') -Comments 30
    New-TestIssue 16 @('priority:low', 'in-progress')
)
function Get-OpenIssues { $script:issues }
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number) @(15, 14, 13, 11, 12, 10, 16) 'Issues must be taken by priority tier, ci first within a tier, unlabelled as medium'

# At the open-PR limit, existing PRs and claims still run but no new issue starts.
$MaxOpenPrs = 2
$parked = $draft.PSObject.Copy(); $parked.number = 3; $parked.labels = @(@{ name = 'on-hold' })
$script:prs = @($draft, $parked)
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number) @(1, 15, 14, 13, 11, 12, 10, 16) 'Parked PRs must not count toward the open-PR limit'
$script:prs = @($draft, $ready)
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number) @(2, 1, 16) 'At the open-PR limit only existing work may be queued'
Assert-Equal $surveyStats['issue-wip'] 6 'Issues held by the open-PR limit must be counted'
$MaxOpenPrs = 0
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Count) 9 'A zero open-PR limit must not hold issues'

# A child closing is no new evidence for its parent; a new child, or the last one closing, is.
$parent = New-TestIssue 40 @()
$parent.subIssuesSummary = @{ total = 2; completed = 0 }
$before = Get-IssueFingerprint $parent
$parent.subIssuesSummary = @{ total = 2; completed = 1 }
Assert-Equal (Get-IssueFingerprint $parent) $before 'A child closing must not make its parent due again'
$parent.subIssuesSummary = @{ total = 2; completed = 2 }
Assert-Equal ((Get-IssueFingerprint $parent) -ne $before) $true 'The last child closing must make its parent due again'
$before = Get-IssueFingerprint $parent
$parent.subIssuesSummary = @{ total = 3; completed = 2 }
Assert-Equal ((Get-IssueFingerprint $parent) -ne $before) $true 'A new child must make its parent due again'

# An open PR on an issue's branch owns that issue's work even when it does not close it.
$partial = $draft.PSObject.Copy(); $partial.number = 31
$partial | Add-Member -NotePropertyName headRefName -NotePropertyValue 'issue-30-partial'
$script:prs = @($partial)
$script:issues = @((New-TestIssue 30 @()), (New-TestIssue 32 @()))
Reset-SurveyStats
Assert-Equal @((Get-Candidates).Number) @(31, 32) 'An issue whose branch has an open PR must be worked under the PR lock'
Assert-Equal $surveyStats['issue-has-pr'] 1 'An issue on an open PR branch counts as having a PR'
$script:prs = @()

# Exercise a PR that changes between the list query and the Redis claim.
$loopMarker = '<!-- issue-pr-loop -->'
$surveyStats = @{}
$runCompleted = @{}
$script:promoted = [Collections.Generic.HashSet[int]]::new()
$script:lockCalls = @()
$script:item = New-Candidate 'pr' 7 2 'open' $false ''
function Get-Candidates { $script:item }
function Get-Deferrals { @{} }
function Get-ReferenceStates { @{} }
function Get-CurrentFingerprint { $script:fresh }
function Invoke-Locks($Arguments) {
    $script:lockCalls += $Arguments[0]
    @{ ExitCode = 0; Output = '' }
}
$script:fresh = 'merged'
if ($null -ne (Select-Item) -or ($script:lockCalls -join ',') -ne 'acquire,release') {
    throw 'A PR changed under its claim. Release it before dispatch.'
}
$script:fresh = 'open'
if ((Select-Item).Number -ne 7) { throw 'An unchanged PR must still dispatch.' }

# A deferral keeps its reason in its own record, so the next unit sees it only while the
# item is unchanged; any other result drops the record.
$script:item = New-Candidate 'issue' 50 6 'changed' $false
function Get-Deferrals { @{ 'issue-50' = 'old|until=1|n=1|reason=deferred #50 [human]: a | b' } }
Assert-Equal (Select-Item).PreviousReason $null 'A changed item must not receive a stale deferral reason'
$script:item = New-Candidate 'issue' 50 6 'old' $false
Assert-Equal (Select-Item).PreviousReason 'deferred #50 [human]: a | b' 'An unchanged item must receive its deferral reason'
function Get-Deferrals { @{} }
function Invoke-Locks($Arguments) {
    $script:lockCalls += , $Arguments
    @{ ExitCode = 0; Output = '' }
}
$DeferSeconds = 21600
$MaxDeferSeconds = 259200
$deferCategories = @('human', 'upstream', 'credentials', 'locked')
$script:fresh = 'fp'
$script:lockCalls = @()
Save-UnitOutcome $script:item "deferred #50 [human]: needs `"a`"`n decision"
$recorded = Split-Deferral $script:lockCalls[-1][4]
Assert-Equal @($script:lockCalls[-1][0], $recorded.Fingerprint, $recorded.Reason) @('defer', 'fp', "deferred #50 [human]: needs 'a' decision") 'A deferral records its reason with its fingerprint'
function Get-Deferrals { @{ 'issue-50' = 'fp|until=1|n=2|reason=deferred #50 [human]: earlier' } }
$script:lockCalls = @()
Save-UnitOutcome $script:item ''
Assert-Equal (Split-Deferral $script:lockCalls[-1][4]).Reason 'deferred #50 [human]: earlier' 'A crash says nothing about the item, so it keeps the earlier reason'
$script:fresh = 'moved'
Save-UnitOutcome $script:item ''
Assert-Equal (Split-Deferral $script:lockCalls[-1][4]).Reason $null 'A crash on a changed item must not carry a stale reason'
$script:fresh = 'fp'
function Get-Deferrals { @{} }
$script:lockCalls = @()
Save-UnitOutcome $script:item 'opened #60 closing #61'
Assert-Equal @($script:lockCalls | ForEach-Object { $_ -join ' ' }) @('undefer -LockName issue-50') 'Progress must drop the deferral and its reason'
Assert-Equal (Get-DeferCategory 'deferred #50 [human]: x') 'human' 'A deferral names its category'
$script:lockCalls = @()
Save-UnitOutcome (New-Candidate 'pr' 7 2 'open' $false) 'waiting #7: review'
Assert-Equal ((Split-Deferral $script:lockCalls[-1][4]).Wait) 'review' 'A review wait is keyed on the review fingerprint'
Assert-Equal (Test-ReviewWait 'waiting #7: review') $true 'A review wait must be recognised'
Assert-Equal (Test-ReviewWait 'waiting #7: Codex review of abc123 is running') $false 'A review wait has one result form'
Assert-Equal (Test-ReviewWait 'waiting #7: run 45983690868') $false 'A run wait is not a review wait'
$script:item = New-Candidate 'pr' 7 2 'open' $false ''
function Invoke-Locks($Arguments) {
    $script:lockCalls += $Arguments[0]
    @{ ExitCode = 0; Output = '' }
}

$pr = [pscustomobject]@{
    number = 7; state = 'OPEN'; headRefOid = 'head'; mergeable = 'MERGEABLE'
    mergeStateStatus = 'CLEAN'; autoMergeRequest = $null; isDraft = $false
    author = @{ login = 'author' }; statusCheckRollup = @(); labels = @(); comments = @(); reviews = @()
}
$open = Get-PrFingerprint $pr
$pr.state = 'MERGED'
if ($open -eq (Get-PrFingerprint $pr)) { throw 'Closing the PR must invalidate its assignment.' }
$pr.state = 'OPEN'
$pr.autoMergeRequest = @{ enabledAt = '2026-10-01' }
if ($open -eq (Get-PrFingerprint $pr)) { throw 'Arming auto-merge must invalidate its assignment.' }

$pr.statusCheckRollup = @([pscustomobject]@{ name = 'ci'; status = 'IN_PROGRESS' })
$review = Get-PrFingerprint $pr -ReviewWait
$pr.statusCheckRollup = @([pscustomobject]@{ name = 'ci'; conclusion = 'SUCCESS' })
if ($review -ne (Get-PrFingerprint $pr -ReviewWait)) { throw 'Passing checks must not wake a review wait.' }
$pr.statusCheckRollup[0].conclusion = 'FAILURE'
if ($review -eq (Get-PrFingerprint $pr -ReviewWait)) { throw 'A failed check must wake a review wait.' }

$ParkedAuditHours = 24
$AuditDays = 90
$script:records = @{}
function Invoke-Locks($Arguments) {
    $script:records[$Arguments[2]] = $Arguments
    @{ ExitCode = 0; Output = '' }
}
$entries = @(foreach ($id in 1..3) {
    [pscustomobject]@{ Number = $id; LockName = "audit-$id"; Fingerprint = 'same'; Count = 3; Order = [int]($id -eq 3) }
})
foreach ($suffix in 'skipped #2 (locked)', 'audited #1; skipped #2', 'audited #1 #1; skipped #3', 'audited #1 #2; skipped #99') {
    Save-TriageAudits $entries "triaged: no changes; $suffix"
    foreach ($entry in $entries) {
        if ((Split-Deferral $script:records[$entry.LockName][4]).Count -ne 3) { throw "Unconfirmed audit advanced for $suffix" }
    }
}
$script:records = @{}
Save-TriageAudits $entries 'triaged: no changes; audited #1 #3; skipped #2'
if ($script:records['audit-1'][-1] -ne 8 * 86400) { throw 'The weekly parked audit needs a day of retention beyond its due date.' }
if ($script:records.ContainsKey('audit-2')) { throw 'A lock-skipped item stays due until its lock is released.' }
if ($script:records['audit-3'][-1] -ne 91 * 86400) { throw 'A 90-day audit needs 91 days of retention.' }

$summary = [pscustomobject]@{ id = 'summary'; body = 'Review pending'; createdAt = '2026-12-01T00:00:00Z' }
$pr.comments = @($summary)
$script:item | Add-Member ReviewFingerprint (Get-PrFingerprint $pr -ReviewWait) -Force
$deferrals = @{ 'pr-7' = "$($script:item.ReviewFingerprint)|wait=review" }
if (-not (Test-Deferred $script:item $deferrals @{})) { throw 'The unchanged review wait must remain deferred.' }
$summary.body = 'Review complete'
$script:item.ReviewFingerprint = Get-PrFingerprint $pr -ReviewWait
if (Test-Deferred $script:item $deferrals @{}) { throw 'An edited reviewer verdict must wake the waiting PR.' }

# Changed evidence and expiry each independently make a parked audit eligible.
$pr.labels = @(@{ name = 'on-hold' })
$script:lastIssues = @()
$script:lastPrs = @($pr)
$parkedLabels = @('on-hold')
$TriageBatch = 1
$script:savedAudit = Get-PrFingerprint $pr -ReviewWait
$script:auditUntil = [DateTimeOffset]::UtcNow.AddDays(1).ToUnixTimeSeconds()
function Get-Deferrals { @{ 'audit-7' = "$($script:savedAudit)|until=$script:auditUntil|n=3" } }
function Get-QueueableCount { 0 }
function Invoke-Locks { @{ ExitCode = 0; Output = '' } }
if (Get-TriageItem) { throw 'An unchanged audit before expiry should stay parked.' }
$script:auditUntil = 1
if ((Get-TriageItem).Items[0].Count -ne 3) { throw 'An expired audit must retain its backoff count.' }
$script:auditUntil = [DateTimeOffset]::UtcNow.AddDays(1).ToUnixTimeSeconds()
$pr.headRefOid = 'revised'
$changed = Get-TriageItem
if ($null -eq $changed -or $changed.Items[0].Count -ne 0) { throw 'Changed evidence must restart the audit interval immediately.' }

$stopFile = New-TemporaryFile
try {
    $requestTime = $stopFile.LastWriteTimeUtc
    if (-not (Test-StopRequested $stopFile $requestTime.AddMinutes(-1))) { throw 'An active worker missed the stop request.' }
    if (Test-StopRequested $stopFile $requestTime.AddMinutes(1)) { throw 'A new worker consumed an old stop request.' }
    $stopFile.LastWriteTimeUtc = $requestTime.AddMinutes(-10)
    Request-LoopStop $stopFile
    if (-not (Test-StopRequested $stopFile $requestTime.AddMinutes(-5))) { throw 'Request-LoopStop must stop every running worker.' }
}
finally { Remove-Item -LiteralPath $stopFile }

if (((Get-ReasonReferences 'blocked by #12; run #45983690868' 7) -join ',') -ne '12') {
    throw 'Workflow run IDs must not become issue references.'
}

# Arming cancels the reported run, so a wait follows the newest run of the same workflow
# on the same head.
$script:runs = @{ 'view 111' = '{"headSha":"abc","workflowDatabaseId":9}'; 'list abc 9' = '[{"status":"in_progress"}]' }
function gh {
    $global:LASTEXITCODE = 0
    $key = if ($args[1] -eq 'view') { "view $($args[2])" } else { "list $($args[$args.IndexOf('--commit') + 1]) $($args[$args.IndexOf('--workflow') + 1])" }
    if (-not $script:runs.ContainsKey($key)) { $global:LASTEXITCODE = 1; return }
    $script:runs[$key]
}
$runCompleted = @{}
Assert-Equal (Test-RunCompleted '111') $false 'A wait on a cancelled run must follow the newest run for its head'
$script:runs['list abc 9'] = '[{"status":"completed"}]'
$runCompleted = @{}
Assert-Equal (Test-RunCompleted '111') $true 'A wait ends when the newest run for its head completes'
$runCompleted = @{}
Assert-Equal (Test-RunCompleted '404') $true 'A run that cannot be read cannot be waited on'

Write-Host 'Issue/PR loop survey and fingerprint tests passed.'

function Invoke-Locks($Arguments) { @{ ExitCode = 0; Output = $script:busy } }
$TriageBatch = 1
$pool = @(@{Kind='pr'; Number=1}, @{Kind='issue'; Number=2})
$script:busy = "pr-1`nissue-2"
Assert-Equal @(Select-FreeAuditItems $pool).Count 0 'No worker for a busy batch'
$script:busy = 'pr-1'
Assert-Equal (Select-FreeAuditItems $pool).Number 2 'Replace busy items before limiting the batch'

$repoSlug = 'test/repo'
# A live driver owns the file only for the duration of its scan. Simulate
# interruption before the success marker and then a second driver's arrival.
$fixture = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N')))
try {
    $unitsFile = Join-Path $fixture 'units.jsonl'
    $reportSlug = $repoSlug
    $since = [datetime]::MinValue
    $run = @{ Usage = @{ input_tokens = 30 } }
    $script:lastPrs = @()
    $issue = New-Candidate 'issue' 123 6 'abc' $false
    Write-UnitRecord 'a' $issue 'opened #50 closing #45' '' 0 24
    Write-UnitRecord 'b' $issue 'waiting #123: run 12345678' '' 0 11
    $rows = @(Get-LoopRecords $unitsFile)
    Assert-Equal $rows[0].number 123 'Keep the assignment separate from delivery'
    Assert-Equal $rows[0].deliveryPr 50 'Identify the delivered PR'
    Assert-Equal $rows[0].closingIssue 45 'Identify the actual child'
    Assert-Equal $rows[0].usage.input_tokens 30 'Preserve provider usage'
    Assert-Equal $rows[1].deliveryPr $null 'An issue waiting on a workflow is not a PR'
    $script:lastPrs = @([pscustomobject]@{ number = 77; headRefOid = 'h'
            reviews = @(@{ author = @{ login = 'chatgpt-codex-connector' } }, @{ author = @{ login = 'reviewer' } })
            comments = @(@{ author = @{ login = 'github-actions' } }, @{ author = @{ login = 'chatgpt-codex-connector' } }, @{ author = @{ login = 'author' } }) })
    Write-UnitRecord 'c' (New-Candidate 'pr' 77 2 'abc' $false) 'pushed fixes to #77: x' '' 0 5
    Assert-Equal @(Get-LoopRecords $unitsFile)[2].reviewRounds 3 'Review rounds count every automated reviewer'
    $scriptDir = New-Item -ItemType Directory -Path (Join-Path $fixture 'scripts')
    $sweep = Join-Path $scriptDir 'sweep.ps1'
    $log = Join-Path $fixture 'sweep.log'
    $notice = 'Preserving dirty worktree issue-1 : /fixture (uncommitted work)'
    Set-Content $sweep @("Write-Host '$notice'", 'Write-Host "sweep: removed 0 registered worktrees"')
    $failed = New-Item -ItemType Directory -Path (Join-Path $fixture 'failed')
    $broken = Join-Path $scriptDir 'broken.ps1'
    Set-Content $broken 'exit 1'
    Invoke-LoopMaintenance $failed $broken (Join-Path $failed 'first.log') 'test/repo' 3>$null
    Invoke-LoopMaintenance $failed $sweep (Join-Path $failed 'second.log') 'test/repo'
    Assert-Equal @(Get-Content (Join-Path $failed 'maintenance.jsonl')).Count 1 'A completed failure also consumes one maintenance interval'
    $active = [IO.File]::Open((Join-Path $fixture 'issue-pr-loop.maintenance'), 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        Invoke-LoopMaintenance $fixture $sweep $log 'test/repo'
        Assert-Equal (Test-Path $log) $false 'A concurrent driver must yield to ongoing maintenance'
    } finally { $active.Dispose() }
    $job = Start-ThreadJob -ScriptBlock ${function:Invoke-LoopMaintenance} -ArgumentList $fixture.FullName,$sweep,$log,'test/repo'
    Receive-Job $job -Wait -AutoRemoveJob
    Assert-Equal (Test-Path $log) $true 'A dropped handle permits immediate recovery'
    if (-not (Test-Path (Join-Path $fixture 'issue-pr-loop.recovery'))) { throw "Incomplete sweep: $(Get-Content $log)" }
    Assert-Equal (Get-Content (Join-Path $fixture 'issue-pr-loop.recovery')) $notice 'Publish preserved work for the next survey'
    Invoke-LoopMaintenance $fixture $sweep $log 'test/repo'
    Assert-Equal @(Get-Content (Join-Path $fixture 'maintenance.jsonl')).Count 1 'Share a completed scan across drivers'
} finally { Remove-Item -LiteralPath $fixture -Recurse -Force }
