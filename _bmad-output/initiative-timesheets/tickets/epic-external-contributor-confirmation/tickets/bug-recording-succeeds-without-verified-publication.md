---
id: 11
type: bug
title: "Recording succeeds without verified publication"
parent: epic-external-contributor-confirmation
covers: [R2, R4, R5]
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md"
  - "docs/launch-readiness.md"
after: []
refined: true
hitl: false
risk: high
severity: P1
---

# Recording succeeds without verified publication

## Description

DW-196 protects the external recording response after status loss. A matching owner batch establishes persistence. Only matching `Completed` status plus the exact batch can establish success.

## Reproduction

1. Run `ExternalContributionRecordingPersistenceTests.RecordingWithFailedPublicationRecoversOwnerBatchAfterRestartWhenStatusIsLost` in the local Debug integration executable. Fail publication, retain the actor and restart with an empty status store.
2. Repeat the same authenticated request. The current test passes by expecting 202 and `committed` with no republish. The required result is opaque 403 and one `indeterminate-commit`. It permits a domainless `Received` placeholder.
3. In `TimeEntryRecordSubmissionServiceTests`, return a matching acknowledgement with no omission reason or `InFlight`. Keep status absent across both probes with the exact actor-bound batch available. Expect opaque 403 instead of success.

## Cause Hypothesis

The compatibility path for EventStore 5.6.0 treats two missing status reads around an exact owner read as proof of publication. EventStore 7.0.1 can conditionally restore a successful terminal status without a committed sequence. Repair can also remain unavailable.

## Acceptance Criteria

- **BUG-01 (R4)** WHEN recording returns success, the service shall require matching terminal `Completed` status plus the exact owner batch.
- **BUG-02 (R4)** IF completion lacks a committed sequence, THEN the service shall verify the ordered actor-bound batch within existing scan limits.
- **BUG-03 (R5)** IF publication fails or remains unverified at the deadline, THEN the endpoint shall return its existing opaque HTTP 403.
- **BUG-04 (R2)** WHEN publication remains uncertain, the service shall emit exactly one `indeterminate-commit` outcome.
- **BUG-05 (R4)** IF the acknowledgement explicitly reports `PublishFailed`, THEN recording shall stop immediately without fallback verification.
- **BUG-06 (R2)** WHEN observing a submission, the service shall poll the same identity within the original deadline without resubmitting.
- **BUG-07 (R2)** WHEN the caller cancels, the service shall propagate cancellation without logging an indeterminate outcome.
- **BUG-08 (R5)** WHEN verified completion matches the exact batch before the deadline, the endpoint shall return empty HTTP 202.
- **Regression** WHEN behavior changes, regression tests shall demonstrate failure before correction and success afterward.
- **No-change proof** IF all cases already pass, THEN the builder shall record reproducible proof in Notes without changing behavior.

## Verification

Run the two named suites for Draft (one recording) and Submitted (recording then submission). Compare original and final event IDs, order, count, attribution and lineage. Never append a second batch or republish a retained failure during this check.

| Case | Input | Expected response and evidence |
| --- | --- | --- |
| 01–05 | Failed publication, restart, exact batch, status absent or domainless placeholder. Repeat with omitted reason, `InFlight`, unknown reason and explicit failure. | False, 403, one indeterminate outcome. No success or policy-refusal log. Explicit failure stops before polling. |
| 01–02, 08 | Published batch, lost status, same identity at a later clock. Exercise both absent and matching legacy placeholder repair. | Require actual scoped `Completed` in the actor fixture. Without sequence, check contiguous pages, batch boundary and actor. One submit, 202, `committed`. |
| 01, 06, 08 | Delayed completion following `InFlight`, bare acknowledgement or lost reply. Repeat with preflight completion. | Verify exact readback first. At most one submit and `committed` after dispatch. Zero submits and `already-recorded` for preflight completion. |
| 01–04 | Foreign acknowledgement, wrong message, correlation, tenant, domain, entry, count, status code or sequence. Alter payload, lineage, order or recovery actor. | No 202. Reject contradictory or retryable completion, malformed pages and excess reads. Preserve limits of 64 pages, 5,000 events and 16 MiB. |
| 03–07 | Late `PublishFailed`, `TimedOut`, stall or exhaustion. Compare verified rejection, definitive refusal and caller cancellation. | Uncertainty stays opaque and indeterminate. Definitive policy refusal stays `policy-refusal`. Cancel outstanding I/O. Caller cancellation propagates. |

## References

- parent — [External Contributor Confirmation](../epic-external-contributor-confirmation.md#requirements) and [local verification limits](../epic-external-contributor-confirmation.md#local-verification-during-the-deployment-hold)
- finding — [DW-196 publication after status loss](../../../deferred-work.md#dw-196-preserve-publication-failure-after-external-recording-status-loss) and [dependency evidence](../../../deferred-work.md#replay-contracts-on-2026-12-20)
- architecture — [AD-5, exact confirmation](../../../architecture/architecture.md#ad-5--confirm-the-recorded-contribution-exactly-once-adopted)
- contract — [6.5 bounded recording](../../epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md#review-findings) and [outcome matrix](../../epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md#io--edge-case-matrix)

## Notes

- High risk, P1. A false receipt tells a contributor that unpublished evidence succeeded. Also run `DiagnosticsPrivacyTests` and the shared submission regressions for confirmation, periods and magic links.
- Decision: 2026-12-20. Supersede only the [3.9 missing-status success control](bug-recording-reports-success-after-publication-fails.md#verification) and equivalent 5.6.0 expectations. Keep explicit failure, delayed completion and cancellation coverage. Preserve current comment checks for [3.13 retained v2 comments](bug-restart-rejects-retained-v2-recording-comments.md).
