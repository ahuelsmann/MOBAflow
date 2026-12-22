# AI-assisted development

Open the dedicated task worktree, then read [AGENTS.md](../../AGENTS.md). It owns the shared workflow
and validation policy. [The instruction index](../../.github/instructions/instructions-index.md) links
technical guidance by task. Use [Spec Kit](SPEC-KIT.md) for cross-cutting features.

## Work through the master chats

The user discusses goals and results with the responsible masters. An implementation assignment includes
delivery through merge under the flow in
[master coordination](../../.github/instructions/master-coordination.instructions.md#delivery-flow), unless
explicitly limited. Since 2026-11-16 MOBAflow works in small batches on `main` across a multi-model agent network
(Claude Code, ChatGPT Codex and Antigravity):

1. The Chief Operating Officer (COO, Claude — or `Antigravity` as sole single-writer `Acting COO` during a logged `Claude Code` `Quota Pause`, while `Codex` `Systems` retains CPM/TD veto and cross-family verification) coordinates active work on the [MOBAflow GitHub Kanban](KANBAN.md)
   and `MOBAflow` issues/Draft PRs, cuts an issue into small slices and records each slice's risk class (`H`, `M`
   or `L`; review-fix rounds keep their slice's class and dependency updates take the class of the affected
   area), cross-model slice team and locked code areas. At most three code slices are open at once.
2. Each class `H` and `M` slice is worked by a multi-model team: the Senior Developer (writer), a companion
   reviewer from a different model family (Codex `Systems` when writer is Claude; Claude `Architect` when writer is Codex;
   Claude `Architect` or Codex `Systems` when writer is Antigravity) and, for UI/TrackPlan/editorial work, the `Creative` Head of
   UI/UX. The developer posts a short design note (class `L` slices and review-fix rounds state intent in the PR
   body/commit instead); the companion reviewer (and `Creative` for UI/TrackPlan/editorial slices) checks it, and code
   starts after the COO's (or Acting COO's / Solution Architect's) Go. New features write their acceptance tests first.
3. Before handing work on, the developer merges the current `main` into the branch and resolves conflicts locally.
4. While a class `H` or `M` slice grows, the companion reviewer comments read-only on every pushed commit on the
   PR. At Ready every slice (`H`, `M` and `L`) receives a separate fresh `Architect` Claude review (`Claude Opus 5.6` — exact required tier and ceiling)
   plus independent cross-family `Systems`/`Creative` verification on the exact head and base (neither may be the writer's or
   companion's session); during a `Claude Code` `Quota Pause`, the isolated `Claude Opus 5.6` review runs via Antigravity only if `agy models` lists Opus 5.6. It did not on 2026-12-22 (only Opus 5.5 and Sonnet 5.5); until it does, that review waits for the `Claude Code` quota reset. With a clean review and all gates green, the COO (or Acting COO) arms head-bound auto-merge.
5. Two failed fix attempts on the same finding (in companion or final review) or more than ten agent messages on
   one topic stop the loop and go to the user.

The user decides product goals, priorities, material UX, fundamental architecture, new costs and every app,
device or hardware action, and does not relay messages, inspect code or administer PRs. Since 2026-11-06 the
user's personal acceptance is no merge gate; feedback from real use arrives as ordinary issues. Every slice
records its documentation and `docs/wiki/` impact. Any role may consult or include the Head of UI/UX (`Gemini 4
Carbon` via Antigravity CLI) under the
[Head of UI/UX rules](../../.github/instructions/master-coordination.instructions.md#head-of-uiux-gemini-carbon-via-antigravity).

## Capability profiles and models

[Master coordination](../../.github/instructions/master-coordination.instructions.md#capability-profiles-and-roles)
assigns tasks by capability profile (`Architect`, `Systems`, `Creative`, `Builder`) so rules remain stable when models change. Older issues use the former aliases `P1`–`P4` for these profiles, in this order. Current model mapping:

| Profile | Active models and clients | Strengths and typical assignments |
| --- | --- | --- |
| `Architect` Depth, Architecture & Safety | **Claude Opus 5.6** (`Claude Code`, CLI model `claude-opus-5-6`, or `Antigravity` failover once `agy models` lists it; maximum Claude tier) | Deep architecture, concurrency (`async/await`, `UiThreadEventBusDecorator`), Z21 protocol safety, COO steering, companion/final independent review |
| `Systems` Repo, Build & Fact Precision | **Sol 6.2 / GPT-6 Astra** (`ChatGPT Codex`, or **GPT-OSS 120B** failover in `Antigravity`) | Solution/build graph (`Moba.slnx`), Spec Kit consistency, CI/Sonar/mutation verification, CPM/TD steering, cross-model companion/final review, non-GitHub Sites publication |
| `Creative` System Context, Product & UI/UX | **Gemini 4 Carbon / Neon** (`Antigravity`, CLI model `gemini-4-carbon-high`; `Gemini 4 Argon` leaves Antigravity on 2026-11-30) | Large multi-file context, WinUI 3 and MAUI UX/interaction, Light/Dark themes, TrackPlan visuals, reader-focused copy (`MOBAnews` and `docs/wiki/`) |
| `Builder` Cadence, Triage & Fast Delivery | **Claude Sonnet 5.6** (`Claude Code`, or `Antigravity` once `agy models` lists it; `Claude Fable 5.2` prohibited), **Gemini 4 Hydrogen** (`Antigravity` desktop selector) | Fast routine slices, portable/doc tasks, triage, pre-checks, status and timer monitoring (verify actual runtime model ID in review records) |

## Start in the correct checkout
Use Git, PowerShell 7 (`pwsh`), Python 3.11+ and `rg` for development checks.
Install product SDKs/workloads only for the affected build target.
```powershell
git status --short --branch
git remote -v
git worktree list --porcelain
./scripts/Resolve-GitHubRepository.ps1
./scripts/Test-InstructionConsistency.ps1
python scripts/Test-AiRepositorySetup.py
```
Run these from the task worktree root. The resolver emits the actual root, remote and GitHub repository.
Tracking selects a GitHub remote; without tracking exactly one GitHub remote is required.
Resolve ambiguity explicitly before creating issues. Never guess `origin`.

## Configuration and available tools
| Client | Repository entry | Behavior |
| --- | --- | --- |
| Codex | AGENTS.md, .agents/skills, .codex/config.toml, .codex/hooks.json | Project config/hooks require project trust; native file/search tools use the active working directory |
| Claude Code | CLAUDE.md (imports AGENTS.md), .claude/skills, .claude/settings.json | Settings and hooks apply after the workspace trust prompt; personal settings stay in .claude/settings.local.json (ignored) |
| GitHub Copilot | .github/copilot-instructions.md and matching scoped instructions | Links to the same policy; installed tools/authentication depend on the client |
| Clients reading .mcp.json | Empty mcpServers map | No extra server needed for this repository baseline; native tools remain available |

Filesystem, ripgrep and fetch MCP wrappers duplicated native tools. Their defaults and the unused Azure DevOps
connection were removed.
Personal plugins/connectors and credentials are not shared by these files or changed by repository updates.
A client lacking native capabilities needs an explicitly configured and tested alternative; empty MCP config
does not promise every client has the same tools.

The optional Sonar MCP entry invokes `sonar run mcp --project ahuelsmann_MOBAflow2`.
Install/authenticate Sonar CLI separately; `sonar auth status` verifies access.
Validated locally with Sonar CLI 1.4.0; use this version as the reproduction baseline. The repository does not install or silently update
that executable. The MCP is for remote findings; code analysis runs only through GitHub CI.

## Secrets hook and trust
The prompt hook locates the Git root, launches PowerShell 7 and anchors scanning to that hook's worktree.
It uses Sonar's deterministic prompt hook, not local Sonar/Vortex code analysis.
Missing Sonar prints a visible limitation; scanner failures propagate. Never paste tokens into prompts.
Project trust and actual hook execution must be checked in the client; valid JSON is not proof of activation.
The hook requires Git and pwsh in PATH. Windows and POSIX launch commands are recorded separately.
Claude Code runs the same script with `-Client claude` from `.claude/settings.json`; it calls
`sonar hook claude-prompt-submit` instead of `codex-prompt-submit`. The command resolves the script from
`$CLAUDE_PROJECT_DIR`, the project root Claude Code sets, so it still runs when the session's working directory
moves elsewhere. Claude Code runs hook commands through a POSIX shell (Git Bash on Windows), so one command
serves both platforms.

Repository policy scans likely secret-bearing inputs before reads and all changed files before publication
in local sessions; cloud sessions without a scanner avoid such files and record the missing scan (see `AGENTS.md`).
A session/global instruction can require every file to be scanned first; the stricter active rule still applies.
Repository configuration cannot disable those global instructions.

## Active skills
Codex discovers repository skills in `.agents/skills/`. A fresh clone includes ten Spec Kit skills plus:
- `$mobaflow-code-review`: focused, read-only review against requirements and repository rules.
- `$mobaflow-diagnosing-bugs`: bounded reproduction, evidence and targeted regression validation.
- `$audit-code-quality`: explicitly requested whole-repository quality audit.

Examples: “Use $mobaflow-code-review to review this PR against Issue145”;
“Use $mobaflow-diagnosing-bugs to investigate rows from the previous project reappearing”.
A documentation edit should not trigger a whole-repository audit or a product build.
Claude Code loads the two MOBAflow skills from `.claude/skills/`. Those folders are copies of the
`.agents/skills/` sources, recorded as `mirrors` in the source registry; change both together, and
`python scripts/Test-AiRepositorySetup.py` fails when they differ. Spec Kit and audit skills are not mirrored.
Personal skills are separate. A globally installed `audit-code-quality` may duplicate the repository name;
check which source the client loads. This repo does not remove personal installations.
The [source registry](../../.agents/skills/sources.json) records active origins and adaptations.
The [reference collection](../../skills/README.md) is not another active skill directory;
`.agents/references/` holds reference pages for that external collection, not active skills.

## Validation and GitHub
Select checks from AGENTS.md. Documentation uses structural checks; tooling changes use isolated fixtures.
Do not launch the app or use hardware merely to validate development configuration.
Before publication, scan changed files, normalize/check line endings, inspect the diff and run applicable checks.
```powershell
python scripts/Test-AiRepositorySetup.Tests.py
./scripts/Test-SpecKitGovernance.Tests.ps1
./scripts/Test-SpecKitGovernance.ps1 -Mode PullRequest -BaseRef github/main
```
Replace the base ref when the configured remote differs.

For a PR, resolve its latest head SHA and inspect checks for that SHA:
```powershell
gh pr view <number> --json headRefOid,statusCheckRollup
gh pr checks <number>
gh run view <run-id> --json headSha,status,conclusion,jobs
```
Success, failure, skip, cancellation, queue and in-progress states are different outcomes.
A skipped job does not prove its checks ran. For a slow job, compare step timestamps and safe logs with
successful runs before assuming a hang. Avoid exposing secrets while reading/downloading logs.
Quality always runs repository consistency checks. Documentation-only PRs skip
product build/test and mutation jobs. Code-relevant PRs run desktop, display and
the Common, Speech.Base, Backend, MOBApi and SharedUI mutation checks; Domain mutation
and firmware steps also depend on input paths. Android Release AAB runs on PRs that change
`MOBAsmart/` or `quality/analyzer-baseline.android.json` and on manual dispatch with
`validate_android=true`; shared-project changes do not start it.
Main pushes and manual runs enable the remaining scopes. Pushes to task branches (`fix/**`, `feat/**`, `test/**`,
`docs/**`, `chore/**`, `refactor/**`, `perf/**`, `ci/**`) run Quality too, scoped against the merge-base with `main`, and a
newer push cancels the older run of that branch; the mutation lanes skip those pushes and run on `main`. Fast-forward `main` only after the branch run on the exact head is green. See
[Build Performance](BUILD-PERFORMANCE.md#ci-note) and
[`Get-QualityChangeScope.ps1`](../../scripts/Get-QualityChangeScope.ps1) for the exact selection.
[Documentation consistency](DOCUMENTATION-CONSISTENCY.md) describes the always-on
generated-fact checks and source-grounded developer/wiki maintenance in the same
issue/PR through existing Codex delivery, independent Claude review and actual-main
verification. No separate documentation API or App bot is activated.
See the [pipeline review](../../specs/005-ai-repo-setup/pipeline-review.md) for observed runs and follow-ups.

Create Draft PRs, one per slice. The COO (or single-writer `Acting COO` during a logged `Claude Code` `Quota Pause`) verifies current CI, current-commit SonarCloud success with zero
OPEN/CONFIRMED issues and the documentation impact, dispatches the independent review and arms head-bound
auto-merge under [master coordination](../../.github/instructions/master-coordination.instructions.md#delivery-flow).
Main, local checks and prior PR commits are separate evidence. Non-GitHub work, including separately authorized Sites
review/publication and independent live verification, retains its own assigned route.

## Updating
Use the [Spec Kit update procedure](SPEC-KIT.md). For other skills, compare the exact source revision,
license and supporting resources, review local adaptations, then update source metadata and tests together.
Never activate the whole reference collection. Preserve unresolved origins rather than guessing an upstream.
Run structural checks plus representative invocation probes. Record missing authentication/platform checks.

## Official references
Reviewed 2026-09-25: [configuration](https://learn.chatgpt.com/docs/config-file/config-basic),
[skills](https://learn.chatgpt.com/docs/build-skills), [hooks](https://learn.chatgpt.com/docs/hooks),
[MCP](https://learn.chatgpt.com/docs/extend/mcp).
