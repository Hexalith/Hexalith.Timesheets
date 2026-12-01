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

- **Deployment bundle and authorization.** Supply the path to the secure local operator configuration and authorize writes, restart and rebuild on that target, or wait for the owners to provision it and keep the gate open. The bundle needs the HTTPS Timesheets origin and SDK `/query` and `/process` URLs, enrolled tenant/Project/Activity Type/contributor/approver/second-tenant IDs, bearer and Dapr credentials, signing and restart hooks, one rebuild mode, and the EventStore verification procedure. Include the approved comment-suppression fixture and evidence method. See the operator guide and CLI help for the input names.

## Code Map

- `scripts/qualify_project_workflow.py` — `_load_config` validates inputs, `run_qualification` compares ledger stages and probes isolation, and `build_parser` lists flags. Use an explicit new entry ID to correlate receipts. For HTTP rebuild, export complete authoritative histories after the new events commit and before the runner reads the file.
- Platform `3176ef63c52a990c9bff05051273436315096bb8` adds the Release `project-staging` chart profile and `eng/timesheets-deployment/story-6-8-operator-handoff.md`. The staging foundation checkpoint remains blocked. The handoff lists pending production EventStore catalog trust, digest-pinned release artifacts, enrolled scope, and target-bound deployment and qualification approval.
- `docs/project-capture-to-ledger.md` describes owner prerequisites and the runner. `docs/launch-readiness.md` holds historical receipts and the release gate. `_bmad-output/implementation-artifacts/sprint-status.yaml` holds the Story 6.8 status.

## Tasks & Acceptance

**Execution:**
- [ ] `scripts/qualify_project_workflow.py` — Run against the authorized deployment and save sanitized JSON and Markdown receipts.
- [ ] Deployed EventStore — Correlate successful `/process` admission and `/project/v2` delivery, stateful denials and zero persisted effects for second-tenant probes, and committed generation promotion with the post-rebuild snapshot. Verify suppression using an approved fixture with populated comments.
- [ ] Launch register, operator guide and sprint status — Record the deployed artifact revisions, environment, routes and sanitized outcomes. Close Story 6.8 after all evidence passes.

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
- `run-with-temp env PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s scripts/tests -p 'test_*.py' -v` — 52 passed during planning.
