---
id: 12
type: story
title: "Retry confirmation after a retained terminal decision"
parent: epic-external-contributor-confirmation
covers: [R2, R4, R5]
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md"
  - "docs/launch-readiness.md"
after: []
refined: true
hitl: false
risk: high
---

# Retry confirmation after a retained terminal decision

## Description

DW-195 covers a workload confirmation that produced no effect when authority was unavailable. A later authorized retry needs EventStore to resolve the earlier decision. This story remains blocked until that contract exists.

## Requirements

- **R4 — Prior decision** IF the retained outcome remains unresolved, THEN Timesheets shall withhold a new attempt.
- **R4 — Retry authority** WHEN EventStore authorizes a successor, Timesheets shall preserve the original logical confirmation identity.
- **R2 — Reauthorization** WHEN retrying, Timesheets shall revalidate the caller, tenant, contributor, target and current owner state.
- **R4 — Uniqueness** WHEN authorized retries race across restart, the owner shall retain exactly one matching confirmation.
- **R2 — Replay** WHEN the owner already proves authorized confirmation, Timesheets shall recover the exact event without another write.
- **R5 — Refusal** IF authority or prior effect evidence is uncertain, THEN the endpoint shall return the existing opaque HTTP 403.
- **R5 — Success** WHEN a new confirmation completes, the endpoint shall return HTTP 202 only after exact owner readback.

## Invariants & Boundaries

Keep the same tenant, actor, entry, contributor, source system and request ID. Preserve approval and lock state. Never invent attempt IDs, erase status, wait for expiry as authorization or treat every zero-event result as transient. Keep period admission and magic-link consumption separate.

## Verification

Use `TimeEntryConfirmationSubmissionServiceTests` and `ExternalContributionConfirmationPersistenceTests`. The current controls cover a refreshed no-op and a lost reply. Add a retained actor decision across requests.

| Case | Input | Observable result |
| --- | --- | --- |
| R2, R4 | Allow initial checks, withdraw authority at the receiver, retain a zero-event completion, restore authority and repeat the same request. | Before contract support, no bypass and no event. After explicit safe readmission, a fresh authorized decision and one verified confirmation. |
| R2, R4, R5 | Restart with retained actor state, race two identical authorized retries, repeat after a lost reply. | Verify a single event ID, unchanged approval and no duplicate effect. A subsequent authorized replay returns 202 and `already-confirmed`. |
| R4, R5 | Retain a timeout, publication failure, permanent denial or unknown result. Remove status only, or supply contradictory lineage. | No speculative successor or false success. Preserve indeterminate versus verified refusal outcomes and the original deadline. |
| R2, R5 | Change actor, tenant, contributor or request facts, or deny fresh authority. Cancel during observation. | No unauthorized effect or protected detail. Caller cancellation propagates. |

Verify: Inspect the owner history before and after the retry. A status repair alone cannot create a missing confirmation.

## References

- parent — [External Contributor Confirmation](../epic-external-contributor-confirmation.md#requirements) and [local verification limits](../epic-external-contributor-confirmation.md#local-verification-during-the-deployment-hold)
- finding — [DW-195 retained confirmation outcomes](../../../deferred-work.md#dw-195-recover-workload-confirmation-after-a-retained-terminal-outcome) and [dependency evidence](../../../deferred-work.md#replay-contracts-on-2026-12-20)
- architecture — [AD-5, exact confirmation](../../../architecture/architecture.md#ad-5--confirm-the-recorded-contribution-exactly-once-adopted)
- contract — [6.4 workload confirmation](../../epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md#review-findings) and [outcome matrix](../../epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md#io--edge-case-matrix)

## Notes

- Unknown: Which supported EventStore workload contract resolves a retained terminal decision and safely authorizes a successor for the same logical confirmation?
- EventStore owns the transition. Require a versioned contract and replay tests distinguishing retryable zero effects, final denials and potentially committed effects under concurrency. Timesheets must verify support in its catalog and Debug source before removing the blocker from both ticket and entry. Recheck shared observer changes against recording before pickup.
- High risk. Retrying an unresolved command can duplicate a confirmation or bypass a denial. Also compare sanitized diagnostics after cross-tenant retries.
