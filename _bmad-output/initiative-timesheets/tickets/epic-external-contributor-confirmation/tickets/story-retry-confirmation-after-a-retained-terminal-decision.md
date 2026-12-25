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

**Done locally on 2026-12-25.** [The acceptance record](story-retry-confirmation-after-a-retained-terminal-decision-plan.md#local-acceptance-decision) closes DW-195 after review and both build configurations passed.

DW-195 covers a workload confirmation that produced no effect when authority was unavailable. A later authorized retry needs EventStore to resolve the earlier decision. Timesheets now uses the published EventStore 7.6.0 workload retry contract. See the [verification and review](story-retry-confirmation-after-a-retained-terminal-decision-plan.md#verification) for the scope of local evidence.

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

Use `TimeEntryConfirmationSubmissionServiceTests` and `ExternalContributionConfirmationPersistenceTests`. Retain the original actor decision across requests, including when a fresh host has no command status.

| Case | Input | Observable result |
| --- | --- | --- |
| R2, R4 | Allow initial checks, withdraw authority at the receiver, retain a zero-event completion, restore authority and repeat the same request. | The first call returns 403 with no event. Only an actor-authorized successor can produce a fresh decision and one verified confirmation. |
| R2, R4, R5 | Restart with retained actor state, race two identical authorized retries, repeat after a lost reply. | Verify a single event ID, unchanged approval and no duplicate effect. A subsequent authorized replay returns 202 and `already-confirmed`. |
| R4, R5 | Retain a timeout, publication failure, permanent denial or unknown result. Remove status only, or supply contradictory lineage. | No speculative successor or false success. Preserve indeterminate versus verified refusal outcomes and the original deadline. |
| R2, R5 | Change actor, tenant, contributor or request facts, or deny fresh authority. Cancel during observation. | No unauthorized effect or protected detail. Caller cancellation propagates. |

Inspect the owner history before and after the retry. A status repair alone cannot create a missing confirmation.

## References

- parent — [External Contributor Confirmation](../epic-external-contributor-confirmation.md#requirements) and [local verification limits](../epic-external-contributor-confirmation.md#local-verification-during-the-deployment-hold)
- finding — [DW-195 retained confirmation outcomes](../../../deferred-work.md#dw-195-recover-workload-confirmation-after-a-retained-terminal-outcome) and [verified dependencies](../../../deferred-work.md#confirmation-retry-verification-on-2026-12-25)
- architecture — [AD-5, exact confirmation](../../../architecture/architecture.md#ad-5--confirm-the-recorded-contribution-exactly-once-adopted)
- contract — [6.4 workload confirmation](../../epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md#review-findings) and [outcome matrix](../../epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md#io--edge-case-matrix)

## Contract and scope

The previous 7.5.1 input replayed the terminal decision without supporting a successor. The [published contract](../../../../../references/Hexalith.EventStore/src/Hexalith.EventStore.Contracts/Commands/WorkloadRetry.cs) and [gateway SDK](../../../../../references/Hexalith.EventStore/src/Hexalith.EventStore.Client/Gateway/WorkloadRetryExtensions.cs) at `7642e92e54ded6f5337a0ab8f86929b34c1ce515` replace the provisional adapter.

- The receiver calls `WorkloadRetry.AuthorityUnavailable("confirmedAtUtc")` only for unavailable authority or a stale projection before dispatch. Only the server-assigned UTC instant may vary.
- After fresh authorization and owner readback, an exact preflight no-op or a duplicate classified as `Eligible` permits a request through `RetryWorkloadCommandAsync`. Only the actor can verify the retained proof and issue the single successor. Older no-ops without proof and definitive denials stay closed.
- The successor needs matching status, original correlation and exact owner evidence with the original causation. A lost successor reply stays opaque. A later authorized replay can recover the same event without another submission.

The HTTP fixture uses an in-process submit handler and actor, a workload gateway adapter and in-memory stores. It does not qualify deployed transport or staging. Platform 4.14 stays on hold. Stories 3.6, 3.7 and 6.8 remain blocked and in progress. Launch remains **FAIL**.
