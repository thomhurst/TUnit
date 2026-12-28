#!/usr/bin/env pwsh
# Remove-MergedWorktrees.ps1
# Safety-net sweep for the issue-pr-loop skill: removes every worktree whose branch
# has already merged, regardless of who merged it (this loop, another agent, a human).
#
# SQUASH-SAFE DETECTION — this is the whole point:
#   A squash (or rebase) merge rewrites history, so the branch tip is NOT an ancestor
#   of main and `git merge-base --is-ancestor` reports "not merged". Ancestry is never
#   used as a merge signal for branches. GitHub's own records are, in five tiers:
#     1. merged-PR head branch name  (cheap, bulk: one `gh pr list` call)
#     2. merged-PR head tip SHA      (same call: catches detached checkouts sitting
#                                     exactly on a merged PR's tip)
#     3. detached HEAD reachable from origin/main (local, free: a detached checkout of
#                                     an old main commit — A/B baselines etc. Applied to
#                                     DETACHED worktrees only; a branch is declared
#                                     intent and needs positive PR evidence)
#     4. commit→PR association       (`gh api repos/../commits/<sha>/pulls`, one call
#                                     per still-unmatched worktree: survives squash
#                                     merges, branch deletion, AND the 1000-PR list
#                                     window aging out). Named worktrees must match the
#                                     associated PR's head branch; a shared commit alone
#                                     does not prove that a new branch was merged.
#     5. closed work item            (`gh api repos/../issues/<N>`, one call per worktree
#                                     still unmatched whose identity is `pr-<N>` or
#                                     `issue-<N>`: Get-WorktreeLockName, else a
#                                     `pr-<N>[-*]`/`issue-<N>[-*]` directory name).
#                                     Catches review branches named differently from the
#                                     PR head, local commits after a merge, and PRs closed
#                                     unmerged. Nothing comes back for such a checkout, so
#                                     its work is retained instead of the directory: the
#                                     branch is kept, uncommitted changes are saved to
#                                     `retained-worktrees/<item>-wip-<sha>` (restore with
#                                     `git stash apply`), and a detached HEAD to
#                                     `retained-worktrees/<SHA>`. Removal holds a temporary
#                                     AgentLocks lease on the item, so a live owner keeps it.
#
#   DELIBERATELY NOT a signal: a [gone] upstream branch. [gone] only means the remote
#   ref was deleted — which also happens when a PR is CLOSED UNMERGED and its branch
#   pruned. Treating [gone] as "merged" wrongly reaps unmerged work (verified: a closed-
#   unmerged PR's worktree got flagged). Merged-PR state is the only trustworthy signal.
#
# ORPHANED DIRECTORIES — the other half of the pile-up:
#   A failed `worktree remove` followed by `worktree prune` leaves a directory whose
#   .git file points at a gitdir that no longer exists. Such dirs are invisible to
#   `git worktree list`, so the sweep also scans the directories where worktrees are
#   known to live and reaps any dir that provably WAS a worktree of this repo
#   (its .git file targets $mainRepo/.git/worktrees/* and that gitdir is gone).
#   Dirs without a .git worktree marker (artifacts, scratch output) are never touched.
#
# AGENT EVIDENCE:
#   Entries under <main checkout>-evidence/ (one per work item) named pr-<N>/issue-<N>
#   are removed once that item is closed (merged or not) and no registered worktree
#   still resolves to it, under a temporary AgentLocks lease on the item. Any
#   entry is removed once its newest write is older than -EvidenceRetentionDays (default 7).
#
# Guards (never delete work):
#   - skip the main checkout and anything inside it (.claude/worktrees is harness-managed)
#   - skip locked worktrees (an agent session may still own them)
#   - skip a branch/tip that has an OPEN PR (branch reused for active work)
#   - PRESERVE tracked changes and untracked files outside known generated directories
#     or recognized root-level logs/PR notes covered by .gitignore, except that the changes
#     of a merged PR (tiers 1, 2, 4) or closed work item (tier 5) move to a retained
#     branch; unknown ignored files are always preserved
#   - preserve local commits not contained in the merged PR's recorded head (tier 5
#     removes the checkout but keeps the branch)
#   - save a checkout's work only under a temporary AgentLocks lease on its item: a closed
#     item (tier 5), or a merged checkout with uncommitted work, is kept while its lock is
#     held or unreadable; a dirty merged checkout without an item identity is kept too.
#     Clean merged checkouts are removed without a lease.
#   - worktrees with NO merge evidence are kept and listed; opt in to reaping old
#     clean ones with -StaleDays <n>
#
# Run it periodically from the shared background sweep (cheap: ~3 gh calls in bulk, plus one association
# and at most one item-state call per unmatched leftover — a set that shrinks to
# near-zero after the first run).
#
# Usage:  pwsh scripts/Remove-MergedWorktrees.ps1 [-Repo owner/name] [-WhatIf] [-StaleDays n] [-EvidenceRetentionDays n]
# Known ignored workflow output is disposable, like build artifacts.
# -WhatIf reports the same dirty-file blockers as a real sweep.
# Exit:   0 always (a sweep failure must not break the loop; problems are logged)

[CmdletBinding()]
param(
    [string]$Repo,
    [switch]$WhatIf,
    # Opt-in: also remove CLEAN worktrees with no PR evidence at all (scratch / A-B
    # checkouts, local-only fix branches) whose HEAD commit is older than this many
    # days. 0 = off. Dirty worktrees are still preserved.
    [int]$StaleDays = 0,
    # Remove agent evidence entries whose newest file is older than this many days.
    [ValidateRange(1, 3650)]
    [int]$EvidenceRetentionDays = 7
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WorktreeCleanup.ps1')
$repoArgs = @(); if ($Repo) { $repoArgs = @('--repo', $Repo) }

function Warn([string]$m) { [Console]::Error.WriteLine("sweep: $m") }

# "Exit 0 always" is load-bearing: a sweep failure must never kill an otherwise-healthy
# loop iteration. $ErrorActionPreference is 'Stop', so any unguarded throw (a git call
# failing, an unexpected gh output shape, a null string op) would exit non-zero. Wrap the
# whole body so every such error is logged and swallowed.
try {
    # Authoritative merge signal: merged-PR head branches AND head tip SHAs (squash-safe).
    # --limit 1000 covers any realistic leftover window for the NAME tier; anything older
    # falls through to the per-commit association tier below.
    $mergedNames = [System.Collections.Generic.Dictionary[string, object]]::new([System.StringComparer]::Ordinal)
    $mergedOids = New-OrdinalStringMap
    $openNames = New-OrdinalStringMap
    $openOids = New-OrdinalStringMap
    $rawMerged = gh pr list @repoArgs --state merged --limit 1000 --json headRefName,headRefOid 2>$null
    if ($LASTEXITCODE -ne 0) { Warn "could not list merged PRs (exit $LASTEXITCODE) -- skipping sweep this round"; exit 0 }
    foreach ($p in (($rawMerged -join "`n") | ConvertFrom-Json)) {
        if ($p.headRefName -and $p.headRefOid) {
            $name = $p.headRefName.Trim()
            if (-not $mergedNames.ContainsKey($name)) { $mergedNames[$name] = @() }
            $mergedNames[$name] += $p.headRefOid.Trim()
        }
        if ($p.headRefOid) { $mergedOids[$p.headRefOid.Trim()] = $true }
    }

    # Open-PR head branches/tips: never remove a worktree that is actively in review.
    $rawOpen = gh pr list @repoArgs --state open --limit 1000 --json headRefName,headRefOid 2>$null
    if ($LASTEXITCODE -ne 0) { Warn 'could not list open PRs -- skipping sweep this round'; exit 0 }
    foreach ($p in (($rawOpen -join "`n") | ConvertFrom-Json)) {
        if ($p.headRefName) { $openNames[$p.headRefName.Trim()] = $true }
        if ($p.headRefOid) { $openOids[$p.headRefOid.Trim()] = $true }
    }

    # Repo slug for the per-commit association API (gh api takes no --repo flag).
    $slug = $Repo
    if (-not $slug) {
        $slug = gh repo view --json nameWithOwner --jq .nameWithOwner 2>$null
        if ($LASTEXITCODE -ne 0) { $slug = $null }
    }

    $mainRepo = ((git worktree list --porcelain) | Where-Object { $_ -like 'worktree *' } |
        Select-Object -First 1) -replace '^worktree ', ''

    # Refresh origin/main for the detached-reachability tier. Best-effort: a stale
    # origin/main only makes that tier MISS (safe direction), never over-delete.
    git -C $mainRepo fetch origin main --quiet 2>$null
    $mainTip = git -C $mainRepo rev-parse --verify --quiet origin/main 2>$null
    if ($LASTEXITCODE -ne 0) { $mainTip = $null }

    # Walk worktrees (porcelain: worktree / branch|detached / locked records).
    $wts = @(); $cur = $null; $branch = $null; $detached = $false; $locked = $false
    foreach ($line in (git -C $mainRepo worktree list --porcelain)) {
        if ($line -like 'worktree *') { $cur = $line.Substring(9); $branch = $null; $detached = $false; $locked = $false }
        elseif ($line -like 'branch *') { $branch = ($line.Substring(7) -replace '^refs/heads/', '') }
        elseif ($line -eq 'detached') { $detached = $true }
        elseif ($line -eq 'locked' -or $line -like 'locked *') { $locked = $true }
        elseif ($line -eq '') { if ($cur) { $wts += [pscustomobject]@{ Path = $cur; Branch = $branch; Detached = $detached; Locked = $locked } }; $cur = $null }
    }
    if ($cur) { $wts += [pscustomobject]@{ Path = $cur; Branch = $branch; Detached = $detached; Locked = $locked } }

    $removed = 0; $unmatched = @()
    $nowEpoch = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    foreach ($w in $wts) {
        if ($w.Path -eq $mainRepo) { continue }
        if ($w.Locked) { Write-Host "sweep: skipping locked worktree (session may own it): $($w.Path)"; continue }
        if ($w.Branch -and $openNames.ContainsKey($w.Branch)) { continue }   # active open PR — keep

        $sha = git -C $w.Path rev-parse HEAD 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $sha) {
            Write-Host "sweep: preserving unreadable worktree: $($w.Path)"
            continue
        }
        if ($openOids.ContainsKey($sha)) { continue }

        # Tier 1: a merged branch name identifies the PR, but a reused branch or
        # local commits after the merge must not be discarded.
        $why = $null
        $diverged = $false
        $closedItem = $null
        if ($w.Branch -and $mergedNames.ContainsKey($w.Branch)) {
            foreach ($mergedHead in $mergedNames[$w.Branch]) {
                if (Test-WorktreeHeadMerged -Repo $mainRepo -Head $sha -MergedHead $mergedHead) {
                    $why = "merged PR head branch '$($w.Branch)'"
                    break
                }
            }
            # Local commits after the merge: only the closed-item tier below may remove
            # this checkout, and it keeps the branch.
            if (-not $why) { $diverged = $true }
        }

        # Tier 2: detached checkout sitting exactly on a merged PR's tip.
        if (-not $why -and -not $diverged -and $w.Detached -and $mergedOids.ContainsKey($sha)) { $why = 'merged PR head tip SHA' }

        # Tier 3 (detached only): checkout of a commit already reachable from main —
        # A/B baselines and gate parents. A named branch never qualifies here; it needs
        # positive PR evidence so a freshly-cut work branch is never reaped.
        if (-not $why -and $sha -and $w.Detached -and $mainTip) {
            git -C $mainRepo merge-base --is-ancestor $sha $mainTip 2>$null
            if ($LASTEXITCODE -eq 0) { $why = 'detached HEAD reachable from origin/main' }
        }

        # Tier 4: GitHub's commit→PR association. Survives squash merges, branch
        # deletion, and the 1000-PR list window. One API call, only for leftovers.
        if (-not $why -and -not $diverged -and $sha -and $slug) {
            $assocRaw = gh api "repos/$slug/commits/$sha/pulls" 2>$null
            if ($LASTEXITCODE -eq 0 -and $assocRaw) {
                $assoc = @(($assocRaw -join "`n") | ConvertFrom-Json)
                if (@($assoc | Where-Object { $_.state -eq 'open' }).Count -gt 0) { continue }   # commit belongs to an open PR — keep
                foreach ($association in $assoc) {
                    if (-not (Test-WorktreeMatchesMergedPullRequest -Associations @($association) -Branch $w.Branch -Detached $w.Detached)) { continue }
                    if ($association.head.sha -and
                        (Test-WorktreeHeadMerged -Repo $mainRepo -Head $sha -MergedHead $association.head.sha)) {
                        $why = 'merged PR via commit association'
                        break
                    }
                }
            }
        }

        # Tier 5: the checkout's work item is closed. Removal retains its work (see header).
        if (-not $why -and $slug) {
            $item = Get-WorktreeWorkItem -Worktree $w.Path
            if ($item -cmatch '^(pr|issue)-(\d+)$') {
                # The issues endpoint also serves pull requests; a merged PR is closed.
                $state = gh api "repos/$slug/issues/$($Matches[2])" --jq .state 2>$null
                if ($LASTEXITCODE -eq 0 -and ($state | Out-String).Trim() -ceq 'closed') {
                    $why = "closed work item $item"
                    $closedItem = $item
                }
            }
        }

        # Opt-in stale tier: no PR evidence anywhere (never-pushed scratch). Only age
        # can justify removal, and only when the caller asked for it.
        if (-not $why -and -not $diverged -and $StaleDays -gt 0 -and $sha) {
            $commitEpoch = git -C $w.Path log -1 --format=%ct 2>$null
            if ($LASTEXITCODE -eq 0 -and $commitEpoch -and (($nowEpoch - [long]$commitEpoch) -gt ($StaleDays * 86400L))) {
                $why = "no PR evidence, HEAD commit older than $StaleDays day(s)"
            }
        }

        if (-not $why) {
            if ($diverged) { Write-Host "sweep: preserving '$($w.Branch)' (local HEAD is not contained in a recorded merged PR head): $($w.Path)" }
            else { $unmatched += $w }
            continue
        }

        # Saving a checkout's work needs a temporary lease on its item: a live owner may still
        # be working in it. A closed item (tier 5) always takes one. A merged PR (tiers 1, 2,
        # 4) is a closed item too, but only a dirty checkout needs the lease, so a Redis outage
        # never keeps a clean one; a dirty one without an item identity stays as before, and
        # one dirtied after this check is preserved by Remove-MergedWorktree.
        $leaseItem = $null
        if ($closedItem) { $leaseItem = $closedItem }
        elseif ($why -like 'merged PR*') {
            $status = @(git -C $w.Path status --porcelain=v1 --untracked-files=all --ignored=matching 2>$null)
            if ($LASTEXITCODE -eq 0 -and @(Get-WorktreeUncommittedWork -Status $status).Count -gt 0) {
                $leaseItem = Get-WorktreeWorkItem -Worktree $w.Path
            }
        }
        $agentLocks = Join-Path $mainRepo 'scripts/AgentLocks.ps1'
        $owner = $null
        if ($leaseItem) {
            $owner = Enter-WorkItemCleanupLease -AgentLocks $agentLocks -LockName $leaseItem -WhatIf:$WhatIf
            if (-not $owner) {
                Write-Host "sweep: keeping worktree of $leaseItem (lock held or Redis unavailable): $($w.Path)"
                continue
            }
        }
        try {
            Remove-MergedWorktree -Repo $mainRepo -Worktree $w.Path -Label "($why)" -ExpectedHead $sha -RetainWork:([bool]$leaseItem) -WorkItem $leaseItem -WhatIf:$WhatIf
        }
        finally {
            if ($owner) { Exit-WorkItemCleanupLease -AgentLocks $agentLocks -LockName $leaseItem -Owner $owner -WhatIf:$WhatIf }
        }
        if ($WhatIf) { continue }
        if (-not (Test-Path -LiteralPath $w.Path)) {
            $removed++
            # Preserve local branches unless branch deletion is explicitly requested.

        }
    }

    if ($unmatched.Count -gt 0) {
        Write-Host "sweep: keeping $($unmatched.Count) worktree(s) with no merge evidence:"
        foreach ($w in $unmatched) {
            $label = if ($w.Branch) { "[$($w.Branch)]" } else { '(detached)' }
            Write-Host "sweep:   $($w.Path) $label"
        }
        if ($StaleDays -eq 0) { Write-Host 'sweep: re-run with -StaleDays <n> to also remove clean ones older than n days.' }
    }

    # --- Orphaned directories: registration gone, directory left behind. -------------
    # Scan the sibling `<main>-worktrees` convention plus every parent directory of a
    # registered worktree outside the main checkout (never inside it — .claude/worktrees
    # is harness-managed).
    $registered = @{}
    foreach ($w in $wts) { $registered[(($w.Path -replace '\\', '/').TrimEnd('/')).ToLowerInvariant()] = $true }
    $mainNorm = ($mainRepo -replace '\\', '/').TrimEnd('/')
    $roots = @{}
    $roots[("$mainNorm-worktrees").ToLowerInvariant()] = "$mainNorm-worktrees"
    foreach ($w in $wts) {
        $p = ($w.Path -replace '\\', '/').TrimEnd('/')
        if ($p -eq $mainNorm -or $p.StartsWith("$mainNorm/", [System.StringComparison]::OrdinalIgnoreCase)) { continue }
        $parent = (Split-Path -Path $p -Parent) -replace '\\', '/'
        if ($parent) { $roots[$parent.ToLowerInvariant()] = $parent }
    }

    $orphansRemoved = 0
    foreach ($root in $roots.Values) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        foreach ($dir in (Get-ChildItem -LiteralPath $root -Directory -Force -ErrorAction SilentlyContinue)) {
            $norm = (($dir.FullName -replace '\\', '/').TrimEnd('/')).ToLowerInvariant()
            if ($registered.ContainsKey($norm)) { continue }
            $marker = Join-Path $dir.FullName '.git'
            if (-not (Test-Path -LiteralPath $marker -PathType Leaf)) { continue }   # not a worktree (artifacts etc.) — leave alone
            $gitdir = ((Get-Content -LiteralPath $marker -TotalCount 1) -replace '^gitdir:\s*', '') -replace '\\', '/'
            # Only reap dirs that provably WERE worktrees of THIS repo and whose
            # registration is gone. A live marker (gitdir exists) is someone else's.
            if ($gitdir -notlike "$mainNorm/.git/worktrees/*") { continue }
            if (Test-Path -LiteralPath $gitdir) { continue }
            if ($WhatIf) { Write-Host "sweep: WOULD remove orphaned dir $($dir.FullName) (dangling gitdir: $gitdir)"; continue }
            Remove-DirectoryTree -Path $dir.FullName
            if (Test-Path -LiteralPath $dir.FullName) {
                Write-Host "sweep: WARNING could not fully remove orphaned dir $($dir.FullName)"
            }
            else {
                Write-Host "sweep: removed orphaned dir $($dir.FullName)"
                $orphansRemoved++
            }
        }
    }

    # Evidence of a finished item goes with its last worktree. Work items still named by
    # a registered worktree (or any worktree whose identity cannot be read) keep theirs.
    $evidenceRoot = Get-AgentEvidenceRoot -MainCheckout $mainRepo
    $finishedRemoved = 0
    if ($slug) {
        $activeLockNames = [System.Collections.Generic.List[string]]::new()
        $identitiesReadable = $true
        foreach ($w in $wts) {
            # Worktrees removed above (or already gone from disk) no longer use evidence.
            if ($w.Path -eq $mainRepo -or -not (Test-Path -LiteralPath $w.Path)) { continue }
            try { $activeLockNames.Add((Get-WorktreeLockName -Worktree $w.Path)) }
            catch { $identitiesReadable = $false }
        }
        if ($identitiesReadable) {
            $isClosed = {
                param([string]$LockName)
                $number = $LockName.Substring($LockName.IndexOf('-') + 1)
                # The issues endpoint also serves pull requests; a merged PR is closed.
                $state = gh api "repos/$slug/issues/$number" --jq .state 2>$null
                if ($LASTEXITCODE -ne 0) { throw "could not read state of $LockName" }
                return ($state | Out-String).Trim() -ceq 'closed'
            }
            $finishedRemoved = Remove-FinishedAgentEvidence -Root $evidenceRoot -AgentLocks (Join-Path $mainRepo 'scripts/AgentLocks.ps1') -IsClosed $isClosed -ActiveLockNames $activeLockNames.ToArray() -WhatIf:$WhatIf
        }
        else {
            Warn 'could not read every worktree identity -- keeping finished evidence this round'
        }
    }

    $staleRemoved = Remove-StaleAgentEvidence -Root $evidenceRoot -RetentionDays $EvidenceRetentionDays -WhatIf:$WhatIf

    if (-not $WhatIf) { git -C $mainRepo worktree prune }
    Write-Host "sweep: removed $removed merged or closed-item worktree(s), $orphansRemoved orphaned dir(s), $finishedRemoved finished and $staleRemoved stale evidence entr(ies)."
}
catch {
    Warn "unexpected sweep error (ignored, loop continues): $_"
}
exit 0
