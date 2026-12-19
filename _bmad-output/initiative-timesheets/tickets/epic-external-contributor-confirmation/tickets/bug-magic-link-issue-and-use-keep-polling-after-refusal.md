---
id: 10
type: bug
title: "Magic-link issue and use keep polling after refusal"
parent: epic-external-contributor-confirmation
covers: [R3, R4, R5]
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md"
  - "docs/launch-readiness.md"
after: []
refined: true
hitl: false
risk: medium
severity: P2
---

# Magic-link issue and use keep polling after refusal

## Description

DW-214 covers issuance, confirmation and adjustment. A definitive submit refusal currently consumes the observation timeout. End the wait once refusal is known while retaining the ability to verify a commit before the acknowledgement arrives.

## Reproduction

1. Exercise the local durable issue and use operations with valid scoped inputs, including trusted prior values for adjustment. Arrange absent preflight status and one submit that immediately faults with gateway 403, no retry guidance. Keep subsequent status absent.
2. Count status probes and owner reads. With a 200 ms timeout and 10 ms interval, the Debug probe returned false after 17, 17 and 18 total probes for issue, confirm and adjust respectively.
3. Expect only the preflight probe in each immediate case. Test the separate issue/use observer directly. The shared submission tests alone miss this behavior.

## Cause Hypothesis

Issue and use can observe status while submit is outstanding. Their observer treats a completed submit exception as an unknown commit even when the gateway explicitly refused the command.

## Acceptance Criteria

- **BUG-01 (R3)** WHEN the gateway definitively refuses submission before verified success, the observer shall end the operation without another poll or readback.
- **BUG-02 (R5)** WHEN submission fails definitively, the endpoint shall return the existing opaque 403 without disclosing a token or protected details.
- **BUG-03 (R4)** WHILE acknowledgement remains pending, the observer shall permit status checks under the original command identity.
- **BUG-04 (R4)** IF submission remains uncertain, THEN the observer shall bound status and readback by the original deadline.
- **BUG-05 (R4)** WHEN the observer reports success, it shall require matching `Completed` status plus exact stored evidence for that operation.
- **BUG-06 (R3)** WHEN the caller cancels an active operation, the service shall propagate cancellation.
- **BUG-07 (R4)** WHEN observation ends, the service shall cancel outstanding transport work.
- **BUG-08 (R3)** WHEN a client retries a verified use under the same key, the owner shall retain exactly one use and contribution pair.
- **Regression evidence** WHEN a correction is necessary, the implementer shall show the regression test failing before the change and passing afterward.
- **No-change proof** IF current source already passes every case, THEN the implementer shall record reproducible evidence in Notes without changing behavior.

## Verification

Extend `MagicLinkDurableSubmissionServiceTests` for issue, confirm and adjust with a controlled clock, scripted gateway and retained owner histories. Count submits, probes, reads and effects. Compare in-process refusals with the existing invalid-link response and inspect sanitized diagnostics.

| Case | Input or ordering | Observable result |
| --- | --- | --- |
| BUG-01–02 | Submit exception 400, 401, 403, 404, 405, 409, 413, 415 or 422 with absent or false `Retryable` and no `RetryAfter` | One preflight, one submit, zero later probes, reads or effects. Finish before advancing the poll clock. No issuance token, capability details or gateway reason in the response or diagnostics. |
| BUG-01–03 | Hold the acknowledgement, start a probe, then deliver definitive refusal before proof | Stop without waiting for the deadline. No further polls, late success or second dispatch. |
| BUG-03–05 | Hold acknowledgement through verified completion, or lose it to transport failure, timeout, 408, 429, 5xx or retry-guided 409 | Observe the original tenant and message ID under the same deadline. Succeed on complete proof even with acknowledgement outstanding. No resubmit. |
| BUG-04–05 | Missing or stale evidence, mismatched identity, wrong sequence, incomplete pair, `Rejected`, `TimedOut` or `PublishFailed` | Never accept partial or conflicting proof. Retry transient reads within the per-read and overall limits. Stop on terminal failure. |
| BUG-06–08 | Cancel during submission, polling or readback. Separately replay a verified keyed use after restart. | Cancellation reaches pending work. No later polling or duplicate effects. Verified replay preserves original time and prior values without dispatch. |

For issue, verify one matching issuance on the capability stream, including issuer, token hash, scope, expiry and single-use flag. For use, verify adjacent consumption and confirmation or adjustment events on the Time Entry stream, including exact trusted previous values and permitted changes. Check tenant, owner, command correlation and causation, distinct event IDs, committed sequence, action and original scope. Preserve single use and approval state.

## References

- parent — [External Contributor Confirmation](../epic-external-contributor-confirmation.md#requirements), R3, R4, R5 and [local verification limits](../epic-external-contributor-confirmation.md#local-verification-during-the-deployment-hold)
- finding — [DW-214](../../../deferred-work.md#dw-214-classify-definitive-refusals-during-magic-link-issue-and-use), issue and use observer
- architecture — [AD-5, exact confirmation](../../../architecture/architecture.md#ad-5--confirm-the-recorded-contribution-exactly-once-adopted)
- precedent — [DW-202 shared refusal rules](../../../deferred-work.md#dw-202-stop-status-polling-on-definitive-gateway-submit-refusals) and [DW-211 gateway status conflict](../../../deferred-work.md#dw-211-preserve-authoritative-http-status-on-eventstore-submit-exceptions)
- privacy — [Invalid-link acceptance criteria](story-reject-invalid-confirmation-links-without-resource-disclosure-plan.md#acceptance-criteria) and [supplier confirmation](../../../ux-timesheets-2026-06-18/EXPERIENCE.md#uj-3-simon-confirms-supplier-time-through-magic-link-confirmation)

## Notes

- Medium risk, P2. A refused operation can tie up the request until timeout. Misclassifying an uncertain response could conceal a successful single-use action.
- Apply the refusal rule to submit errors only. Keep revoke, expiry, recording, Project and workload confirmation unchanged. Resolving conflicting wire and body status remains with DW-211.
