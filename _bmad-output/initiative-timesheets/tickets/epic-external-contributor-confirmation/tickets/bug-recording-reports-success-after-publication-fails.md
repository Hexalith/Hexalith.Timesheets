---
id: 9
type: bug
title: "Recording reports success after publication fails"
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
risk: medium
severity: P2
---

# Recording reports success after publication fails

## Description

DW-207 concerns external recording when the gateway explicitly reports `ResultPayloadOmissionReason.PublishFailed`. A stored batch proves persistence. The caller must receive the existing failure response when publication failed and command status is unavailable.

## Reproduction

1. Use a local scripted gateway with the EventStore 7.0.1 response contract. Start with absent command status and a valid authenticated external recording.
2. Return the submitted message ID as both `MessageId` and `CorrelationId`, omit the payload and set the omission reason to `PublishFailed`. Keep status absent on every check. Supply the exact actor-bound owner batch on any read.
3. The Debug service probe returned `accepted=True, committed=True`. The external recording endpoint maps that result to HTTP 202. Expect false, opaque 403 and one `indeterminate-commit` outcome.

## Cause Hypothesis

Matching acknowledgement identifiers enable recovery from stored events when status is absent. The recording observer appears to ignore why the gateway omitted the result.

## Acceptance Criteria

- **BUG-01 (R4)** IF status is absent after explicit `PublishFailed`, THEN recording shall withhold success even with a matching owner batch.
- **BUG-02 (R5)** WHEN publication failure leaves recording unverified, the endpoint shall return its existing opaque HTTP 403.
- **BUG-03 (R2)** WHEN publication failure leaves recording unverified, the service shall log exactly one `indeterminate-commit` outcome.
- **BUG-04 (R2)** WHEN the gateway reports `InFlight`, the observer shall preserve same-identity verification within the original deadline.
- **BUG-05 (R4)** IF terminal status reports `PublishFailed` before verification finishes, THEN recording shall refuse success.
- **BUG-06 (R4)** WHEN the observer retries a read, it shall preserve the original command without resubmitting.
- **BUG-07 (R2)** WHEN the caller cancels observation, the service shall propagate cancellation.
- **Regression evidence** WHEN a correction is necessary, the implementer shall show the regression test failing before the change and passing afterward.
- **No-change proof** IF current source already passes every case, THEN the implementer shall record reproducible evidence in Notes without changing behavior.

## Verification

Extend `TimeEntryRecordSubmissionServiceTests` and `ExternalContributionRecordingPersistenceTests`. Repeat in isolated fixtures with identical tenant, actor, entry, source, external request ID, clock and deadline. Cover Draft (one recording) and Submitted (recording then submission). Check the service, in-process HTTP response, captured outcome and retained history.

| Case | Gateway script | Observable result |
| --- | --- | --- |
| BUG-01–03 | Explicit failure, status absent, exact batch available | No 202, `committed`, `already-recorded` or `policy-refusal`. No protected details in response or logs. One submit and one original batch only. |
| BUG-04 | Change only the reason to `InFlight` | With exact recovery evidence and absent status before and after readback, match the existing control without a reason (one submit, one batch, 202, one `committed`). Without proof, withhold success. |
| BUG-04–06 | `InFlight`, initially absent evidence, then matching `Completed` and exact batch | One submit, 202 and `committed`. Repeat with preflight completion and verify zero submits and `already-recorded`. |
| BUG-05–06 | Publication failure status before or immediately after the owner read, or foreign acknowledgement IDs or mismatched receipt | No success. Preserve identity, payload, attribution and sequence checks. No extra owner effects. |
| BUG-06–07 | Stall observation until timeout or cancel first | Timeout yields opaque 403 and `indeterminate-commit`. Caller cancellation propagates without that log. No fresh timeout per read. |

Keep the control without an omission reason unchanged. DW-196 and DW-198 retain the separate questions of lost terminal status and retained comments. Exclude workload confirmation, Project, magic-link and SDK behavior changes.

## References

- parent — [External Contributor Confirmation](../epic-external-contributor-confirmation.md#requirements), R2, R4, R5 and [local verification limits](../epic-external-contributor-confirmation.md#local-verification-during-the-deployment-hold)
- finding — [DW-207](../../../deferred-work.md#dw-207-honor-explicit-publishfailed-result-omission-on-recording-submissions), EventStore 7.0.1 acknowledgement contract
- architecture — [AD-5, exact confirmation](../../../architecture/architecture.md#ad-5--confirm-the-recorded-contribution-exactly-once-adopted)
- contract — [Bounded recording](../../epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md#implementation-notes), status recovery and [outcome matrix](../../epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md#io--edge-case-matrix)
- scope — [Missing terminal status](../../../deferred-work.md#dw-196-preserve-publication-failure-after-external-recording-status-loss) and [retained comments](../../../deferred-work.md#dw-198-recover-retained-v2-external-recording-comments-after-status-loss)

## Notes

- Medium risk, P2. An external caller can receive a false success when publication fails and status disappears together.
