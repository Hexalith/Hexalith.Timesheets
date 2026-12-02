---
title: 'Qualify the deployed Project workflow (2026-12-01 deployed run)'
type: 'feature'
created: '2026-12-01'
status: 'draft'
route: 'dispatch'
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/implementation-artifacts/epic-6-context.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Story 6.8 stays `in-progress` because no deployed Timesheets environment has executed repeatable Project capture-to-ledger qualification across host/actor restart, owner-event shared rebuild, and second-tenant negative read/write isolation.

**Approach:** Execute `scripts/qualify_project_workflow.py` against the user-supplied deployed target and authorization bundle, verify EventStore zero-persistence and generation-promotion evidence, record the sanitized deployed receipt in `docs/launch-readiness.md`, and transition Story 6.8 to `done` while keeping independent release gates and overall launch `FAIL` intact.

## Boundaries & Constraints

**Always:**
- **Execution scope decision (Option A):** Execute deployed qualification via `scripts/qualify_project_workflow.py` against the user-supplied deployed target and authorization bundle; do not modify production C# code unless a real deployed defect is discovered and renegotiated.
- **Closure disposition decision (Option 2):** Upon passing deployed qualification with verified EventStore persistence and generation-promotion evidence, mark `6-8-qualify-the-deployed-project-workflow` as `done` in `_bmad-output/implementation-artifacts/sprint-status.yaml` and update the Story 6.8 gate to `implemented` in `docs/launch-readiness.md` while keeping Stories 3.6/3.7, Story 1.4 tenant/legal sign-off, PM/PO UAT, and overall launch `FAIL`.
- Verify human (`/api/timesheets/time-entries`, `/{id}/submit`, `/{id}/approve`, `/{id}/corrections`, `/approved-ledger`) and SDK (`/process`, `/project/v2`, `/project/rebuild/shared/v1`, `/query` `QueryApprovedTimeLedger`) parity on row IDs, effective values, and current + superseded lineage across restart and rebuild.
- Assert opaque second-tenant denials (`404`/`NoOp`/opaque SDK denial), zero disclosure, and zero persisted events in EventStore.
- Emit sanitized evidence only (zero tokens, secrets, PII, comments, or raw payloads), preserve historical receipts in `docs/launch-readiness.md`, and keep Story 6.7 boundaries (`AppHost`, `ServiceDefaults`, `Program.cs`, `Hexalith.Timesheets.slnx`, `docs/deployed-magic-link-acceptance.md`, `references/`) untouched.

**Never:**
- Mutate any deployed cluster without an explicit user-supplied target URL set, credential/hook bundle, and run authorization, or commit raw credentials/tokens/PII into the repository.
- Waive unavailable deployed evidence or clear overall launch `FAIL`.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Baseline, restart & rebuild | Deployed target + enrolled tenant/Project/Party/ActivityType/approver/policy; capture -> submit -> approve -> correction; restart + rebuild | Pre-restart, post-restart, and post-rebuild human & SDK ledger reads match on row IDs, effective values, lineage, and comment suppression; snapshot ID changes with verified EventStore promotion | Empty `404` / opaque denial; CLI exits `1` on mismatch |
| Second-tenant isolation | Second tenant calls human + SDK writes/reads before & after restart and rebuild | Zero disclosure and zero persisted events in EventStore | `404` / `NoOp` / opaque denial |
| Unavailable deployed target | Any required endpoint, hook, or credential missing | CLI exits `2` without sending remote requests; gate remains `unfinished` | Never substitutes waiver or inferred pass |

</frozen-after-approval>

## Open Questions

- **Deployment bundle and authorization.** Provide a secure local configuration path and explicitly authorize qualification writes, restart, and rebuild on the exact deployment, or wait for Platform and Release to provision it and keep the gate open. The bundle must bind the release to its HTTPS endpoints, enrolled identities, credentials, committed catalog root and epoch, signer, restart and rebuild hooks or HTTP rebuild inputs, and approved EventStore evidence procedures and fixtures.

## Code Map

- `scripts/qualify_project_workflow.py` validates input in `_load_config`, compares stages in `run_qualification`, and lists inputs in `build_parser`. Use a fresh `--entry-id` for correlation. For HTTP rebuild, refresh complete authoritative histories after the new events commit and before the restart hook returns.
- Platform `3176ef63c52a990c9bff05051273436315096bb8` pins `eng/timesheets-deployment/story-6-8-operator-handoff.md`. The 2026-12-01 foundation checkpoint records 42 unresolved checks. Production catalog trust and readback, digest-pinned release artifacts, enrollment, and target-bound approval remain pending.
- `docs/project-capture-to-ledger.md` describes prerequisites. `docs/launch-readiness.md` and `_bmad-output/implementation-artifacts/sprint-status.yaml` record the gate and story status.

## Tasks & Acceptance

**Execution:**
- [ ] `scripts/qualify_project_workflow.py` — Run against the authorized deployment and save sanitized JSON and Markdown receipts.
- [ ] Platform operator handoff — Correlate the four owner events, `/process`, and `/project/v2` delivery. Verify renewed host and actor identities over durable stores and tie committed generation promotion to the new snapshot and source position.
- [ ] Platform operator handoff — Verify absence of events and disclosure for absent and existing second-tenant streams at all three stages. Run the separate populated-comment fixture and prove comment presence at source and suppression on both ledger surfaces. The runner omits comment fields on positive writes and sends null current state on direct negative process probes.
- [ ] `docs/launch-readiness.md`, `docs/project-capture-to-ledger.md`, and `sprint-status.yaml` — Record the deployed graph, routes and sanitized receipts. Close Story 6.8 after acceptance.

**Acceptance Criteria:**
- Given the authorized deployment, when the workflow runs across restart and shared rebuild, then the CLI exits `0` and the operator evidence corroborates persisted state, isolation, comment suppression and promotion.
- Given passing deployed receipts, when the release register is audited, then the deployed graph and sanitized results support Story 6.8 closure and the independent release gates remain tracked.

## Implementation Notes

## Spec Change Log

## Review Triage Log

## Verification

**Commands:**
- Deployed CLI — exit `0` with sanitized receipts and matching ledger values at all three stages.
- EventStore operator checks — correlated receiver, owner-stream and promotion evidence.
- `run-with-temp env PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s scripts/tests -p 'test_*.py' -v` — 52 passed on 2026-12-01.
- `run-with-temp env PYTHONDONTWRITEBYTECODE=1 python3 scripts/qualify_project_workflow.py` — Exit `2`, `target_or_credentials_unavailable`, zero routes exercised.
