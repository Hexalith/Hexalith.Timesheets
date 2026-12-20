---
id: 13
type: bug
title: "Restart rejects retained v2 recording comments"
parent: epic-external-contributor-confirmation
covers: [R2, R4, R5]
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md"
  - "docs/launch-readiness.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-recording-succeeds-without-verified-publication.md"
after: [11]
refined: true
hitl: false
risk: medium
severity: P2
---

# Restart rejects retained v2 recording comments

## Description

DW-198 follows [3.11 verified publication](bug-recording-succeeds-without-verified-publication.md). Recover a retained v2 comment only when the exact recording predates this submission and publication is verified. New comments still require v3.

## Reproduction

1. In `TimeEntryRecordSubmissionServiceTests`, provide an exact actor-bound Draft batch with server publication version 2 and no server finance decision. Retry with unchanged text and policy.
2. Compare preflight `Completed` with absent preflight status followed by matching `Completed` without sequence. Return the same stored evidence throughout.
3. The local Debug probe returned true then false. A v3 control returned true in both cases. Expect both retained retries to succeed once the pre-existing effect is proven.

## Cause Hypothesis

The comment check uses status visibility at preflight as the test for an existing recording. Repaired completion arrives too late to identify retained evidence. Treating every missing status as a duplicate would admit fresh v2 comments.

## Acceptance Criteria

- **BUG-01 (R4)** WHEN preflight status is absent, recording shall require verified pre-submit existence before treating a v2 batch as retained.
- **BUG-02 (R2)** WHEN completion returns for a retained v2 comment, recording shall require the same verified actor-bound batch on readback.
- **BUG-03 (R4)** IF the recording is new, THEN the service shall require v3 for any stored comment.
- **BUG-04 (R2)** IF a v2 comment carries a server finance decision, THEN recording shall refuse that receipt.
- **BUG-05 (R5)** IF retained evidence conflicts or completion remains unverified, THEN the endpoint shall withhold success with opaque HTTP 403.
- **BUG-06 (R4)** WHEN recovery succeeds, the owner shall retain the original batch without rewriting its comment or publication decisions.
- **BUG-07 (R5)** WHEN a retained recording passes verification, the endpoint shall return empty HTTP 202.
- **Regression** WHEN behavior changes, regression tests shall demonstrate failure before correction and success afterward.
- **No-change proof** IF all cases already pass, THEN the builder shall record reproducible proof in Notes without changing behavior.

## Verification

Extend the recording Server and composed HTTP suites named in 3.11. Use synthetic historical fixtures for Draft and Submitted. Compare both event IDs where applicable, sequence, stored actor, tenant, entry, request lineage, payload, text and issued policy before and after submission.

| Case | Input | Observable result |
| --- | --- | --- |
| 01–02, 06–07 | Exact v2 evidence before dispatch and identical readback after matching `Completed`, with and without sequence. Repeat at a later clock. | 202, one original batch, no upgrade or new disclosure. Preserve `committed` after submit and `already-recorded` for verified preflight completion. |
| 01–05 | Empty, partial, missing, unreadable or ambiguous prior history. First observe v2 after dispatch, or change any bound fact between reads. | No v2 acceptance. Include a changed second event, invalid export decision, mismatched redaction, unsupported version and forged caller policy. |
| 03–05 | Fresh v3, no comment, fresh v2, explicit or retained `PublishFailed`, absent status throughout or malformed completion. | Only valid fresh recordings with verified completion succeed. Unverified receipts produce one `indeterminate-commit`. |
| 01, 06 | Race duplicate retries, stall a page or cancel. | Preserve 3.11 limits and deadline, at most one submit per call and one retained effect. Propagate cancellation. |

## References

- parent — [External Contributor Confirmation](../epic-external-contributor-confirmation.md#requirements) and [local verification limits](../epic-external-contributor-confirmation.md#local-verification-during-the-deployment-hold)
- finding — [DW-198 retained v2 comments](../../../deferred-work.md#dw-198-recover-retained-v2-external-recording-comments-after-status-loss) and [dependency evidence](../../../deferred-work.md#replay-contracts-on-2026-12-20)
- architecture — [AD-5, exact confirmation](../../../architecture/architecture.md#ad-5--confirm-the-recorded-contribution-exactly-once-adopted)
- contract — [6.5 bounded recording](../../epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md#review-findings) and [outcome matrix](../../epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md#io--edge-case-matrix)

## Notes

- Medium risk, P2. Retained comments lose retry compatibility. Preserve projection and external-display decisions, redaction and finance suppression. Keep the primary historical actor certification in DW-199 separate.
