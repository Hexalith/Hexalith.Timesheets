---
id: 8
type: bug
title: "Direct recording accepts a default submission timestamp"
parent: epic-external-contributor-confirmation
covers: [R2, R4]
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md"
  - "docs/launch-readiness.md"
after: []
refined: true
hitl: false
risk: medium
severity: P2
---

# Direct recording accepts a default submission timestamp

## Description

DW-213 concerns direct EventStore recording. Automatic submission can produce a Time Entry that the evidence projection cannot apply. Enforce the external recording timestamp rule at the receiver even when the caller bypasses HTTP.

## Reproduction

1. In a local Server test, dispatch `CommitTimeEntryRecord` directly to the domain processor. Use a fresh empty owner per case, a verified matching tenant and actor, authorized contributor and target, active catalog, valid service date and billable state.
2. Select `InitialApprovalState = Submitted`. Vary only `SubmittedAtUtc` as shown below. Inspect the returned batch before applying it.
3. The Debug probe returned `StoredTimeEntryRecorded,StoredTimeEntrySubmitted` for both the default and valid UTC instants. Only the nonzero offset produced `MagicLinkCommitRejected`. Both invalid inputs must leave the owner empty.

## Cause Hypothesis

The receiver checks the offset. The default instant has offset zero, so it can reach automatic submission. The HTTP recording service and the projection already exclude that value.

## Acceptance Criteria

- **BUG-01 (R2)** IF the submission instant is default, THEN the receiver shall reject the entire recording.
- **BUG-02 (R2)** IF the offset is nonzero, THEN the receiver shall reject the recording without normalizing the timestamp.
- **BUG-03 (R4)** WHEN the receiver rejects a timestamp, it shall emit zero Time Entry owner events.
- **BUG-04 (R4)** WHEN automatic submission accepts valid UTC input, the receiver shall return exactly one recording followed by exactly one submission.
- **BUG-05 (R4)** WHEN the projection replays that pair, it shall show one Submitted entry with both events in its lineage.
- **BUG-06 (R2)** WHEN Draft policy accepts valid UTC input, the receiver shall return only one recording.
- **BUG-07 (R4)** WHEN the receiver submits automatically, the submission event shall preserve the supplied UTC instant.
- **Regression evidence** WHEN a correction is necessary, the implementer shall show the regression test failing before the change and passing afterward.
- **No-change proof** IF current source already passes every case, THEN the implementer shall record reproducible evidence in Notes without changing behavior.

## Verification

| Case | Direct input | Observable result |
| --- | --- | --- |
| BUG-01–03 | `0001-01-01T00:00:00Z` and `1970-01-01T01:00:00+01:00` separately, under both policies | Only the existing rejection marker. No partial Draft, submission or approval. Owner and projection remain unchanged. |
| BUG-04–05, 07 | `1970-01-01T00:00:00Z`, automatic submission | Check wrapper order and verify tenant, entry, submitter and exact UTC instant on the stored submission. Apply the pair to the owner and replay through the evidence handler. Both show Submitted. |
| BUG-06 | Same valid instant, Draft | One Draft with the original external source. No submission. |
| R2, R4 | Valid UTC with mismatched actor or stale catalog | Existing refusal with zero business effects. |

Extend the direct recording cases in `MagicLinkEventStoreDomainProcessorTests` and check replay in `TimeEntryEvidenceProjectionHandlerTests`. Retain the HTTP timestamp checks, server-side authority, EventStore ownership and historical replay rules. No migration or weakening of projection validation.

## References

- parent — [External Contributor Confirmation](../epic-external-contributor-confirmation.md#requirements), R2, R4 and [local verification limits](../epic-external-contributor-confirmation.md#local-verification-during-the-deployment-hold)
- finding — [DW-213](../../../deferred-work.md#dw-213-validate-direct-recording-submission-timestamps), direct receiver
- architecture — [AD-3, UTC evidence](../../../architecture/architecture.md#ad-3--preserve-entry-and-period-decisions-independently-adopted)
- contract — [External recording and readback](../../epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md#io--edge-case-matrix), input refusal and retry behavior

## Notes

- Medium risk, P2. A malformed direct submission can block projection. The HTTP entry point already rejects it.
