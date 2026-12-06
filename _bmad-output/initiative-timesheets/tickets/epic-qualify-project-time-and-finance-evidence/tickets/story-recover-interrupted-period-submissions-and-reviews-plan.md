---
title: 'Recover interrupted period submissions and reviews'
type: feature
ticket: 10
created: '2026-12-04'
status: done
baseline_revision: 'bfb193937eca5e65ac7af18e738dba0a5308ea05'
route: full
route_source: auto
risk: high
review: quick
review_source: pinned
lenses_ran: [quick]
review_loop_iteration: 0
context:
  - _bmad-output/initiative-timesheets/architecture/architecture.md
  - _bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces:** R6, R7, R13 (FR7, FR8, AD-3)

**Problem:** A period no-op can strand unapplied entry transitions. A review can also pass freshness checks with an incomplete roster, and a summary can show a grouped decision before its entry effects are proven.

**Approach:** Persist authorized whole-period intent before writing owner decisions. Resume only missing effects and report completion only from matching durable histories.

## Boundaries & Constraints

**Always:** Use EventStore for domain writes and replay. Keep entry and period decisions independent. Authorize before access or mutation, and preserve the original actor, contributor, authority, UTC instant, boundary, membership, action and reasons. Submission identity is tenant and period. Review additionally binds decision ID.

**Never:** Treat status, a no-op, current state, or summary freshness as durable completion. No direct state writes, cross-stream transaction, public transport, new topology, UI or deployed acceptance claim.

## I/O & Edge-Case Matrix

| ID | Scenario | Input / State | Expected Output / Behavior | Error Handling |
| --- | --- | --- | --- | --- |
| R6 | Invalid submission | One invalid member | Return field guidance and valid IDs | No admission or owner effects |
| R6, R7 | Incomplete new review | Missing or stale member outside selected rejection, or mismatched roster | Withhold review | No admission or owner effects |
| R6, R13 | Equivalent retry | Same authorized intent, reordered members or rejection details, later clock | Recover original facts | Reauthorize, do not re-admit |
| R7, R13 | Identity/evidence conflict | Changed intent or incompatible owner history | No replacement decision or effect | Fail closed, no completion |
| R6, R7 | Incomplete history | Period decision exists, entry effects remain | Pending and only verified entry evidence | Block dependent whole-period action |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Server/TimesheetPeriods/` is the write/read boundary. `TimesheetPeriod.Handle` and `TimeEntry.Handle` plan events. `TimesheetPeriodSummaryQueryService` gates tenant and contributor. The summary port defaults unavailable.
- In `src/Hexalith.Timesheets.Server/`, reuse `MagicLinks/AuthoritativeStreamReplay.cs`, `MagicLinks/MagicLinkDurableSubmissionService.cs`, and `TimeEntries/TimeEntryOwnerReplay.cs` for bounded workload transport and exact replay. Follow `TimeEntries/ProjectTimeEntryEventStoreReceiver.cs` for verified actor and sequence-aware replay.
- `src/Hexalith.Timesheets.Server/Runtime/` owns command discovery and DI. Add to `TimesheetsRouteCatalogDeclarations.cs` and `ServiceCollectionExtensions.cs`, and dispatch via `MagicLinkEventStoreDomainProcessor`. Composed discovery delegates to the same declarations.

## Tasks & Acceptance

**Execution:**

- [x] `src/Hexalith.Timesheets.Server/TimesheetPeriods/` — reuse validation from `TimesheetPeriodSubmissionCommandService` and `TimesheetPeriodApprovalCommandService` as planning only. Review must bind tenant, period, contributor, header and unique fresh entry summaries to the exact owner roster. Source states from owner replay and honor trusted policy/summary bindings for new admission. Validate all required decisions before emitting effects.
- [x] `src/Hexalith.Timesheets.Server/TimesheetPeriods/` and `src/Hexalith.Timesheets.Server/Runtime/` — wire a durable coordinator and typed internal admit/commit receivers into the existing keyed processor. The receiver rechecks authorization, owner binding and intent. Store expected effects and sequence fences, including evidence for pre-submitted entries. Use submit and approve wrappers and add rejection wrapper/replay support in ReadModels, Server and `src/Hexalith.Timesheets.Projections/TimeEntries/`.
- [x] `src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSummaryQueryService.cs`, both command results, `src/Hexalith.Timesheets.Contracts/Models/TimesheetPeriodSummaryReadModel.cs` and `src/Hexalith.Timesheets.Projections/TimesheetPeriods/TimesheetPeriodSummaryProjection.cs` — share reconciliation across callers, the authorized read and the new-review gate. Surface pending from admission even before a period effect. Keep projected decision evidence separate from verified whole-period state and withhold completion if authoritative evidence is unavailable.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/TimesheetPeriodRecoveryTests.cs` — fault-inject after admission and between owner writes with the EventStore actor/receiver harness. Restart over retained streams without retaining command status. Exercise the matrix and compare event identities and payloads, not just counts. Update period projection, auth, registration, and exact internal route inventory checks, including `scripts/` expectations.

**Acceptance Criteria:**

- R13 — When a valid operation is admitted, the first durable event for that operation shall record its complete intent and all expected effects before any decision or transition.
- R6, R7 — When interrupted submission, approval, or selected rejection is retried after restart and with concurrent matching calls, the histories shall contain one grouped decision and one of each required transition, with original attribution. Pre-submitted and unaffected members shall receive no new transition.
- R7, R13 — When the final exact history becomes available, authorized reads and dependent actions shall recognize completion even if an entry later changes state. A no-op or incompatible history shall not establish completion.

## Implementation Notes

- Implemented the scoped `TimesheetPeriodDurableCoordinator` and the admission/effect receivers. Internal command discovery now has twelve commands. The server still requires trusted period-policy and fresh summary bindings for new operations, and no public endpoint was added.
- The Debug/source build had zero warnings or errors. The matrix is covered by the actor-backed integration cases in `TimesheetPeriodRecoveryTests`: invalid submission, full review roster, equivalent retry, conflicting lineage and incomplete history. All 12 focused period integration cases passed when run independently; 105 focused projection cases, seven route/ingress cases, four full suites, AppHost configuration probes and Python fixture tests passed as well.
- The Aspire baseline started and stopped, but its EventStore app/sidecar exited. This is not live or deployed acceptance. Both full suites passed on the verbose rerun after earlier interrupts in large-owner rebuilds. Projections passed 839 tests. Integration ran 1,231 cases with zero failures and eight opt-in skips. Logs are retained in `.artifacts/period-recovery-tests.1Lk0rYTr/` and `.artifacts/period-recovery-broad.B7TUThV4/`.

- Fixed all seven quick-review findings. Added coverage for failed command status, same-step lineage on no-effect members, stale source cursors, opaque unreadable owner history, weekly anchor equivalence, a committed grouped no-op, and the published summary contract. Final Debug/source build had zero warnings/errors. All six full test executables exited zero (3,459 passed, eight opt-in skips), all 15 focused period tests passed, and the AppHost configuration probes passed. Final logs are under `.artifacts/period-recovery-final.6geHNvzw/`.

- Patched all five resumed review findings. The Debug/source build was clean, the 19 focused period tests passed, and all six full suites passed (3,463 passed, eight opt-in skips). AppHost configuration probes passed without starting the live topology. Logs are under `.artifacts/period-recovery-followup.S6tpv16I/`. This is not live or deployed acceptance.

## Plan Change Log

## Review Triage Log

Quick pass — 3 high, 4 medium, 0 low, 0 false, 0 maybe-false.

| Verdict | Route | Evidence |
| --- | --- | --- |
| high | patch | `MagicLinkDurableSubmissionService.DispatchScopedStepAsync` preflights a new random message ID, so a status lookup exception prevents a possible owner write. Submit the new attempt before consulting status. |
| medium | patch | `TimesheetPeriodRecovery.MatchEntry` skips lineage checks for no-effect members. A conflicting operation-linked suffix is not evidence that an unaffected owner was preserved. |
| high | patch | `TimesheetPeriodAdmissionPlanner` accepts a Fresh entry summary without comparing its source cut to the owner. Contributor confirmation can advance the stream while leaving approval, lock and correction unchanged. |
| medium | patch | `TimesheetPeriodDurableCoordinator` compares a raw anchor instead of the admitted local period. The aggregate already considers dates within that same boundary equivalent. |
| high | patch | On initial replay failure `TimesheetPeriodDurableCoordinator` distinguishes corrupt from missing history before authorizing the persisted contributor. No protected existence signal should escape that failure. |
| medium | patch | `timesheets-capture-contracts.v1.json` excludes four actual serialized summary fields behind `additionalProperties: false`. Describe the existing new fields without adding any transport. |
| medium | patch | `TimesheetPeriodRecoveryTests` skips grouped dispatch after reading its existing decision and only uses monthly periods. Add an explicit grouped no-op after interruption and a weekly recovery case. |

Resumed quick pass — 3 high, 2 medium.

| Verdict | Route | Evidence |
| --- | --- | --- |
| high | patch | R6/R7: EventStore persists empty Magic Link rejection markers. The period fold could not associate those positions with their entry, preventing review permanently. Count a marker only from its matched, tenant-scoped EventStore envelope, without mutating projected entry state. |
| high | patch | R6/R7: The summary query forwarded projected rejection reasons while their entry effects were pending or inaccessible. Withhold decision details until durable reconciliation and authorized entry coverage. |
| high | patch | R6/AD-2: Submission distinguished missing owners from owners denied by their target authorization. Map both to opaque Time Entry guidance at the durable boundary. |
| medium | patch | FR7: Sorting malformed member IDs prevented ordinary field validation. Validate malformed input without admitting it, retaining valid submission members in the response. |
| medium | patch | SM-3: The weekly case ended after submission. Run interrupted approval and selected rejection recovery for both weekly and monthly periods. |

## Design Notes

Reserve a disjoint period owner address with one submission slot and one review reserved by decision ID. Check each owner sequence in its receiver and resolve races by readback. Keep logical operation/step identity independent of ephemeral transport attempts. The entry receiver loads admitted evidence rather than trusting a supplied event. Compare typed payloads plus scoped command lineage, since an entry review carries only a decision ID. Verify already-submitted members at the admitted history cut. Share recovery and replay between both coordinators.

## Verification

- `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false`
- `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`
- `tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests -class '*TimesheetPeriod*'` — fault, restart, concurrency and legacy admission checks pass.
- Run all six built xUnit executables individually and `run-with-temp bash -c 'DOTNET_CLI_HOME="$TMPDIR/dotnet" python3 scripts/check_magic_link_apphost_guards.py --configuration-only'`. Record any runtime limitation separately from in-process evidence.

## Code Review

### 2026-12-06 (Group 1 — Production Code)

**Code review complete.** 1 `decision-needed`, 33 `patch`, 0 `defer`, 14 rejected.

- [ ] [Review][Patch] Initial `ReadPeriodAsync` EventStore outages return `Unavailable` (corrupt journals stay opaque) and missing tenant/actor use `MissingTenant`/`UnknownUser` (resolved from Decision — Option 1) [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:87-110]
- [ ] [Review][Patch] `TimesheetPeriodEventStoreReceiver` unconditionally enables `IsProjectWorkflow = true` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodEventStoreReceiver.cs:73,104]
- [ ] [Review][Patch] Cross-contributor period existence oracle in `TimesheetPeriodDurableCoordinator.ExecuteAsync` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:114-127]
- [ ] [Review][Patch] Concurrent admission by another contributor discloses `Conflict` without contributor re-authorization [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:159-170]
- [ ] [Review][Patch] `TimesheetPeriodRecovery.ReconcileAsync` leaks entry `Conflict` before target authorization [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodRecovery.cs:72-84]
- [ ] [Review][Patch] Whole-period submission omits `catalog.ProjectPolicy` allowlist check and `selected.Scope == state.ActivityTypeScope` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSubmissionCommandService.cs:264-309]
- [ ] [Review][Patch] Transient status-poll failures abort `DispatchScopedStepAsync` before `IsRetryableGatewayFailure` [src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:776-786]
- [ ] [Review][Patch] Silent `Allowed` + `NotAdmitted` fallback when `PlanAsync` denies an unaffected selective-rejection entry [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodAdmissionPlanner.cs:145-150]
- [ ] [Review][Patch] `ResumeAsync` lets `ReadEntryAsync` faults escape to `ExecuteAsync` catch, discarding `liveAuthority` and verified entries [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:197-201]
- [ ] [Review][Patch] `ResumeAsync` returns stale `Pending` when grouped period write no-ops after concurrent entry fault [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:240-245]
- [ ] [Review][Patch] Contradictory `Approved`/`Completed` summary with null `PeriodDecision` when current `owner.State` fails `AuthorizeEntryAsync` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSummaryQueryService.cs:136-153]
- [ ] [Review][Patch] `TimesheetPeriodSummaryQueryService` runs two separate entry-read passes with snapshot skew when `journal.Review` exists [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSummaryQueryService.cs:128-137]
- [ ] [Review][Patch] `TimesheetPeriodSummaryQueryService` masks review `Conflict` behind submission `Pending`/`Unavailable` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSummaryQueryService.cs:144-145]
- [ ] [Review][Patch] `TimesheetPeriodSummaryProjection.Project` defaults `SubmissionStatus` and `ReviewStatus` to `NotAdmitted` instead of `Unavailable` [src/Hexalith.Timesheets.Projections/TimesheetPeriods/TimesheetPeriodSummaryProjection.cs:114-133]
- [ ] [Review][Patch] `TimesheetPeriodJournal.Decode<T>` checks `SerializationFormat == "json"` case-sensitively [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodJournal.cs:202-205]
- [ ] [Review][Patch] `TimesheetPeriodJournal.Fold` throws `NullReferenceException` on explicit JSON `null` properties, misclassified as `Unavailable` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodJournal.cs:78-112]
- [ ] [Review][Patch] `TimesheetPeriodJournal` accepts empty roster or empty `RejectedEntries` lists [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodJournal.cs:156-160]
- [ ] [Review][Patch] `TimesheetPeriodSubmissionCommandService.PlanAsync` strips `null` entry IDs before `TimesheetPeriod.Handle` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSubmissionCommandService.cs:68-87]
- [ ] [Review][Patch] `HasExactSummary` and `TimesheetPeriodAdmissionPlanner` throw on null summary fields/items [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodApprovalCommandService.cs:372-393]
- [ ] [Review][Patch] Missing structured `LoggerMessage` diagnostics across new period orchestration and recovery components [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:106]
- [ ] [Review][Patch] `ProjectTimeEntryWorkflowSubmission` omits reserved `period-workflow-` prefix guard before dispatch (and lacks test) [src/Hexalith.Timesheets.Server/TimeEntries/ProjectTimeEntryWorkflowSubmission.cs:26-34]
- [ ] [Review][Patch] Verification gap: `TimeEntryEvidenceProjectionHandler` decoding of `StoredTimeEntryRejected` is untested [src/Hexalith.Timesheets.Projections/TimeEntries/TimeEntryEvidenceProjectionHandler.cs:742-743]
- [ ] [Review][Patch] Verification gap: `AdmitTimesheetPeriodOperation` and `CommitTimesheetPeriodEffect` idempotency adapters are untested [src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs:80-81]
- [ ] [Review][Patch] Verification gap: disjoint `period-workflow-` stream isolation guard in `MagicLinkEventStoreDomainProcessor` is untested [src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:121-125]
- [ ] [Review][Patch] Verification gap: Project/Work authorization denial in `TimesheetPeriodRecovery.AuthorizeEntryAsync` is untested [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodRecovery.cs:41-57]
- [ ] [Review][Patch] Verification gap: denied or revoked approval authority during review recovery is untested [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:131-139]
- [ ] [Review][Patch] Verification gap: `TimesheetPeriodSummaryProjection.RejectionOwner` provenance and reason-free checks have no negative tests [src/Hexalith.Timesheets.Projections/TimesheetPeriods/TimesheetPeriodSummaryProjection.cs:136-163]
- [ ] [Review][Patch] Verification gap: fail-closed `UnavailableTimesheetPeriodPolicyProvider` default is not exercised at submission time [src/Hexalith.Timesheets.Server/TimesheetPeriods/UnavailableTimesheetPeriodPolicyProvider.cs:9-10]
- [ ] [Review][Patch] Verification gap: `TimesheetPeriodSummaryQueryService` 2-arg constructor and unadmitted/mismatched projection withholding are untested [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSummaryQueryService.cs:18-23]
- [ ] [Review][Patch] `TimesheetPeriodSummaryProjection.Project` attaches `"entry:<seq>"` cursor on `Rebuilding`/`Unavailable` checkpoints [src/Hexalith.Timesheets.Projections/TimesheetPeriods/TimesheetPeriodSummaryProjection.cs:106]
- [ ] [Review][Patch] `TimesheetPeriodSummaryProjection.RejectionOwner` omits payload-protection metadata check and exception normalization [src/Hexalith.Timesheets.Projections/TimesheetPeriods/TimesheetPeriodSummaryProjection.cs:136-163]
- [ ] [Review][Patch] `TimesheetPeriod.ValidatePeriodRejection` suppresses `distinct` error when a `null` entry is present [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriod.cs:335]
- [ ] [Review][Patch] `TimesheetPeriodApprovalCommandService.HasExactSummary` allows contradictory `PeriodState` and non-empty `BlockingGuidance` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodApprovalCommandService.cs:376-379]
- [ ] [Review][Patch] `TimesheetPeriodLineage.IsPeriodOwner` lacks null guard for deserialized `CommandEnvelope.AggregateId` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodLineage.cs:22]

#### Rejected

- `false` — `EventStoreTimesheetPeriodActivityCatalogReader` calling `LoadCatalogForTenantAsync`: `TenantActivityTypeCatalogProjectionHandler` intentionally stores tenant-scoped items plus `ProjectPolicy` (matching `ProjectTimeEntryEventStoreReceiver`); hosts needing Project-scoped catalog items provide a custom `ITimesheetPeriodActivityCatalogReader`.
- `false` — Orthogonal entry events before commit stranding period in `Conflict`: pinning `ExpectedSequence` before commit is the explicit optimistic concurrency fence required by AD-3 and the approved plan; post-commit events are already tolerated.
- `false` — Reviewing while submission is incomplete reporting `Pending`: AC4 explicitly requires dependent actions to see the period operation as pending, and `TimesheetPeriodRecoveryTests.cs:135` asserts `Pending`.
- `false` — `TimesheetPeriodSummaryQueryService` withholding `ProjectedPeriodDecision`: intentional per prior security fix (`06f1584`) to avoid exposing unverified/unauthorized rejection reasons, while `TimesheetPeriodSummaryProjection` populates it on the raw projection.
- `false` — `Withhold` keeping `ProjectionFreshness` as `Fresh`: intentional separation of projection freshness from authoritative `SubmissionStatus`/`ReviewStatus`, asserted in `TimesheetPeriodRecoveryTests.cs:480-485`.
- `false` — `TimesheetPeriodSummaryProjection` contiguity not checking `EventLineage`: `OwnerOf` intentionally counts non-display transitions omitted from `EventLineage`, and `TimesheetPeriodAdmissionPlanner` cross-checks exact owner state via `TimeEntryOwnerReplay.Fold(requireExactEvidence: true)`.
- `false` — Missing `TimesheetPeriodSummaryProjectionHandler` / concrete reader / HTTP endpoints / client methods: explicitly excluded by the plan's frozen Boundaries & Constraints ("No ... public transport, new topology, UI") and Code Map.
- `false` — Deleting `HasFreshProjection` blocking unsubmitted `periodState == null` with `not-fresh`: a legitimate fresh summary cannot exist for an unsubmitted period; failing closed on owner mismatch is required by AD-3.
- `false` — Group 1 diff having zero test files: expected artifact of chunking Group 1 (`src/`) ahead of Group 2 (`tests/`).
- `false` — Existing Story 2.7/2.8 command services remaining stateless planners: explicitly required by the plan's Tasks.
- `false` — Downstream entry-level readers not consulting `TimesheetPeriodRecovery`: consistent with AD-3 and R7 (entry and period decisions remain independent).
- `false` — Retry actor identity binding original `Actor` in canonical intent: explicitly required by AD-3 and the approved plan.
- `false` — Receiver refusals returning `DomainResult.NoOp()` and post-admission conflicts surfacing as `TimesheetPeriodOperationStatus.Conflict`: explicitly mandated by the plan's Design Notes and Boundaries.
- `false` — Intent-alignment non-host surface observation (merged with missing HTTP/projection handler scope boundary): explicitly excluded by the plan's frozen Boundaries & Constraints.

### 2026-12-06 (Group 2 — Tests, Scripts, Docs & Plan)

**Code review complete.** 0 `decision-needed`, 6 `patch`, 1 `defer`, 14 rejected (5 false/out-of-scope + 9 already tracked under Group 1).

- [x] [Review][Patch] `TimesheetPeriodDurableCoordinator` and `TimesheetPeriodAdmissionPlanner` return raw denied authorization/authority `Reason` strings unsanitized [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:96-138]
- [x] [Review][Patch] `TimesheetPeriodRecoveryFixture` derives verified actor from payload and has brittle replay/projection helpers [tests/Hexalith.Timesheets.IntegrationTests/TimesheetPeriodRecoveryFixture.cs:58,130-134,201-214]
- [x] [Review][Patch] `FinanceReceiptActorGateway.LoseAcknowledgement` blocks readback and post-commit lost acknowledgement is untested [tests/Hexalith.Timesheets.IntegrationTests/FinanceReceiptActorGateway.cs:91,130]
- [x] [Review][Patch] `TimesheetPeriodRecoveryTests` omits concurrent admission/grouped-commit, receiver-invariant, monthly submission, review no-op, cross-action conflict, and unfit-summary cases [tests/Hexalith.Timesheets.IntegrationTests/TimesheetPeriodRecoveryTests.cs:1]
- [x] [Review][Patch] `RuntimeRegistrationTests` checks coordinator descriptor lifetime only and omits receiver and period-port registration checks [tests/Hexalith.Timesheets.Server.Tests/RuntimeRegistrationTests.cs:540-546]
- [x] [Review][Patch] Incomplete summary-shape assertions across `ApproveOrRejectTimesheetPeriodE2ETests`, `TimesheetPeriodSummaryProjectionTests`, and `TimeCaptureContractTests` [tests/Hexalith.Timesheets.IntegrationTests/ApproveOrRejectTimesheetPeriodE2ETests.cs:162]
- [x] [Review][Defer] `AGENTS.md`, `CLAUDE.md`, and `.github/copilot-instructions.md` still state `10 commands` instead of `12 commands` [AGENTS.md:115] — deferred: edits agent-context files (`bmad:context` managed block; refresh via `bmad-project-context`).

#### Rejected

- `false` — Group 2 patch has zero `src/` files: expected artifact of chunking Group 2 to tests, scripts, docs, and plan.
- `false` — No HTTP endpoints, named period projection handler, or live Dapr/Aspire runtime test: explicitly excluded by the plan's frozen Boundaries & Constraints ("No ... public transport, new topology, UI or deployed acceptance claim").
- `false` — Downstream entry-level readers (`ApprovedTimeLedger`, `ApprovedTimeExportService`, `TimeEntryEvidenceQueryService`) do not consult period reconciliation: consistent with AD-3 and R7 (entry and period decisions remain independent).
- `false` — Single-review ceiling per `TimesheetPeriodId` and `DomainResult.NoOp()` receiver refusals: consistent with `TimesheetPeriod.Handle` terminal-state semantics and the plan's Design Notes.
- `false` — Legacy `TimesheetPeriodSubmissionCommandService`/`TimesheetPeriodApprovalCommandService` remain public planners: explicitly required by the plan's Tasks.
- `duplicate` (9 items) — Findings already recorded as `[Review][Patch]` under Group 1 (`StoredTimeEntryRejected` projection handler test, `CreateIntent` idempotency adapters, `period-workflow-` processor isolation guard, `ProjectTimeEntryWorkflowSubmission` `IsPeriodOwner` guard, revoked approval authority during review recovery, `RejectionOwner` negative tests, `UnavailableTimesheetPeriodPolicyProvider` submission test, `TimesheetPeriodSummaryQueryService` 2-arg/unadmitted/withholding tests, and contradictory `Approved`/`Completed` summary on unauthorized current `owner.State`).

### 2026-12-06 (Group 1 — TimesheetPeriods Post-Hardening)

**Code review complete.** 0 `decision-needed`, 22 `patch`, 0 `defer`, 16 rejected.

- [ ] [Review][Patch] Entry effect commits bypass exact-evidence replay, stream-integrity validation, ambiguous terminal-history checks, and duplicate-step checks [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodEventStoreReceiver.cs:162-169]
- [ ] [Review][Patch] `TimesheetPeriodEventStoreReceiver.CommitAsync` omits the submission-completion prerequisite guard on review commits [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodEventStoreReceiver.cs:141-158]
- [ ] [Review][Patch] Missing stream-readback retry/polling after `DispatchAsync` turns brief visibility lag into premature `Unavailable` or abandoned `Pending` resumption [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:182-202]
- [ ] [Review][Patch] Missing null payload/member guards and loose command-type fallback in `TimesheetPeriodEventStoreReceiver` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodEventStoreReceiver.cs:49-115]
- [ ] [Review][Patch] `TimesheetPeriodJournal.FoldCurrent` lacks null guards on `Events`/`Metadata` and omits blank/duplicate `MessageId` validation [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodJournal.cs:50-66]
- [ ] [Review][Patch] `TimesheetPeriodApprovalCommandService` throws `NullReferenceException` on null decision ID and returns mismatched `PeriodResult` vs `BlockingGuidance` on null `RejectedEntries` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodApprovalCommandService.cs:99,172-176,202]
- [ ] [Review][Patch] Uncached duplicate roster reads in `TimesheetPeriodAdmissionPlanner.PlanAsync` and `TimesheetPeriodDurableCoordinator.ExecuteAsync` double gateway I/O and introduce TOCTOU / snapshot skew [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodAdmissionPlanner.cs:113-130]
- [ ] [Review][Patch] `Unavailable` review reconciliation is downgraded to `Pending` when prerequisite submission is `Pending` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSummaryQueryService.cs:157-159]
- [ ] [Review][Patch] Verification gap: review admission is not tested against a pending submission after the grouped submission write [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodAdmissionPlanner.cs:113-126]
- [ ] [Review][Patch] Verification gap: current-target disclosure guard in `TimesheetPeriodRecovery.ReconcileAsync` is unpinned for commands and projection-read conflicts [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodRecovery.cs:103-114]
- [ ] [Review][Patch] Verification gap: `TimesheetPeriodEventStoreReceiver.CommitAsync` review-authority and entry-scope revalidation is unverified on direct workload commits [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodEventStoreReceiver.cs:134-169]
- [ ] [Review][Patch] Verification gap: `TimesheetPeriodApprovalCommandService.HasExactSummary` entry-state parity and tenant/review-state checks have no failing test [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodApprovalCommandService.cs:71,166,369-400]
- [ ] [Review][Patch] Verification gap: `TimesheetPeriodRecovery.MatchEntry` duplicate step-correlation check on affected entries is untested [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodRecovery.cs:211-213]
- [ ] [Review][Patch] Verification gap: `TimesheetPeriodSubmissionCommandService.PlanAsync` period-level authorization denial sanitization is untested on direct callers [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSubmissionCommandService.cs:64-67]
- [ ] [Review][Patch] Verification gap: `TimesheetPeriodDurableCoordinator.ExecuteAsync` review-conflict precedence over prior submission unavailability is untested on command retries [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:218-235]
- [ ] [Review][Patch] Verification gap: reserved or invalid entry owner IDs in `SubmitTimesheetPeriod` are untested on period submission [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodAdmissionPlanner.cs:198-199]
- [ ] [Review][Patch] Post-admission `ReadPeriodAsync` outage during review drops resolved `liveAuthority` to `null` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:188-191]
- [ ] [Review][Patch] Null `TimesheetPeriodId` or `TimesheetPeriodApprovalDecisionId` on `ApproveAsync`/`RejectAsync` omits field-validation rejection on `PeriodResult` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodDurableCoordinator.cs:130-133,159-163]
- [ ] [Review][Patch] `TimesheetPeriodRecovery.MatchEntry` does not verify `PreSubmitted` is the latest submission establishing `cut` [src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodRecovery.cs:182-195]
- [ ] [Review][Patch] `PeriodRecoveryDiagnostics.IsMalformedReplay` omits `FormatException`, `NotSupportedException`, and `EventPayloadEvolutionException` [src/Hexalith.Timesheets.Server/TimesheetPeriods/PeriodRecoveryDiagnostics.cs:14-17]
- [ ] [Review][Patch] `EventStoreTimesheetPeriodActivityCatalogReader.ReadAsync` lacks `ArgumentNullException.ThrowIfNull(context)` [src/Hexalith.Timesheets.Server/TimesheetPeriods/EventStoreTimesheetPeriodActivityCatalogReader.cs:12-15]
- [ ] [Review][Patch] Incomplete or misordered XML documentation on newly introduced internal records, `TimesheetPeriodSummaryQueryOutcome`, and `CommitTimesheetPeriodEffect` [src/Hexalith.Timesheets.Server/TimesheetPeriods/CommitTimesheetPeriodEffect.cs:12-13]

#### Rejected

- `false` — Orthogonal entry events before commit wedging a period in `Conflict`: pinning `ExpectedSequence` before commit is the explicit optimistic concurrency fence required by AD-3 and the plan's Design Notes; post-commit events are already tolerated.
- `false` — Corrupt/legacy period journals returning `NotAdmitted`/`NotFoundOrDenied`: intentional anti-oracle decision resolved in prior review Option 1 and explicitly asserted by `GatewayReplayUsesReasonCodesAndStatusToKeepKnownCorruptionOpaque`.
- `false` — `Withhold` keeping `ProjectionFreshness` as `Fresh`: intentional separation of projection freshness from authoritative `SubmissionStatus`/`ReviewStatus`, asserted in `FreshProjectionCannotReplaceUnavailableOwnerEvidence`.
- `false` — `ProjectedPeriodState` exposing `Submitted` when `matchesHeader` is true: intentional separation of projected header state from verified `PeriodState` (`Unknown`) and `SubmissionStatus`, asserted at `TimesheetPeriodRecoveryTests.cs:1232`.
- `false` — `DisclosableStatus` handling non-disclosable entries inconsistently between `Completed` and `Pending`: when `MatchEntry` returns `Pending`, `history.LongLength == effect.ExpectedSequence` so `current == cut` and `canDisclose` is always `true`; keeping an authorized sibling's missing effect visible as `Pending` while withholding whole-period `Completed` is consistent.
- `false` — Actor-bound resumption preventing another actor from finishing a `Pending` period: explicitly required by AD-3, the frozen plan Boundaries & Constraints, and asserted in `TimesheetPeriodRecoveryTests.cs:895`.
- `false` — Policy unavailability using `Unknown` category / leaking raw copy: `TimesheetsAuthorizationDecision.Denied(string)` already uses `UnconfiguredPolicy`, the copy is a static non-secret Timesheets literal, and `NotAdmitted` accurately reflects no admission.
- `false` — Non-freshness review admission blockers returning `projectionFreshness`/`not-fresh`: intentional low-disclosure generic guidance paired with distinct `RecoveryStatus`, asserted by `StableDenialAndMissingMemberGetTheSameGenericReviewFreshnessGuidance`.
- `false` — `PreSubmitted` not preventing cross-period inclusion: AD-3 permits already-`Submitted` entries without emitting a duplicate transition and does not forbid referencing an entry previously submitted under another period (e.g., an unaffected `Submitted` member of a selectively rejected terminal period).
- `false` — Uncanonicalized `ValidTimeEntryIds` on submission: intentional caller-order echo matching `TimesheetPeriodSubmissionCommandService` and asserted at `TimesheetPeriodRecoveryTests.cs:885-886`.
- `false` — Cross-contributor `TimesheetPeriodId` existence oracle in `ExecuteAsync`: valid `SubmitAsync` on an absent period must succeed while foreign-owned periods must refuse without disclosing owner or `Conflict`; exact opaque `NotAdmitted`/`PeriodResult == null` response is asserted by `FirstReadAndRacingForeignAdmissionDoNotDiscloseItsContributorOrConflict`.
- `false` — Receiver admission `DomainResult.NoOp()` returning `Unavailable`: by design, refusals leave no events and `DispatchAsync` never infers outcome from transport status; `Unavailable` signals an unconfirmed attempt that can safely retry.
- `false` — Unguarded `summaries.ReadAsync` in `TimesheetPeriodAdmissionPlanner`: caught by `ExecuteAsync`/`ProcessAsync` and mapped fail-closed to `Unavailable`/`NoOp()`.
- `false` — Reading B (HTTP endpoints, concrete providers, named `timesheet-period-summary` projection handler, live Dapr/EventStore restart): explicitly excluded by the plan's frozen Boundaries & Constraints.
- `false` — Reading C (downstream entry-level consumers and legacy command planners consulting `TimesheetPeriodRecovery`): consistent with AD-3/R7 independent entry and period decisions and the plan's Tasks.
- `false` — Reading D2 (multiple sequential reviews per `TimesheetPeriodId`): consistent with `TimesheetPeriod.ValidateDecision` terminal-state semantics and the plan's Design Notes.
