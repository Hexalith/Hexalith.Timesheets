---
ticket: 8
status: in-progress
type: "feature"
title: "Qualify the deployed Project workflow"
v6_key: "6-8-qualify-the-deployed-project-workflow"
blocked_at: "2026-12-19"
blocked_reason: "Platform staging is on hold. Release must verify the installed digest and authorize project-staging, catalog, ingress, restart and rebuild. Tenant and Legal must approve the Project scope, policies and second-tenant fixture before ledger and isolation checks."
---

# Story 6.8 — Qualify the deployed Project workflow

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Story 6.8 stays `in-progress` because no deployed Timesheets environment has executed repeatable Project capture-to-ledger qualification across host/actor restart, owner-event shared rebuild, and second-tenant negative read/write isolation.

**Approach:** Execute `scripts/qualify_project_workflow.py` against the user-supplied deployed target and authorization bundle, verify EventStore zero-persistence and generation-promotion evidence, record the sanitized deployed receipt in `docs/launch-readiness.md`, and transition Story 6.8 to `done` while keeping independent release gates and overall launch `FAIL` intact.

## Boundaries & Constraints

**Always:**
- **Execution scope decision (Option A):** Execute deployed qualification via `scripts/qualify_project_workflow.py` against the user-supplied deployed target and authorization bundle; do not modify production C# code unless a real deployed defect is discovered and renegotiated.
- **Closure disposition decision (Option 2):** Upon passing deployed qualification with verified EventStore persistence and generation-promotion evidence, mark `6-8-qualify-the-deployed-project-workflow` as `done` in `_bmad-output/initiative-timesheets/archive-v6/sprint-status.yaml` and update the Story 6.8 gate to `implemented` in `docs/launch-readiness.md` while keeping Stories 3.6/3.7, Story 1.4 tenant/legal sign-off, PM/PO UAT, and overall launch `FAIL`.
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
- `docs/project-capture-to-ledger.md` describes prerequisites. `docs/launch-readiness.md` and `_bmad-output/initiative-timesheets/archive-v6/sprint-status.yaml` record the gate and story status.

## Tasks & Acceptance

**Execution:**
- [ ] `scripts/qualify_project_workflow.py` — Run against the authorized deployment and save sanitized JSON and Markdown receipts.
- [ ] Platform operator handoff — Correlate the four owner events, `/process`, and `/project/v2` delivery. Verify renewed host and actor identities over durable stores and tie committed generation promotion to the new snapshot and source position.
- [ ] Platform operator handoff — Verify absence of events and disclosure for absent and existing second-tenant streams at all three stages. Run the separate populated-comment fixture and prove comment presence at source and suppression on both ledger surfaces. The runner omits comment fields on positive writes and sends null current state on direct negative process probes.
- [ ] `docs/launch-readiness.md`, `docs/project-capture-to-ledger.md`, and `../../../archive-v6/sprint-status.yaml` — Record the deployed graph, routes and sanitized receipts. Close Story 6.8 after acceptance.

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

## Migrated story contract

- v7 acceptance status — in-progress
- Verify — Repeat the authorized Project workflow after deployed restart and replay rebuild, compare ledger IDs, effective values and lineage, and run negative cross-tenant checks.
- Epic requirements — R1, R2, R3, R4, R5, R8, R9, R11, R13, R14, R15
- Tracking — [unchanged v6 sprint tracker](../../../archive-v6/sprint-status.yaml)

As the release owner, I need repeatable evidence that approval and correction survive a deployed restart and rebuild.

**Acceptance criteria**

- With the Platform owner’s production-equivalent providers and authorized tenant configuration, run Story 6.7 through the deployed entry points. Repeat the ledger read after process restart and after rebuilding projections from the owner events. Compare row identities, effective values and correction lineage.
- Repeat negative read/write cases from a second tenant. Record the graph, environment, exercised entry points and sanitized outcomes in the launch register. Leave any unavailable evidence with a named owner.
- Track the separate FR14 deployed authority, continuity, shared rebuild and ingress/sidecar privacy work under 3.6/3.7. Record tenant/legal disposition and product UAT independently. Only the owning release decision can close those gates.

## Original build metadata

~~~yaml
title: 'Qualify the deployed Project workflow (2026-12-01 deployed run)'
type: 'feature'
created: '2026-12-01'
status: 'draft'
route: 'dispatch'
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/implementation-artifacts/epic-6-context.md'
~~~

## Prior builds

These records document individual build increments. Their historical statuses do not override the story status above.

### spec-6-8-qualify-the-deployed-project-workflow.md

[Unchanged original record](../../../archive-v6/spec-6-8-qualify-the-deployed-project-workflow.md)

<details>
<summary>Original build record</summary>

### Original metadata

~~~yaml
title: 'Qualify the deployed Project workflow'
type: 'feature'
created: '2026-11-29'
status: 'done'
route: 'dispatch'
baseline_commit: 'e5823f7b41a84c49c8e9026cc180b4f539231fd0'
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/implementation-artifacts/epic-6-context.md'
~~~


<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** Story 6.7 wired the opt-in Project capture-to-ledger workflow, but lacks repeatable proof that approval and additive correction survive host/actor restart and full owner-event projection rebuild, repeated second-tenant negative read/write checks across those boundaries, and a dated Story 6.8 entry in `docs/launch-readiness.md`.

**Approach:** Deliver repeatable qualification coverage for the Story 6.7 workflow across restart, HTTP shared owner-event rebuild, and second-tenant denials (comparing row identities, effective values, and correction lineage), and record the graph, environment, exercised entry points, sanitized outcomes, and named owners for unavailable evidence in `docs/launch-readiness.md`.

## Boundaries & Constraints

**Always:**
- **Execution target decision (Option A):** No deployed Timesheets environment currently exists; deliver a repeatable deployed-target qualification CLI (`scripts/qualify_project_workflow.py` + `scripts/test_qualify_project_workflow.py`), composed in-process HTTP host+actor restart, HTTP `/project/rebuild/shared/v1` ledger rebuild, and repeated second-tenant negative tests in `IntegrationTests`, and record the graph, local scope, sanitized outcomes, and unavailable deployed prerequisites with named owners in `docs/launch-readiness.md`.
- **Closure disposition decision (Option A):** Keep `6-8-qualify-the-deployed-project-workflow` as `in-progress` in `_bmad-output/initiative-timesheets/archive-v6/sprint-status.yaml` (following Stories 3.6/3.7 precedent), keep its `docs/launch-readiness.md` gate `unfinished`, and retain overall launch verdict `FAIL` until deployed execution completes.
- Preserve Story 6.7 boundaries: fail-closed `AddTimesheetsServerKernel`, unchanged `AppHost`/`ServiceDefaults` topology, 16-project `Hexalith.Timesheets.slnx`, and read-only unstaged `references/`.
- Compare row identities, effective values, and approval/correction lineage (current + superseded) across pre-restart, post-restart, and post-rebuild reads on `POST /api/timesheets/approved-ledger` and SDK `POST /query` (`QueryApprovedTimeLedger`).
- Assert opaque denial (`404`/`NoOp`), zero persisted events, and zero disclosure for every second-tenant negative write/read.
- Record sanitized outcomes only (zero tokens, secrets, PII, comments, or raw payloads), preserving historical receipts in `docs/launch-readiness.md`.
- Keep Stories 3.6/3.7 FR14 gates, Story 1.4 tenant/legal disposition, and PM/PO product UAT tracked independently; never waive unavailable deployment evidence or clear overall `FAIL`.
- Keep one C# type per `.cs` file, XML docs on public/internal members, and zero warnings (`-warnaserror`).

**Never:**
- Mutate deployed clusters without an explicit user-supplied target and authorization bundle.
- Claim deployed acceptance from local/in-process runs, or edit `AppHost`, `ServiceDefaults`, `Program.cs`, `docs/deployed-magic-link-acceptance.md`, or `references/`.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output | Error Handling |
|----------|--------------|----------------|----------------|
| Baseline + Restart | Enrolled tenant/Project/Party/ActivityType/approver/policy; capture -> submit -> approve -> correction; recreate host & actor over retained stores | Human & SDK ledger reads match pre- and post-restart on row IDs, effective values, and correction lineage | Empty `404` on missing provider/policy/generation |
| Shared Rebuild | Rebuild `approved-time-ledger` from owner events via HTTP `/project/rebuild/shared/v1` and promote generation | Post-rebuild reads match pre-restart baseline identically | Refuses reads/writes during rebuild; parks malformed/oversized folds |
| Second-Tenant Negative | Second tenant calls capture/submit/approve/correct/ledger-read (human + SDK) before & after restart/rebuild | Zero events persisted; zero disclosure | Empty `404` (human) / `NoOp` or opaque denial (SDK) |
| Unavailable Target | Deployed Platform/EventStore endpoints or credentials absent | CLI exits non-zero with sanitized reason; launch register marks gate `unfinished` with named owner | Never substitutes waiver or inferred pass |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets/Endpoints/ProjectWorkflowEndpoints.cs` (`L21-138`) & `Runtime/ProjectWorkflow/` -- Story 6.7 routes and 7-provider bindings; reuse as-is.
- `src/Hexalith.Timesheets.Projections/ApprovedTimeLedger/ApprovedTimeLedgerProjectionHandler.cs` & `Server/ApprovedTimeLedger/ApprovedTimeLedgerQueryHandler.cs` -- Shared projection and SDK `/query` handler; reuse as-is.
- `tests/Hexalith.Timesheets.IntegrationTests/ProjectWorkflowHostTests.cs` (`L439-831`, `L953-1231`) & `ProjectWorkflowSiblingTransport.cs` -- In-process fixture (`CreateHost`, `ConnectOwner`, `SeedCatalogAsync` are `private static`; expose `internal` or make partial to reuse).
- `tests/Hexalith.Timesheets.IntegrationTests/SharedSourceCapabilityRebuildTests.cs` (`L35-236`) & `ExternalContributionRecordingPersistenceTests.cs` (`L37-140`) -- HTTP `/project/rebuild/shared/v1` (`SharedProjectionSourceBeginProducer`) and host/actor restart patterns.
- `scripts/local_aspire_magic_link_journey.py` (`L298-492`) -- Sanitized Python HTTP and 5-phase `/project/rebuild/shared/v1` reference.
- `docs/launch-readiness.md` (`L1-145`) & `docs/project-capture-to-ledger.md` (`L113-147`) -- Launch register (append dated Story 6.8 section; update row `L100` and Release-Gate table; keep historical receipts untouched).
- **Do not change:** `AppHost`, `ServiceDefaults`, `Program.cs`, `Hexalith.Timesheets.slnx`, `docs/deployed-magic-link-acceptance.md`, `references/`.

## Tasks & Acceptance

**Execution:**
- [x] `tests/Hexalith.Timesheets.IntegrationTests/ProjectWorkflowHostTests.cs` & `ProjectWorkflowQualificationTests.cs` -- Reuse fixture to test capture -> submit -> approve -> correction -> human & SDK ledger reads -> recreated host & `AggregateActor` over retained stores -> HTTP `/project/rebuild/shared/v1` rebuild -> exact row-ID/value/lineage diff -> second-tenant negative writes/reads at every stage -- Proves restart, shared rebuild, and cross-tenant isolation over real HTTP/SDK routes.
- [x] `scripts/qualify_project_workflow.py` & `scripts/test_qualify_project_workflow.py` -- Implement repeatable deployed-target qualification CLI (Story 6.7 routes, restart/rebuild hooks, deterministic snapshot diff, second-tenant probes, sanitized markdown/JSON report) with stub-server `unittest` suite -- Gives release owner repeatable deployed verification.
- [x] `docs/launch-readiness.md` & `docs/project-capture-to-ledger.md` -- Record Story 6.8 graph, environment, exercised entry points, sanitized outcomes, named-owner open deployed prerequisites, independent 3.6/3.7 + Story 1.4 legal/tenant + PM/PO UAT tracking, and `FAIL` verdict -- Updates launch register accurately.

**Acceptance Criteria:**
- Given retained EventStore and read-model stores, when capture -> submit -> approve -> correction run, host and actor recreate, and `approved-time-ledger` rebuilds via HTTP `/project/rebuild/shared/v1`, then pre-restart, post-restart, and post-rebuild human and SDK ledger reads match on row IDs, effective values, and approval/correction lineage.
- Given a second tenant executing capture/submit/approve/correct/ledger-read (human + SDK) before and after restart and rebuild, then every request fails closed with zero persisted events and zero disclosure.
- Given `scripts/qualify_project_workflow.py` run with valid, mismatched, or missing-target inputs, then it emits a sanitized report (zero secrets/tokens/PII/comments) and exits non-zero on mismatch or missing target.
- Given updated `docs/launch-readiness.md`, when audited, then it records graph, environment, exercised entry points, sanitized outcomes, and named owners for unavailable deployed evidence while keeping Stories 3.6/3.7, legal/tenant, and UAT independent and launch `FAIL`.

## Implementation Notes

- Exposed minimal `internal` fixture helpers (with XML docs and optional retained `InMemoryStateManager` / `envelopeTenant` parameters) in `ProjectWorkflowHostTests.cs` and added single-type files `ProjectWorkflowRebuildGateway.cs`, `ProjectWorkflowLedgerEvidence.cs`, and `ProjectWorkflowQualificationTests.cs`.
- Implemented `scripts/qualify_project_workflow.py` (refusing redirects/proxies, requiring HTTPS by default, supporting operator restart/rebuild hooks and built-in 5-phase HTTP `/project/rebuild/shared/v1`, canonicalized snapshot diff, repeated second-tenant probes, and sanitized JSON/Markdown reports with fail-closed exit `2` on missing target/credentials) plus `scripts/test_qualify_project_workflow.py` (9/9 loopback stub-server tests).
- Updated `docs/launch-readiness.md` and `docs/project-capture-to-ledger.md` with the 2026-11-29 Story 6.8 entry, retaining Story 6.8 as `in-progress` in `../../../archive-v6/sprint-status.yaml`, gate `unfinished`, independent Stories 3.6/3.7 + Story 1.4 + PM/PO UAT tracking, and overall launch `FAIL`.
- Verified boundaries: `AppHost`, `ServiceDefaults`, `Program.cs`, `Hexalith.Timesheets.slnx`, `docs/deployed-magic-link-acceptance.md`, and `references/` remain completely untouched.
- Post-review hardening: aligned `scripts/qualify_project_workflow.py` to exact C# wire contracts (`submissionScope`, `callerAuthority.origin`/`permissions`, per-envelope `--sdk-sign-hook` + separate second-tenant assertions, real ledger JSON field names + `row.correction`, `nextCursor` pagination + supported filters, 7-digit `.NET` tick precision, multi-owner shared rebuild + `phase == 3`, PII/ID sanitization + guarded error emission), moved the full Python suite to `scripts/tests/test_project_workflow_qualification.py` (51/51 CI discovery; 14/14 via `scripts/test_qualify_project_workflow.py`), strengthened `ProjectWorkflowQualificationTests` with real comment suppression, unshifted `GlobalPosition` parked-fold recovery + `ResolveDeliveryConflictsAsync`, post-restart idempotent retry, post-rebuild live write continuity, 6-surface ledger coverage, and C#-to-Python contract/fingerprint parity (all six Debug executables passed: 3,360 passed, 0 failed, 5 documented skips). Kept `6-8-qualify-the-deployed-project-workflow` as `in-progress` in `../../../archive-v6/sprint-status.yaml` per the frozen Option A closure decision.

## Spec Change Log

## Review Triage Log

| Layer | Finding | Verdict | Route | Evidence |
| --- | --- | --- | --- | --- |
| Blind | `submit_payload` sends `"scope"` instead of `"submissionScope"` | high | patch | Verified against `SubmitTimeEntriesForApproval.cs:8` (`SubmissionScope`) and `ProjectTimeEntryEventStoreReceiver.cs:103`; real host deserializes `Unknown` and refuses submit with 404. |
| Blind | `callerAuthority` sends `"subject"`/`"scopes"` instead of `"origin"`/`"permissions"` | high | patch | Verified against `QueryCallerAuthority.cs:19-34` and `QueryCallerAuthorityBinding.cs:39`; `Origin` becomes null and real SDK `/query` denies every call. |
| Blind | Static `ENV_SDK_QUERY_ASSERTION` fails `QueryCallerAuthorityBinding` per-envelope digest across random `correlationId`s and second tenant | high | patch | Verified against `QueryCallerAuthorityBinding.cs:16-50`; assertion must bind exact serialized `QueryEnvelope` digest and `TenantId`. |
| Blind | `normalize_ledger_page` reads nonexistent keys (`approvedBy`, `approvedAtUtc`, `lockEvidence.state`, `eventType`, `occurredAtUtc`) mirrored by stub | high | patch | Verified against `TimeEntryApprovalDecisionEvidence.cs:9,11`, `TimeEntryLockEvidence.cs:7`, `TimeEntryEventLineageItem.cs:5-8`; real responses collapse those fields to `None`. |
| Blind | Ledger query sends unsupported `timeEntryId` and does not paginate `nextCursor` or use supported filters | high | patch | Verified against `QueryApprovedTimeLedger.cs:9-37`; `timeEntryId` is ignored and entries past row 50 fall off page 1. |
| Blind | Missing baseline semantic assertions, contributor read, `exportSnapshotId` rebuild check, and async convergence polling (note: not retrying terminal `504` is correct per `docs/project-capture-to-ledger.md:66-73`) | high | patch | Verified in `qualify_project_workflow.py:1079-1147`; consistent wrong durations/states or no-op rebuild hook pass, and immediate read after correction/restart lacks convergence retry. |
| Blind | `compute_shared_rebuild_fingerprints` truncates 7th fractional second digit (100ns ticks) | high | patch | Verified against `DomainSharedProjectionHistoryFingerprintBuilder.cs:45` (`Timestamp.UtcTicks`); Python `datetime.fromisoformat` drops the 7th digit. |
| Blind | `run_http_shared_rebuild` hardcodes `expectedAggregateCount=1` (destructive on multi-entry tenants), reads nonexistent `generation`, and skips `phase == 3` check | high | patch | Verified against `DomainSharedProjectionRebuildResponse.cs:13-20` and `DomainSharedProjectionRebuildPhase.cs:15`; multi-owner tenants need full inventory accumulation and `phase == 3` verification. |
| Blind | Second-tenant SDK `/process` probe sends malformed `{}` without verified-origin extensions for record-only and stub never fails | medium | patch | Verified in `qualify_project_workflow.py:801-831` and `ProjectTimeEntryEventStoreReceiver.cs:55-72`; send valid four-command payloads with verified origin and test refusal violation. |
| Blind | Sanitization guard omits PII/identifiers, `_write_reports` uncaught in error handlers, `entry_id` unescaped in URL paths | high | patch | Verified in `qualify_project_workflow.py:1025-1036,1458,1473,1219`; add PII/IDs to forbidden set, catch report errors in `main()`, validate/quote `entry_id`. |
| Blind | `docs/launch-readiness.md` claims comment suppression while `Capture()`/`Correction()` pass `Comment = null` | medium | patch | Verified in `ProjectWorkflowHostTests.cs:912-918`; record a populated `TimeEntryComment` in `ProjectWorkflowQualificationTests` and prove suppression across restart and rebuild. |
| Blind | Parked-fold recovery test shifts `GlobalPosition + 200` and calls `ResolveDeliveryConflictsAsync` out-of-band | medium | patch | Verified in `ProjectWorkflowQualificationTests.cs:2901-2951`; park a malformed delivery at a real covered position (e.g., seq 4 pos 14), rebuild unshifted events, and note `ResolveDeliveryConflictsAsync` in `docs/launch-readiness.md`. |
| Blind | Unused `commandStatuses` parameter in `ConnectOwner` and missing post-restart/post-rebuild write continuity + SDK current-only/contributor queries | medium | patch | Verified in `ProjectWorkflowHostTests.cs:1196` and `ProjectWorkflowQualificationTests.cs:2764-2850`; retain `commandStatuses` to verify post-restart same-key retry, exercise post-rebuild live write/delivery, and add SDK current-only + contributor reads. |
| Edge cases | Happy-path `/submit` sends `"scope"` instead of `"submissionScope"` | high | patch | Verified against `SubmitTimeEntriesForApproval.cs:8`. |
| Edge cases | Second-tenant `/submit` probe sends `"scope"` instead of `"submissionScope"` | high | patch | Verified against `SubmitTimeEntriesForApproval.cs:8`. |
| Edge cases | SDK `QueryEnvelope` sends `callerAuthority` keys `"subject"`/`"scopes"` instead of `"origin"`/`"permissions"` | high | patch | Verified against `QueryCallerAuthority.cs:19-34`. |
| Edge cases | SDK `/query` randomizes `correlationId` per call while reusing one static assertion header | high | patch | Verified against `QueryCallerAuthorityBinding.cs:16-50`. |
| Edge cases | `normalize_ledger_page` reads `approvedBy`/`approvedAtUtc` instead of `approver`/`decidedAtUtc` | high | patch | Verified against `TimeEntryApprovalDecisionEvidence.cs:9,11`. |
| Edge cases | `normalize_ledger_page` reads `lockEvidence.state` instead of `lockEvidence.lockState` | high | patch | Verified against `TimeEntryLockEvidence.cs:7`. |
| Edge cases | `normalize_ledger_page` reads `eventType`/`occurredAtUtc` instead of `eventName`/`sourceAuthority` | high | patch | Verified against `TimeEntryEventLineageItem.cs:5-8`. |
| Edge cases | `row["correction"]` omitted from comment-disclosure checks and canonicalization | medium | patch | Verified against `ApprovedTimeLedgerRowReadModel.cs:26,136-140`; check and normalize `row["correction"]` including nested comments. |
| Edge cases | `QueryApprovedTimeLedger` ignores `timeEntryId` and `nextCursor` is unfollowed past 50 rows | high | patch | Verified against `QueryApprovedTimeLedger.cs:9-37`. |
| Edge cases | Owner event timestamp truncates 7th fractional second digit or accepts naive timestamps | high | patch | Verified against `DomainSharedProjectionHistoryFingerprintBuilder.cs:45`. |
| Edge cases | Commit response skips `phase == 3` check and reads nonexistent `generation` field | high | patch | Verified against `DomainSharedProjectionRebuildResponse.cs:13-20` and `DomainSharedProjectionRebuildPhase.cs:15`. |
| Edge cases | Missing baseline `rowState`, duration, and `approvedCorrection` value checks | high | patch | Verified in `qualify_project_workflow.py:1085-1116`. |
| Edge cases | `exercised_routes` falsely includes `/project/rebuild/shared/v1` when `--shared-rebuild-url` passed with `--rebuild-hook` without events/fingerprint | medium | patch | Verified in `qualify_project_workflow.py:1160-1161`; gate on `has_http_rebuild`. |
| Edge cases | Unvalidated/unescaped `--entry-id` interpolated into submit/approve/corrections paths | medium | patch | Verified in `qualify_project_workflow.py:1219-1237`; validate `[A-Za-z0-9._-]` length 1..256 and quote in URLs. |
| Edge cases | `_http_post_json` leaves `TimeoutError`, `http.client.HTTPException`, and `OSError` uncaught | medium | patch | Verified in `qualify_project_workflow.py:130-147`; catch and convert to `QualificationFailureError("transport_error", ...)`. |
| Edge cases | `owner_events_file` parsing leaves `UnicodeDecodeError`, `KeyError`, `TypeError`, `ValueError`, `binascii.Error` uncaught | medium | patch | Verified in `qualify_project_workflow.py:1304-1312`; catch and convert to sanitized `QualificationFailureError`. |
| Edge cases | `shlex.split` on unbalanced quotes raises unhandled `ValueError` | medium | patch | Verified in `qualify_project_workflow.py:618`; catch `ValueError` and raise `QualificationUnavailableError`. |
| Edge cases | Whitespace-padded env secrets before `_load_config` and uncaught `_write_reports` in `except` handlers | high | patch | Verified in `qualify_project_workflow.py:1425-1475`; strip env tokens early and guard `_write_reports` in `except` blocks. |
| Edge cases | Unvalidated `--timeout-seconds` (<=0/NaN), non-positive minutes, or `initial_minutes == corrected_minutes` | medium | patch | Verified in `qualify_project_workflow.py:1048-1067`; validate in `_load_config` and fail closed with `QualificationUnavailableError`. |
| Edge cases | Claim check: CLI diverges from Story 6.7 wire contracts on submit, `/query`, and ledger fields | high | patch | Verified; fixed by the contract-alignment patches above. |
| Verification | CLI test suite in `scripts/` is not executed by `.github/workflows/ci.yml:100` (`unittest discover -s scripts/tests`) | high | patch | Pre-verified gap; place suite in `scripts/tests/test_qualify_project_workflow.py` and keep `scripts/test_qualify_project_workflow.py` as a thin re-export wrapper so both CI and the spec command execute it. |
| Verification | Stub server mocks away real Timesheets and EventStore wire contracts | high | patch | Pre-verified gap; enforce real C# JSON contracts in stub and add C# contract-serialization + 7-digit-tick fingerprint parity test in `IntegrationTests`. |
| Verification | Failure-detection branches in `qualify_project_workflow.py` lack unit tests (SDK `/process` leak, human-vs-SDK drift, rebuild rejection, hook failure, correction comment leak, sanitization withholding) | medium | patch | Pre-verified gap; add stub-server unit tests for all six failure branches. |
| Verification (Other) | `submit` sends `"scope"` instead of `"submissionScope"` | high | patch | Verified against `SubmitTimeEntriesForApproval.cs:8`. |
| Verification (Other) | `normalize_ledger_page` reads nonexistent JSON keys and omits `row["correction"]` | high | patch | Verified against `TimeEntryApprovalDecisionEvidence.cs`, `TimeEntryLockEvidence.cs`, `TimeEntryEventLineageItem.cs`, `ApprovedTimeLedgerRowReadModel.cs`. |
| Verification (Other) | `callerAuthority` uses `"subject"`/`"scopes"` and static `ENV_SDK_QUERY_ASSERTION` breaks `QueryCallerAuthorityBinding` | high | patch | Verified against `QueryCallerAuthority.cs` and `QueryCallerAuthorityBinding.cs`. |
| Verification (Other) | `run_http_shared_rebuild` reads nonexistent `generation`, skips `phase == 3`, and truncates 7-digit ticks | high | patch | Verified against `DomainSharedProjectionRebuildResponse.cs` and `DomainSharedProjectionHistoryFingerprintBuilder.cs`. |
| Verification (Other) | `_post_human_ledger` sends unsupported `timeEntryId` and omits `nextCursor` pagination | high | patch | Verified against `QueryApprovedTimeLedger.cs`. |
| Verification (Other) | `_load_config` omits PII/identifiers from `forbidden_values` and `_write_reports` uncaught in `except` blocks | high | patch | Verified in `qualify_project_workflow.py:1025-1036,1458,1473`. |

## Verification

**Commands:**
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` -- expected: exit 0
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false` -- expected: 0 warnings, 0 errors
- `tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests -class Hexalith.Timesheets.IntegrationTests.ProjectWorkflowQualificationTests` -- expected: all passed, 0 failed, 0 skipped
- `python3 -m unittest discover -s scripts -p "test_qualify_project_workflow.py" -v` -- expected: all passed, 0 failed
- Run all six Debug test executables individually -- expected: 0 failed (only the 5 documented skips in `IntegrationTests`)

</details>
