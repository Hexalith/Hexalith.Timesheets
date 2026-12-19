---
id: 3
type: bug
title: "Magic-link processor uses permissive JSON deserialization"
parent: none
covers: []
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-direct-recording-accepts-a-default-submission-timestamp-plan.md"
  - "docs/launch-readiness.md"
after: [2]
assignee: ""
refined: true
hitl: false
risk: medium
severity: P2
---

# Magic-link processor uses permissive JSON deserialization

## Description

Five direct-command handlers in `MagicLinkEventStoreDomainProcessor` (`CommitMagicLinkUse`, `CommitApprovedTimeExport`, `CommitTimeEntryRecord`, `CommitMagicLinkIssue`, and `CommitMagicLinkTransition`) deserialize JSON payloads with permissive web defaults rather than strict options. Duplicate JSON properties resolve last-wins and omitted positional constructor parameters silently default to zero, false, or default timestamps instead of failing closed like `CommitTimeEntryConfirmation` and the Project and period receivers. Fail closed on duplicate keys and omitted required constructor parameters while preserving each stream's refusal contract.

## Reproduction

1. In a local Server test, send raw UTF-8 JSON payloads to `MagicLinkEventStoreDomainProcessor.ProcessAsync` for each of the five affected commands (`CommitMagicLinkUse`, `CommitApprovedTimeExport`, `CommitTimeEntryRecord`, `CommitMagicLinkIssue`, `CommitMagicLinkTransition`).
2. For each command, test (a) a payload containing a duplicate property (for example duplicate timestamp, actor, action, or receipt scope field where the second value is valid) and (b) a payload omitting a required positional constructor parameter (for example omitting `includesSupersededRows` on `CommitApprovedTimeExport` or omitting a timestamp/actor/adjustment parameter).
3. Current source deserializes duplicate-property payloads last-wins and defaults omitted constructor parameters (for instance accepting omitted `includesSupersededRows` as `false` when filters exclude superseded rows). Expect fail-closed rejection (`MagicLinkCommitRejected` for Use, Record, Issue, and Transition; `DomainResult.NoOp()` with zero rejection events for `CommitApprovedTimeExport`) before any catalog read or authorization call.

## Cause Hypothesis

`MagicLinkEventStoreDomainProcessor` defines both permissive web serializer options and strict options (`AllowDuplicateProperties = false`, `RespectRequiredConstructorParameters = true`), but only `ProcessConfirmationAsync` (and export `currentState` rehydration) uses the strict options while the five sibling payload deserialization calls still use the permissive instance.

## Acceptance Criteria

- **BUG-01:** IF a direct command JSON payload contains duplicate properties, THEN the magic-link domain processor shall reject deserialization.
- **BUG-02:** IF a direct command JSON payload omits a required constructor parameter, THEN the magic-link domain processor shall reject deserialization.
- **BUG-03:** WHEN deserialization fails for Issue, Use, Record, or Transition commands, the domain processor shall return only the existing rejection marker.
- **BUG-04:** WHEN deserialization fails for CommitApprovedTimeExport, the domain processor shall return a no-op without rejection events.
- **BUG-05:** WHEN deserialization fails for any direct command, the domain processor shall perform zero state or catalog reads.
- **BUG-06:** WHEN deserialization fails for any direct command, the domain processor shall perform zero authorization calls.
- **BUG-07:** WHEN a caller sends valid strict JSON including explicit null optional fields, the domain processor shall preserve existing command outcomes.
- **BUG-08 — Regression tests:** WHEN the test suite runs, new regression tests shall fail before the fix.
- **BUG-09 — Regression pass:** WHEN the fix is applied, new regression tests shall pass across every affected case.
- **BUG-10 — No-change proof:** IF the reproduction already passes on current source, THEN the implementer shall record reproducible proof in Notes (superseding BUG-01–BUG-09).

## Verification

| Case | Input | Observable result |
| --- | --- | --- |
| BUG-01, 03, 05–06 | Duplicate top-level or nested JSON property on `CommitMagicLinkUse`, `CommitTimeEntryRecord`, `CommitMagicLinkIssue`, `CommitMagicLinkTransition` | Only `MagicLinkCommitRejected`; zero state or catalog reads; zero authorization calls. |
| BUG-02, 03, 05–06 | Omitted required constructor parameter on `CommitMagicLinkUse`, `CommitTimeEntryRecord`, `CommitMagicLinkIssue`, `CommitMagicLinkTransition` | Only `MagicLinkCommitRejected`; zero state or catalog reads; zero authorization calls. |
| BUG-01–02, 04–06 | Duplicate JSON property or omitted required constructor parameter (including `includesSupersededRows`) on `CommitApprovedTimeExport` | `DomainResult.NoOp()` with zero events; never a rejection event on `finance-export-<ULID>`. |
| BUG-07 | Standard serialized commands from `MagicLinkDurableSubmissionService` and `EventStoreApprovedTimeExportAuditRecorder` (including explicit `"adjustment": null` on Confirm and `"actor": null` on actorless Expire) | Existing accepted and rejected outcomes unchanged. |

Extend `MagicLinkEventStoreDomainProcessorTests` and verify `ApprovedTimeExportIntegrationTests` receipt flows remain green. Preserve the invariant that `finance-export-<ULID>` refusals return `DomainResult.NoOp()` with zero rejection events. Run local Debug/source regression suites only; no deployment or launch verdict change.

## References

- parent — none
- finding — _bmad-output/initiative-timesheets/deferred-work.md, Deferred from: code review of bug-direct-recording-accepts-a-default-submission-timestamp-plan (2026-12-19)
- architecture — _bmad-output/initiative-timesheets/architecture/architecture.md, AD-5 — Confirm the recorded contribution exactly once
- architecture — _bmad-output/initiative-timesheets/architecture/architecture.md, AD-7 — Release finance output only after snapshot and receipt verification
- origin — _bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-direct-recording-accepts-a-default-submission-timestamp-plan.md, Code Review
- limits — docs/launch-readiness.md, Launch-Scope Classification

## Notes

- Decision: 2026-12-19. Approved as `medium` risk, `P2` severity in standalone `backlog/` — permissive deserialization lets duplicate JSON keys override values silently and lets omitted required parameters default instead of failing closed while production senders emit well-formed JSON.
- Decision: 2026-12-19. Ordered `after: [2]` because tickets 2 and 3 both modify `MagicLinkEventStoreDomainProcessor` and its test suite, and strict deserialization changes how omitted-timestamp JSON inputs fail.
- Compatibility note: Nullable positional parameters without C# defaults (`Adjustment` on `CommitMagicLinkUse`, `Actor` on `CommitMagicLinkTransition`, `Requester` on `ApprovedTimeExported`) require explicit `null` properties under strict deserialization; verified production senders (`MagicLinkDurableSubmissionService`, `EventStoreApprovedTimeExportAuditRecorder`) serialize with `DefaultIgnoreCondition.Never` and already emit explicit `null`.
- Verified source locations (2026-12-19): `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs` (all five `_jsonOptions` payload deserialization sites vs. `ProcessConfirmationAsync`), `src/Hexalith.Timesheets.Server/TimeEntries/ProjectTimeEntryEventStoreReceiver.cs`, and `src/Hexalith.Timesheets.Server/Exports/EventStoreApprovedTimeExportAuditRecorder.cs`.
