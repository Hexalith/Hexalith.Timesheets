---
title: Close the period recovery review findings
type: bugfix
ticket: 10
created: '2026-12-06'
status: built
baseline_revision: '5eb3cf92b909c32c52c4bcbd1a5be8fe3896e3f6'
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

**Problem:** Story 6.10 shipped durable recovery, but its Production Code review checklist remains open. The retry path still distinguishes some inaccessible owners, and an authorized summary can report a completed review while withholding part of the evidence.

**Approach:** Close or refute each open finding against current code. Make admission, retry and summary disclosure consistent with the adopted authority and durable history rules.

## Boundaries & Constraints

**Always:** Reauthorize current scope, preserve original intent and attribution, and prove exact effects through EventStore. Keep entry state independent of grouped state.

**Never:** Promote a period workload to Project workflow authority. No public transport, new routes, topology, persistence mechanism, UI, or deployed acceptance. Leave the closed ticket and its frozen plan intact.

## I/O & Edge-Case Matrix

| ID | Scenario | Input / State | Expected Output / Behavior | Error Handling |
|---|---|---|---|---|
| R6, R7 | Retry or read | Absent, corrupt, inaccessible, or concurrently occupied owner | No protected status or decision disclosure | Opaque result. Transport outage returns Unavailable after tenant authorization |
| R6 | New submission or review | Invalid members, catalog scope/policy, or missing/stale/contradictory roster evidence | No admission or owner effects | Safe field or freshness guidance |
| R7, R13 | Interrupted retry | Lost acknowledgement, no-op, transient polling or readback fault | Recover missing effects only. Retain safe verified siblings and attribution | Use refreshed owner proof, never transport status, for completion |
| R7, R13 | Summary | Both admissions present, target hidden, or incompatible evidence | One cut per owner. Withhold terminal review and reasons without full authorized evidence | Keep projection freshness separate and retain authorized subsets |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Server/TimesheetPeriods/` owns current gates, admission, exact replay and summary shaping. Reuse denial sanitizers, `TimesheetPeriodLineage`, and the existing sequence fences. The [original plan](tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-recover-interrupted-period-submissions-and-reviews-plan.md#2026-12-06-group-1--production-code) inventories the findings.
- `src/Hexalith.Timesheets.Server/MagicLinks/`, `TimeEntries/`, and `Runtime/` own shared polling, Project entry dispatch, processor isolation and idempotency adapters. Reuse the existing gateway and catalog-policy helpers.
- `src/Hexalith.Timesheets.Projections/TimesheetPeriods/TimesheetPeriodSummaryProjection.cs` folds observations only. `TimeEntryEvidenceProjectionHandler` already decodes the stored rejection wrapper.

## Tasks & Acceptance

**Execution:**

- [x] `src/Hexalith.Timesheets.Server/TimesheetPeriods/` — fix receiver context, initial denial categories and outage handling. Authorize the persisted contributor before revealing either first-read or racing admission outcomes. In `TimesheetPeriodRecovery` and `TimesheetPeriodDurableCoordinator`, gate entry conflicts on scoped authorization, preserve evidence after owner faults, and refresh after no-op. Add stage/category `LoggerMessage` diagnostics without identifiers, payloads or denial text.
- [x] `src/Hexalith.Timesheets.Server/TimesheetPeriods/` — harden `TimesheetPeriodJournal` shape/format and `TimesheetPeriodLineage` null checks. In the aggregate and submission planner, retain missing and duplicate guidance with valid IDs, require complete Project policy, and use the matching tenant- or Project-owned allowlist as in `TenantActivityTypeCatalogProjection`. Do not infer a Project for Work. In `HasExactSummary` and `TimesheetPeriodAdmissionPlanner`, reject malformed, blocked or contradictory summaries and denied unaffected members explicitly.
- [x] `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs` — retry transient status reads within the existing deadline without redispatch. `src/Hexalith.Timesheets.Server/TimeEntries/ProjectTimeEntryWorkflowSubmission.cs` — refuse period-owner IDs before dispatch.
- [x] `src/Hexalith.Timesheets.Server/TimesheetPeriods/TimesheetPeriodSummaryQueryService.cs` — use one owner observation for both reconciliation passes. Keep historical proof separate from current access. Preserve authorized review conflict across submission uncertainty. `src/Hexalith.Timesheets.Projections/TimesheetPeriods/TimesheetPeriodSummaryProjection.cs` — mark projection-only statuses unavailable, withhold cursors on unusable checkpoints, and validate rejection marker provenance, protection and empty payload.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/TimesheetPeriodRecoveryTests.cs` — extend actor-backed coverage for authorization changes, races, outages, catalog/policy defaults, malformed histories and summary evidence. In `tests/Hexalith.Timesheets.Server.Tests/` and `tests/Hexalith.Timesheets.Projections.Tests/`, cover both period adapters, reserved-address isolation, status polling, marker negatives, and stored rejection projection.

**Acceptance Criteria:**

- R6, R13 — When a whole-period submission fails validation, the caller shall receive field guidance without journal or entry writes.
- R6, R7 — When a new review lacks proof for any roster member, the operation shall commit neither decision nor entry effect.
- R6, R7, R13 — When equivalent weekly or monthly intent is retried after interruption, restart or concurrent dispatch, its histories shall retain exactly one grouped write and one of each required transition, with original attribution and no transition for unaffected members.
- R7, R13 — When any required effect cannot be verified or disclosed, the summary shall withhold whole-period completion and expose only independently authorized entry evidence.

## Implementation Notes

Both period command boundaries use ordinary Timesheets context. EventStore verifies the actor and preserves the originally admitted attribution, but does not confer Project workflow authority. The coordinator and reader distinguish unavailable transport from malformed owner evidence and do not infer an admission or effect from command status, a no-op, or a projection.

The summary uses one request-local read (including failures) per entry owner for both admissions, checks each historical cut independently, and requires current disclosure rights for whole-operation completion. It preserves authorized entry observations and projection freshness without releasing partial grouped decisions or reasons. No route, topology, persistence mechanism, UI, or deployed acceptance changed.

## Plan Change Log

2026-12-06 — No change to frozen intent or acceptance. The historical Story 6.10 and its plan remain unchanged.

## Review Triage Log

Disposition of the original Production Code patches, in original checklist order:

| # | Finding | Disposition |
|---|---|---|
| 1 | Initial outage and identity categories | Return Unavailable for transport failure after authorization, keep malformed replay opaque, and return MissingTenant or UnknownUser before reads. |
| 2 | Project workflow receiver flag | Use ordinary period context for admission and commit. Normalize caller period context too. |
| 3 | First-read contributor existence oracle | Require current authorization for the persisted contributor before any admission-derived outcome. Return the same opaque result as an absent owner if that fails. |
| 4 | Racing admission contributor oracle | Repeat the persisted contributor check after dispatch and before matching the winner's intent. |
| 5 | Entry conflict before target authorization | Match historical proof independently, but disclose conflict only with verified, authorized historical and current scope. |
| 6 | Catalog Project restrictions and selected scope | Require a fresh, complete tenant-bound policy for a Project target and use the matching ownership allowlist. Reject stored/selected scope mismatch and do not infer Project from Work. |
| 7 | Transient polling abandonment | Poll the same submission within the existing deadline, without redispatch. |
| 8 | Denied unaffected member | Return explicit safe roster denial, with no decision or effects. |
| 9 | Owner fault loses sibling proof and attribution | Do not let a step read failure escape recovery. Reconcile available owners and keep the original authority on admitted retries. |
| 10 | Stale Pending after grouped no-op | Refresh the journal and entry proof before reporting the outcome. |
| 11 | Completed review despite hidden current target | Require whole-roster disclosure for terminal status and grouped reasons. |
| 12 | Entry snapshot skew between summary passes | Share successful and failed owner reads within one summary request only. |
| 13 | Review Conflict masked by submission uncertainty | Preserve an independently authorized review Conflict. |
| 14 | Projection-only operation status | Explicitly mark both statuses Unavailable. |
| 15 | Journal JSON format casing | Accept supported JSON casing consistently with owner replay. |
| 16 | Null journal shape | Validate nested admission shape, order, roster and grouped evidence before using them. |
| 17 | Empty roster or rejection selection | Reject empty admission rosters and require a nonempty selected rejection through the pure review aggregate. |
| 18 | Null member stripped before validation | Validate the actual requested roster. Use a separate valid-ID candidate only to produce safe guidance, never to admit it. |
| 19 | Null summary evidence | Treat null collections, rows, IDs, and freshness as unusable review evidence. |
| 20 | Structured diagnostics | Log low-cardinality stage and category through LoggerMessage without IDs, payloads, exception text, or policy denial text. |
| 21 | Reserved period ID in Project dispatcher | Reject it before authorization or dispatch using the shared address check. |
| 22 | Stored entry rejection projection | Test wrapped/exact and raw compatibility projection against rejection, reason and lineage. |
| 23 | Period idempotency adapters | Test both admission and effect route mappings, canonicalization, and scope binding. |
| 24 | Processor owner isolation | Test case-insensitive reserved address isolation with no other owner processing. |
| 25 | Project and Work target access | Test that both suppress an otherwise-authorized entry conflict after revocation. |
| 26 | Revoked review authority | Test an admitted interrupted review with denied and restored live authority, exact histories and original attribution. |
| 27 | Rejection marker provenance and payload | Cover valid unprotected envelopes and reject invalid provenance or nonempty payloads. |
| 28 | Fail-closed period policy default | Exercise submission through the real default registration and assert no owner effects. |
| 29 | Projection-only and unmatched summary path | Exercise the two-argument reader, missing admission, and owner/header mismatch. |
| 30 | Cursor on unusable checkpoints | Withhold cursors on unusable entry checkpoints while preserving freshness classification. |
| 31 | Marker protection and exception normalization | Validate supported unprotected metadata and normalize malformed marker payload failures. |
| 32 | Duplicate rejection selection hidden by a null selection | Report both independent errors. |
| 33 | Contradictory or blocked projected state | Reject terminal contradictions and any blocking guidance before review admission. |
| 34 | Null reserved-owner ID | Accept the nullable envelope address in the reservation predicate without throwing. |

Quick follow-up review — 4 high, 3 medium, 1 low, 0 false, 0 maybe-false.

| Verdict | Route | Evidence |
|---|---|---|
| High | Patch | EventStore's stream endpoint sends `missing-event` and `corrupt-event` as structured gateway errors. The current classifier only handles local parse failures, so it misreports those owner faults as outages. |
| High | Patch | Grouped readback checks contributor access, but its denial returns an `Unavailable` reconciliation. The outer coordinator includes stored review attribution in that result. |
| Medium | Patch | The journal compares two boundary copies from the same payload. Both can match and still describe an eight-day week or the wrong calendar key. Recheck the canonical shape using recorded facts, independent of live policy. |
| High | Patch | The exact entry replay deserializes and ignores rejection markers with unmapped properties. Such evidence can satisfy a completion cut while the summary projection correctly rejects it. |
| High | Patch | Period projection deduplication runs before rejection-marker validation. A valid marker can shadow a conflicting delivery with the same message ID. |
| Medium | Patch | An authorized submission with a null period ID or contributor exits before the aggregate can provide required-field guidance. |
| Medium | Patch | Prior submission reconciliation can refuse a new review before fresh-roster validation runs. A stable denial or missing owner gets only a status, with no safe guidance. |
| Low | Patch | `TimesheetPeriodSummaryQueryResult.cs` edits both the outcome enum and result record, contrary to the repository's one-type-per-file rule. |

All eight quick-review findings were patched. Targeted coverage exercises typed gateway outcomes, contributor denial during grouped readback, canonical journal boundaries, invalid and duplicate rejection markers, and opaque guidance. The query outcome enum now has its own file without an API change.

## Design Notes

Reuse normal period context at both command boundaries. The verified actor does not establish Project workflow provenance. Keep any summary replay cache request-local, including failed reads, and never cache authorization across calls. Classify malformed replay separately from transport faults. Record disposition of each original open review item here without rewriting historical status.

## Verification

- `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false`
- `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`
- Run focused xUnit classes first, then all six `tests/<Project>/bin/Debug/net11.0/<Project>` executables individually. Assert owner histories and record opt-in skips separately from executed tests.
- `run-with-temp bash -c 'DOTNET_CLI_HOME="$TMPDIR/dotnet" python3 scripts/check_magic_link_apphost_guards.py --configuration-only'`

Focused verification completed with 56 actor-backed and period integration tests, 199 Server tests, and 132 Projections tests, with no focused skips. The exact Debug/source restore is blocked by NU1109 in the checked-out Parties dependency (Commons.UniqueIds 3.0.4 versus the EventStore.Contracts 6.0.0 minimum of 3.0.5). Matching restore and warnings-as-errors build passed with a command-line `-p:HexalithCommonsVersion=3.0.6`, using the root Builds catalog version without changing repository dependency configuration. See `.artifacts/period-recovery-follow-up-verification/` for the logs. The Aspire pre-edit baseline stopped cleanly after observing the EventStore project exit 1. This is not deployed qualification.

All six full suites exited zero (3,541 passed, eight opt-in integration skips), and the AppHost configuration-only probes exited zero.

Matrix audit from the full suite logs:

- Retry or read — `FirstReadAndRacingForeignAdmissionDoNotDiscloseItsContributorOrConflict` and `IncompatibleLineageAndLegacyGroupedEvidenceNeverEstablishCompletion` matched opaque outcomes and distinguished transport outage.
- New operation — `SubmissionRequiresTheCatalogScopeAndMatchingPolicy` and `ReviewCannotAdmitAgainstMalformedBlockedOrDeniedRosterEvidence` checked guidance and unchanged owner histories.
- Interrupted retry — `LostSubmitAcknowledgementAfterCommitRecoversFromOwnerHistory`, `GroupedNoOpRefreshesEntryProofBeforeReportingPending`, `InterruptedReviewRetainsSiblingProofAndOriginalAttributionAcrossFaultAndRevocation`, and `ScopedDispatchRetriesTransientStatusReadsWithoutRedispatch` passed.
- Summary — `SummaryUsesOneCutPerEntryAndDoesNotMaskAuthorizedReviewConflict` and `CompletedRejectionIsWithheldWhenTheCorrectedTargetIsNoLongerDisclosable` checked per-owner reads, withheld decisions and individually authorized evidence.

After the review patches, 119 targeted tests passed without skips. A fresh aligned restore and warnings-as-errors build passed. All six full test executables exited zero again (3,563 passed, eight opt-in integration skips), as did the AppHost configuration probes. Final logs are under `.artifacts/period-recovery-follow-up-verification/final/`.
