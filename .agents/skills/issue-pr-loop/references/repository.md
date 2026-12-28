# TUnit

Under the PR lock run `pwsh scripts/Read-PrFeedback.ps1 -Pr <N>` for paginated review bodies, inline comments, PR conversation, thread state and the head. A failed read leaves inspection incomplete. Read every finding and apply this repository’s reviewer, evidence and disposition rules. A snapshot identifies feedback and conveys no approval.

Read [AGENTS.md](../../../../AGENTS.md) first; it is canon for validation, snapshots, AOT, and git workflow. Build and test commands: [workflows](../../../../.claude/docs/workflows.md). The mechanics this loop defers to:

| Need | Owner |
|---|---|
| One PR's review cycle: fetch every surface, verify findings, fix, one push, reply, resolve and unresolve threads | `AGENTS.md` § Git workflow |
| Merge protocol | [Merge gate](#merge-gate) below |
| Out-of-scope filing bar and procedure, and how to write any issue the loop files | `AGENTS.md` § Autonomous self-improvement and § Writing issues |
| PR review lifecycle | [Draft review lifecycle](#draft-review-lifecycle) below |
| Native sub-issue and `blocked_by` writes | [Issue relationships](#issue-relationships) below |
| Worktree location, lock registration, evidence directory, cleanup | `AGENTS.md` § Local worktree lifecycle and [WorktreeLifecycle.md](../../../../scripts/WorktreeLifecycle.md) |
| Validation, snapshots, `TUnit.TestProject` filters | `AGENTS.md` § Validation |

Lock owner variable: `TUNIT_AGENT_LOCK_OWNER_ID` (read by `scripts/AgentLocks.ps1` after `-OwnerId`, before `CODEX_THREAD_ID` and `CLAUDE_CODE_SESSION_ID`).

## Work excluded from the loop

Skip breaking changes and features intended for TUnit v2, even during a planned major release. This rule takes precedence over every queue action, including triage, recovery, review, and merge. Check each issue and PR before acting, including driver assignments, blockers, and potential companions.

Either the `breaking` or `v2` label is enough to skip an item. Also check the milestone, description, linked issues, and proposed changes for unlabeled work. Breaking changes include incompatible changes to shipped APIs (`tests/TUnit.PublicAPI`), behavior, or supported target frameworks. Skip v2 features even when backward compatible.

Leave excluded items unchanged. Do not claim, bundle, split, implement, or merge them. If the driver assigns one or you discover the exclusion after claiming it, release any claim you added and report `RESULT: deferred #N [human]: breaking change` or `RESULT: deferred #N [human]: v2 feature` without adding a label or comment.

## Owner-reserved decisions

For other work, defer as `[human]` with `needs-human` before giving up Native AOT or trimming compatibility, adding a new package, or adding a dependency to a shipped package. Code that does not ship (tests, scripts, benchmarks, docs tooling) has no compatibility contract.

## Draft review lifecycle

`AGENTS.md` opens PRs ready for review by default. Inside the loop, [draft-review.md](draft-review.md) applies to every PR the loop opens. Outside the loop, follow `AGENTS.md`.

Required reviewers are Claude Code Review and Codex. CodeRabbit and Greptile are not approvers, but their findings are review surfaces like any other.

- **Claude:** `.github/workflows/claude-code-review.yml` (job `claude-review`) runs on `opened`, `synchronize`, `ready_for_review`, and `reopened`, drafts included. It posts its review as a `github-actions[bot]` PR conversation comment with no head marker; the `claude-review` check on the current head ties the review to that head. Marking ready re-runs it, so after `gh pr ready` wait for that run to pass and read its comment before arming. When a head has no review (a failed or cancelled run), dispatch it once: `gh workflow run claude-code-review.yml -f pr_number=<N>`. The workflow runs on `pull_request_target`, so it always uses `main`'s workflow file.
- **Codex:** `chatgpt-codex-connector[bot]` reviews automatically when a PR opens ready or leaves draft, and on drafts only on request. Its mutable `<!-- codex-pull-request-review-summary -->` conversation comment carries `<!-- codex-review-state:v1 {...} -->`; a positive verdict has `code_review.commit_sha` equal to the full current head, `status: completed`, and `has_any_findings: false`. Its `<!-- codex-review-receipt:v1 -->` reviews name the reviewed commit. A thumbs-up from `chatgpt-codex-connector[bot]` on this head's request (verify the author through `issues/comments/<id>/reactions`) also counts. Re-read the summary on each visit; never infer the reviewed commit from timing.

Automated review rounds (rework budget): every review and PR conversation comment from Claude (`github-actions[bot]`) or Codex (`chatgpt-codex-connector[bot]`); either can post a round either way:

```bash
{ gh api --paginate "repos/{owner}/{repo}/pulls/<N>/reviews" --jq '.[] | select(.user.login | IN("github-actions[bot]", "chatgpt-codex-connector[bot]")) | .id'
  gh api --paginate "repos/{owner}/{repo}/issues/<N>/comments" --jq '.[] | select(.user.login | IN("github-actions[bot]", "chatgpt-codex-connector[bot]")) | .id'; } | wc -l
```

Draft CI: since #7345, the `.NET`, `AOT`, and other PR workflows skip draft PRs and run when a PR is marked ready, so a draft head shows skipped checks and gets its first CI results on promotion. `claude-review` still runs on drafts.

Parity ports: before porting behavior between the source-generated and reflection modes (or between other sibling implementations), list every case, option and state the source handles in the PR body, and check each off in the target before the first push.

## Merge gate

`main` branch protection requires `modularpipeline (ubuntu-latest)`, `modularpipeline (macos-latest)`, the `Engine tests` and `AOT` checks for Ubuntu and Windows (pull requests run no macOS `AOT` or `Engine tests` job; the macOS pipeline runs the engine tests instead), and resolved conversations, with no required approvals. It cannot read review bodies, so the scripts and you cover the rest:

- `scripts/Assert-PrGreen.ps1 -Pr <N>` is the read-only gate. It requires an open, ready, `CLEAN` PR, every current check green (not only the required ones), a passing `claude-review` check on the head, and no unresolved threads. `-ForAutoMerge` lets CI checks be pending but still requires `claude-review` to have passed.
- `scripts/Enable-AutoMerge.ps1 -Pr <N>` runs the `-ForAutoMerge` gate and arms squash auto-merge pinned to the head. GitHub merges once the required checks pass.
- `scripts/Merge-Pr.ps1 -Pr <N> [-Worktree <path>]` runs the full gate, squash-merges pinned to the head, removes the PR's worktree, and deletes its local branch. GitHub deletes the remote branch on merge.
- Before either script, read every review body, inline thread, and conversation comment on the current head, and disposition each finding per `AGENTS.md` § Git workflow. The scripts are necessary but not sufficient.
- Renovate PRs (`renovate/*` branches) and Dependabot PRs get no Claude review by design, so both scripts deny them. Leave them to Renovate; act on one only to fix its failing CI.
- GitHub keeps auto-merge armed when the owner pushes. Before pushing to an armed PR, run `gh pr merge <N> --disable-auto`; re-arm only after the new head's review.

## Issue relationships

Native relationships take the REST numeric issue `.id`, not the issue number. Pass it with `-F` so it is sent as an integer:

```powershell
$childId = gh api "repos/{owner}/{repo}/issues/<child>" --jq .id
gh api "repos/{owner}/{repo}/issues/<parent>/sub_issues" -X POST -F "sub_issue_id=$childId"

$blockerId = gh api "repos/{owner}/{repo}/issues/<blocker>" --jq .id
gh api "repos/{owner}/{repo}/issues/<blocked>/dependencies/blocked_by" -X POST -F "issue_id=$blockerId"
```

Verify each write with `gh api "repos/{owner}/{repo}/issues/<parent>/sub_issues"` or `gh api "repos/{owner}/{repo}/issues/<blocked>/dependencies/blocked_by"`.
