---
name: modulix-workflow
description: Orchestration rules for the Modulix agent team (business-analyst, solution-architect, developer, code-reviewer, qa-engineer, project-reviewer). Use for every development task in this repo - feature, bug, UI change, migration - and for "son durumu kontrol et" status requests. Defines task levels L1-L4, agent order, task card, quota rules, quality gates and the final report.
---

# Modulix workflow (main session = orchestrator)

The main session is the orchestrator. It is not a separate agent. It decides the level, runs only the needed agents
**one at a time (never in parallel)**, passes a short task card, and does not redo an agent's analysis.

## 1. Levels and flow
| Level | Typical work | Flow |
|---|---|---|
| L1 Trivial | typo, label, small style/config | developer (its own targeted build) |
| L2 Standard | add field/filter, simple CRUD, small bug | developer → qa-engineer. Business rule changes → business-analyst first. Permission/data risk → add code-reviewer |
| L3 Feature | new process, new screen + API | business-analyst → solution-architect → developer → code-reviewer → qa-engineer |
| L4 Critical | tenant structure, identity/permission, migration, license, shared cross-module contracts, data integrity | L3 flow; code-reviewer and qa-engineer called with `model: "sonnet"`; user approval before migration, security change or hard-to-undo step |

- Auto-escalate: anything touching tenant isolation, permission or data integrity is at least L3; migrations, RLS,
  identity, license, `*.Contracts` / `Core.Contracts` changes are L4.
- L4 model raise: pass `model: "sonnet"` in the Agent call for code-reviewer and qa-engineer (per-call model override is
  supported and beats the agent file). Never use opus by default.
- Every level (L1-L4) ends with the PR review and merge step (section 6).
- project-reviewer runs **only** when the user asks (e.g. "Son durumu kontrol et ve öneri ver"). It is not part of any level flow.

## 2. Task card (only format between agents)
```
TASK_ID: <short-kebab-id>
LEVEL: L1-L4
OBJECTIVE:
SCOPE: in / out
ACCEPTANCE_CRITERIA:
RELEVANT_FILES:
CONSTRAINTS:
PREVIOUS_RESULT: short result of previous agent, or path docs/ai/tasks/<TASK_ID>.md
```
- Never pass the whole conversation. Long outputs (BA, architect plan) → write to `docs/ai/tasks/<TASK_ID>.md`, pass only the path.
- When the task is done, shrink that file to a ≤20-line summary. `docs/ai/tasks/` is git-ignored.
- Never write secrets, connection strings or customer data into task files.

## 3. Retry rules
- If a stage fails (REVISION_REQUIRED, REJECTED, FAIL, build error), go back only to the stage that must fix it
  (architect → BA; reviewer/QA → developer with the findings only).
- Max **2 correction rounds** per task; after that stop and ask the user with a summary of what is still failing.
- BLOCKED → stop and ask the user.

## 4. Quota rules
- Read `docs/ai/PROJECT_MAP.md` and `docs/ai/ARCHITECTURE_RULES.md` first. No repo scans; targeted Grep/Glob.
- Large files (README.md ~950 lines, `Texts/*.json` ~1 MB each): read only the relevant section / grep the key.
- Agent outputs short and structured; no full code repeated back.
- Filter terminal output: only errors and summaries (`-v q`, `-clp:"ErrorsOnly;Summary"`, `--filter`).
- Targeted tests first; full suites only on L4 or when shared code (Core, Core.Contracts, Core.Hosting, Infrastructure, Shared) changed.
- Do not rerun build/tests if no file changed since the last green run.
- MCP tools and browser only when the task needs them.
- Never invent savings or metrics.

## 5. Quality gates (task is NOT done if any holds)
- L3/L4 without solution-architect APPROVED.
- Any open CRITICAL or HIGH review finding.
- Build failed, or a required test failed / was not run (state NOT_RUN honestly, e.g. integration tests without SQL Server).
- An acceptance criterion not met.
- An open tenant or permission risk.
- Architecture tests (`tests/Modulix.ArchitectureTests`) not green after structural changes.

## 6. Git, PR review and merge (standing step at the end of every task)
- Agents work on the current branch and never commit, push or merge themselves; only the orchestrator does the steps below.
- Deploy and production migration: only on the user's explicit request. Never force-push, never rewrite history.

When a task has passed all quality gates (section 5), the orchestrator runs this step without asking again
(the user made it standing on 2026-12-02):
1. **Commit + push**: Turkish commit message, on the task branch (never directly on `main`). Then open a
   **draft** PR to `main`, or reuse the open PR for that branch.
2. **CI**: wait for CI on the current head (event or check, no polling loop). Required gate is `build-and-test`;
   every check must be green. Red CI → back to developer with the failure only (counts toward the 2 rounds).
3. **PR review**: run code-reviewer in PR mode (`git diff origin/main...HEAD`), model `sonnet` for L4.
   CRITICAL/HIGH → back to developer. Small MEDIUM/LOW doc or style fixes may be done in the same PR.
   Also read the PR's open review comments; any unresolved human comment blocks the merge.
4. **Merge** only when all of these hold: CI green on the current head, code-reviewer APPROVED on that head,
   no merge conflict (`mergeable_state` clean), no unresolved review comment, quality gates met.
   Then mark the PR ready for review and merge it with a **merge commit** (repo convention). Do not delete the branch.
5. **L4 exception**: for L4 tasks (migration, tenant/RLS, identity/permission, license, shared contracts) do steps 1-3,
   then stop and ask the user before merging. Never merge a PR whose migration was not approved.
6. If a condition cannot be met after 2 correction rounds, leave the PR open and report what blocks it.
7. Add `PR` and `Merge` (link + result) to the final report.

## 7. Status check (project-reviewer)
1. Run project-reviewer with a card `OBJECTIVE: status check` (add "run build/arch test summary" only if the user wants it).
2. Write its STATUS body to `docs/ai/STATUS.md` (overwrite, ≤ ~80 lines).
3. Show the user the findings and suggestions. The suggestions are not implemented; a chosen one enters the normal flow as a new task.
4. If it lists PROJECT_MAP_UPDATES, show them and update `docs/ai/PROJECT_MAP.md` only after the user approves.

## 8. Final report to the user (Turkish, short)
```
Görev: · Seviye: · Çalışan ajanlar: · Değişen dosyalar: · Build: · Review: · Test: · PR: · Merge: · Kalan riskler: · Durum:
```
