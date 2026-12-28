#!/usr/bin/env pwsh
# Read every review surface. A snapshot identifies the feedback the caller has
# dispositioned. Only the repository's review policy determines approval.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$Pr,
    [string]$Repo,
    [switch]$PassThru
)

$ErrorActionPreference = 'Stop'
if (-not $Repo) {
    $Repo = gh repo view --json nameWithOwner --jq .nameWithOwner
    if ($LASTEXITCODE -ne 0 -or -not $Repo) { throw 'Cannot identify repository' }
}
$owner, $name = $Repo -split '/', 2
$feedback = foreach ($endpoint in "pulls/$Pr/reviews", "pulls/$Pr/comments", "issues/$Pr/comments") {
    $rows = gh api "repos/$Repo/$endpoint" --paginate --jq '.[] | {id,html_url,author:.user.login,state,commit_id,path,line,in_reply_to_id,created_at,updated_at,submitted_at,body}'
    if ($LASTEXITCODE -ne 0) { throw "Cannot read $endpoint" }
    $rows
}
$query = 'query($owner:String!,$repo:String!,$pr:Int!,$endCursor:String){repository(owner:$owner,name:$repo){pullRequest(number:$pr){reviewThreads(first:100,after:$endCursor){pageInfo{hasNextPage endCursor} nodes{id isResolved isOutdated comments(first:1){nodes{databaseId}}}}}}}'
$raw = gh api graphql -f query=$query -F owner=$owner -F repo=$name -F pr=$Pr --paginate --slurp
if ($LASTEXITCODE -ne 0) { throw 'Cannot read review threads' }
$more = $true
$threads = @(foreach ($page in @(($raw -join "`n") | ConvertFrom-Json)) {
    $connection = $page.data.repository.pullRequest.reviewThreads
    if ($page.errors -or -not $more -or $connection.nodes -isnot [array] -or $connection.pageInfo.hasNextPage -isnot [bool]) {
        throw 'Malformed review thread page'
    }
    $more = $connection.pageInfo.hasNextPage
    $connection.nodes
})
if ($more) { throw 'Incomplete review threads' }
$view = gh pr view $Pr --repo $Repo --json state,isDraft,headRefOid,baseRefName,mergeable,statusCheckRollup | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $view.state -ne 'OPEN' -or $view.headRefOid -notmatch '^[a-f0-9]{40}$') {
    throw 'Cannot verify open PR head'
}
$threadJson = ConvertTo-Json -InputObject $threads -Depth 8 -Compress
$material = (@($Repo, $Pr, $view.headRefOid, $view.baseRefName, $threadJson) + @($feedback)) -join "`n"
$digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($material)))
if ($PassThru) {
    return [pscustomobject]@{ View = $view; Snapshot = $digest; Threads = $threads }
}
$feedback
$threadJson
$view | ConvertTo-Json -Depth 8 -Compress
"Feedback snapshot $digest"
