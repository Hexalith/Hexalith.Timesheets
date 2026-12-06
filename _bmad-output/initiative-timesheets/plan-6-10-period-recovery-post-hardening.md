---
title: Close the post-hardening period recovery findings
type: bugfix
ticket: 10
created: '2026-12-06'
status: built
baseline_revision: '6eaa9bee2ab4de996dcf6b69b8fafda015835009'
route: full
route_source: auto
risk: high
review: quick
review_source: pinned
lenses_ran: [quick]
review_loop_iteration: 0
context:
  - AGENTS.md
  - _bmad-output/initiative-timesheets/architecture/architecture.md
  - _bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces:** R6, R7, R13 (FR7, FR8, AD-3)

**Problem:** A period effect can pass the workload receiver with weaker owner evidence than recovery demands. A brief readback delay can also stall an otherwise valid retry, and status or validation results do not always reflect what is known.

**Approach:** Require the same exact owner proof before writing and before reporting completion. Resolve the 22 findings in the [post-hardening review](tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-recover-interrupted-period-submissions-and-reviews-plan.md#2026-12-06-group-1--timesheetperiods-post-hardening) against the current code.

## Boundaries & Constraints

**Always:** Persist through EventStore. Reauthorize at each boundary, retain original admitted attribution, and preserve the sequence fence and separate entry and period decisions.

**Never:** Substitute a projection, dispatch status, or no-op for owner proof. No public routes, new event schemas, deployment work, or changes to the completed ticket and its plans.

## I/O & Edge-Case Matrix

| ID | Scenario | Input / State | Expected Output / Behavior | Error Handling |
|---|---|---|---|---|
| R6, R13 | Direct workload effect | Invalid envelope or owner cut, pending prerequisite, or revoked authority or target access | No new owner event | Opaque no-op |
| R6, R7 | Post-dispatch readback | Delayed visibility or transient outage | Recover matching owner evidence within a bound without redispatch | Retain authorized partial evidence and respect cancellation |
| R7, R13 | Reconciliation | Duplicate step, stale prior submission proof, or changed target | Withhold unsupported completion and unauthorized details | Preserve independently authorized conflict or unavailability |
| R6 | Review validation | Missing IDs or selections, stale or contradictory summary | Consistent field or freshness guidance | No admission or owner effects |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Server/TimesheetPeriods/` owns the journal, receiver, planners, coordinator, reader and recovery. `ReconcileAsync` already takes an owner-observation delegate. `TimesheetPeriodLineage` defines reserved addresses and step keys.
- `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryOwnerReplay.cs` supports exact folds. `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs` owns polling options and transient gateway classification.
- `tests/Hexalith.Timesheets.IntegrationTests/TimesheetPeriodRecoveryTests.cs` and `TimesheetPeriodRecoveryFixture.cs` offer actor-backed histories and readback hooks. `tests/Hexalith.Timesheets.Server.Tests/TimesheetPeriodAuthorizationTests.cs` exercises direct planners.

## Tasks & Acceptance

**Execution:**

- [x] `src/Hexalith.Timesheets.Server/TimesheetPeriods/{TimesheetPeriodEventStoreReceiver,TimesheetPeriodJournal,TimesheetPeriodRecovery,PeriodRecoveryDiagnostics}.cs` — accept only the two expected command types and well-formed intent. Validate contiguous, scoped actor cuts with nonblank unique message IDs. Require exact entry replay and a pending match at the expected fence. Prove full submission before the grouped review write, then require that grouped decision and local submission proof before an entry review write. Match pre-submitted evidence to the latest submission at the cut. Classify known decode and evolution failures as malformed, not outages.
- [x] `src/Hexalith.Timesheets.Server/TimesheetPeriods/{TimesheetPeriodDurableCoordinator,TimesheetPeriodAdmissionPlanner,TimesheetPeriodSummaryQueryService}.cs` — bound post-dispatch readback using existing polling settings. Reuse an owner observation across prerequisite and review checks within each read-only phase, not across dispatch or receiver reauthorization. Preserve safe live authority on transport failure, authorized conflict over uncertainty, and review unavailability over pending. Keep corrupt evidence opaque.
- [x] `src/Hexalith.Timesheets.Server/TimesheetPeriods/{TimesheetPeriodApprovalCommandService,TimesheetPeriodDurableCoordinator,EventStoreTimesheetPeriodActivityCatalogReader}.cs` — return aligned field validation for missing review IDs and selections after authorization, reject null catalog context, and complete XML documentation on the reviewed period records and query outcome.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/TimesheetPeriodRecoveryTests.cs` — assert unchanged histories for invalid direct calls, invalid or reserved entry IDs, and review after a grouped submission with a missing entry effect. Exercise all three readback stages, duplicate step lineage, stale pre-submitted evidence, authority and target revocation, conflict precedence, and single-cut observation. `tests/Hexalith.Timesheets.Server.Tests/TimesheetPeriodAuthorizationTests.cs` — pin review summary state and tenant parity, malformed review input, and safe direct period-denial copy. Record disposition and evidence for each finding here.

**Acceptance Criteria:**

- R6, R13 — When a complete authorized review follows a verified submission, retry shall commit exactly one grouped decision and one transition per affected entry, with original attribution.
- R6, R13 — When any required owner proof or current authorization is missing at commit, the receiver shall leave the owner history unchanged.
- R7 — When full proof is unavailable, commands and summaries shall withhold whole-period completion and retain only independently verified, authorized evidence.

## Implementation Notes

The pre-edit AppHost started, but `aspire wait eventstore --non-interactive --apphost src/Hexalith.Timesheets.AppHost/Hexalith.Timesheets.AppHost.csproj` exited 18 and `aspire describe` showed the EventStore project exited 1. The AppHost stopped successfully. This is not live or deployed qualification. Logs are under `.artifacts/period-recovery-post-hardening-baseline/`.

## Plan Change Log

## Review Triage Log

The finding numbers follow the linked 2026-12-06 post-hardening review. Evidence is local to the source build and actor-backed tests.

| # | Disposition | Evidence |
|---|---|---|
| 1 | Fixed exact local effect replay, including ambiguous terminal and duplicate-step rejection. | `DirectEntryCommitRejectsAnInexactActorCut` |
| 2 | Fixed grouped review prerequisite and entry-local submission proof. | `DirectReviewEffectsRequireCompleteSubmissionLiveAuthorityAndLocalSubmissionLineage` |
| 3 | Fixed bounded polling for admission, grouped and entry owner readback without redispatch. | `PostDispatchReadbackRetriesDelayedVisibilityAndTransientOutageWithoutRedispatch`, `ReadbackPollingStopsOnCallerCancellationWithoutRedispatch` |
| 4 | Fixed exact command type and nonnull, single-action envelope validation. | `DirectMalformedPeriodCommandsDoNotChangeEitherOwner` |
| 5 | Fixed shared period and entry actor-cut validation of scope, sequence, and unique, nonblank message IDs. | `DirectEntryCommitRejectsAnInexactActorCut`, `JournalRejectsMalformedAdmissionsWithoutConfusingThemWithOutage` |
| 6 | Fixed direct review validation before entry planning. | `DirectReviewReturnsAlignedFieldGuidanceForMalformedInput` |
| 7 | Fixed duplicate reads within a read-only phase, with a fresh observation across dispatch. | `ReviewPlannerUsesOneCutPerEntryAndReceiverReadsFreshEvidence`, `SummaryUsesOneCutPerEntryAndDoesNotMaskAuthorizedReviewConflict` |
| 8 | Fixed review unavailability taking precedence over a pending submission. | `DirectReviewEffectsRequireCompleteSubmissionLiveAuthorityAndLocalSubmissionLineage` |
| 9 | Pinned review admission refusal after an incomplete grouped submission. | `PendingSubmissionPreventsReviewAdmissionEvenAfterGroupedSubmission` |
| 10 | Pinned current-target authorization for command and summary conflicts. | `CompletedRejectionIsWithheldWhenTheCorrectedTargetIsNoLongerDisclosable`, `EntryConflictRequiresTheCurrentProjectOrWorkGrant` |
| 11 | Pinned direct workload review-authority and entry-target revocations. | `DirectReviewEffectsRequireCompleteSubmissionLiveAuthorityAndLocalSubmissionLineage` |
| 12 | Pinned tenant, review-state, approval-state, correction-state, and lock-state summary parity. | `PeriodReviewRequiresFreshSummaryParityWithTheTenantAndOwnerStates` |
| 13 | Pinned duplicate lineage on an affected entry, both at commit and at recovery. | `DirectEntryCommitRejectsAnInexactActorCut`, `CompletedRejectionIsWithheldWhenTheCorrectedTargetIsNoLongerDisclosable` |
| 14 | Pinned safe denial copy for a direct submission planner caller. | `DirectPeriodSubmissionDenialUsesSafeCopyBeforePlanningEntries` |
| 15 | Pinned authorized review conflict over an unavailable prior submission on command retry. | `SummaryUsesOneCutPerEntryAndDoesNotMaskAuthorizedReviewConflict` |
| 16 | Pinned invalid and reserved entry addresses before gateway access or admission. | `InvalidOrReservedEntryAddressesCannotAdmitOrWrite` |
| 17 | Fixed loss of allowed live authority during an unconfirmed admission readback. | `ReviewAdmissionReadbackKeepsOnlySafeAttributionOnFailure` |
| 18 | Fixed missing review identity and selection guidance in the durable coordinator. | `DurableReviewReturnsFieldGuidanceForMissingIdsAndSelectionsAfterAuthorization` |
| 19 | Fixed stale pre-submitted evidence by matching the latest submission at the exact cut. | `PreSubmittedProofMustNameTheLatestSubmissionAtTheAdmittedCut` |
| 20 | Fixed classification of format, serialization, and evolution errors as opaque malformed replay. | `ReviewAdmissionReadbackKeepsOnlySafeAttributionOnFailure` |
| 21 | Fixed the null context guard on activity-catalog reads. | `PeriodActivityCatalogReaderRejectsNullContext` |
| 22 | Completed parameter, method and outcome XML documentation without changing serialized shapes. | Source review and warnings-as-errors build. |

Independent quick review — 2 high, 3 medium, 0 low, 0 false, 0 maybe-false.

| Verdict | Route | Evidence |
|---|---|---|
| High | Patch | The durable coordinator currently reads a period before validating a malformed review and returns different field guidance for missing and denied contributors. Input-only errors can be checked uniformly after the tenant gate, before an owner read. |
| Medium | Patch | Grouped readback stops when a clean entry observation lags its known fence. The reconciliation path sees no historical cut and marks this nonretryable even though the same situation is explicitly polled after an entry write. |
| High | Patch | Entry readback can return original authority after the contributor gate has revoked access. Unlike successful grouped readback, neither entry readback nor the grouped outage fallback enforces the period contributor gate before disclosing attribution. |
| Medium | Patch | The final read-only reconciliation retains only the last entry observation. A retryable reread fault on an earlier entry can discard proof already verified in the same call. Preserve authorized partial proof without treating it as fresh proof of whole-period completion. |
| Medium | Patch | The malformed admission test uses an owner already at sequence 1, which refuses admission regardless of shape. The unsupported command type also takes an outer fallback. Exercise malformed intent at the eligible fence and hit the receiver type check directly. |

Patched all five findings. Malformed reviews use input-only guidance before owner I/O. Grouped readback recognizes an authorized unchanged prefix of a known cut as lag. The coordinator rechecks contributor access before reporting post-dispatch attribution or effects, including on an outage. A verified sibling can survive a transient reread fault only after reauthorization and never contributes to completion. The direct receiver tests now use eligible fences and known-good controls.

## Design Notes

Share actor-cut validation and reconciliation. Use exact supplied history for the active actor and refuse a snapshot-only or incomplete cut. Do not have entry commits enter sibling actors. Poll exact history only after dispatch and stop on authoritative conflict, malformed evidence, denial, or cancellation.

## Verification

- `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false`
- `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`
- Run `-class '*TimesheetPeriod*'` in the built Integration and Server xUnit executables, then run all six executables individually. Record any exact restore blocker and opt-in skips separately from executed tests.
- `run-with-temp bash -c 'DOTNET_CLI_HOME="$TMPDIR/dotnet" python3 scripts/check_magic_link_apphost_guards.py --configuration-only'`

### Focused verification results

- The default restore exited 1 with `NU1109` in `Hexalith.Parties.Contracts`. Its resolved `Hexalith.EventStore.Contracts 6.0.0` requires `Hexalith.Commons.UniqueIds >= 3.0.5`, but the central graph selected `3.0.4`.
- The matching Debug/source solution restore and warnings-as-errors build passed using the catalog's existing command-line override `-p:HexalithCommonsVersion=3.0.6`. No dependency configuration changed.
- The final focused Integration run passed 107 of 107 tests, and the final focused Server run passed 49 of 49. Neither focused lane skipped tests. The AppHost configuration-only probes and `git diff --check` passed.
- All focused logs are under `.artifacts/period-recovery-post-hardening-verification/`. This is actor-backed and configuration-only verification. It does not qualify a live Dapr/EventStore runtime or a deployed environment.

### Full verification and matrix audit

- All six suites exited zero on the implemented source (3,613 passed, eight opt-in integration skips). Logs are in `.artifacts/period-recovery-post-hardening-verification/full/`.
- Direct workload effect — `DirectEntryCommitRejectsAnInexactActorCut` and `DirectReviewEffectsRequireCompleteSubmissionLiveAuthorityAndLocalSubmissionLineage` checked retained owner histories.
- Readback — `PostDispatchReadbackRetriesDelayedVisibilityAndTransientOutageWithoutRedispatch`, `ReadbackPollingStopsOnCallerCancellationWithoutRedispatch`, and `InterruptedReviewRetainsSiblingProofAndOriginalAttributionAcrossFaultAndRevocation` verified the delay, cancellation, and partial-proof branches.
- Reconciliation — `PreSubmittedProofMustNameTheLatestSubmissionAtTheAdmittedCut` and `CompletedRejectionIsWithheldWhenTheCorrectedTargetIsNoLongerDisclosable` verified duplicate lineage, stale submission evidence, and withheld conflict details.
- Review validation — `DurableReviewReturnsFieldGuidanceForMissingIdsAndSelectionsAfterAuthorization`, `ReviewCannotAdmitAgainstMalformedBlockedOrDeniedRosterEvidence`, and `PeriodReviewRequiresFreshSummaryParityWithTheTenantAndOwnerStates` passed without admitting invalid requests.

### Verification after review patches

- The aligned Debug/source restore and warnings-as-errors build passed again with `-p:HexalithCommonsVersion=3.0.6`. The configuration-only AppHost probes and `git diff --check` passed.
- All 116 focused Integration and 49 focused Server tests passed. The added cases pin missing-versus-denied malformed review parity, short roster readback, revocation during visible or failed readback, and retention only on transient sibling read failures.
- All six full suites exited zero on the patched source (3,622 passed, eight opt-in integration skips). Final logs are under `.artifacts/period-recovery-post-hardening-verification/final/`. No live or deployed qualification is claimed.
