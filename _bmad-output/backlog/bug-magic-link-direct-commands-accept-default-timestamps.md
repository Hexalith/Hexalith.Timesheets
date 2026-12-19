---
id: 2
type: bug
title: "Magic-link direct commands accept default timestamps"
parent: none
covers: []
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-direct-recording-accepts-a-default-submission-timestamp-plan.md"
  - "docs/launch-readiness.md"
after: [1]
assignee: ""
refined: true
hitl: false
risk: medium
severity: P2
---

# Magic-link direct commands accept default timestamps

## Description

Direct EventStore dispatch of `CommitMagicLinkIssue`, `CommitMagicLinkUse`, and `CommitMagicLinkTransition` accepts a default UTC timestamp (`0001-01-01T00:00:00Z`), and the downstream `MagicLinkConfirmationCapability` and `TimeEntry` adjustment validators share the same omission. Direct dispatch of issue, adjustment use, or revocation with a default timestamp persists events that park capability or evidence projections. Reject default timestamps before state loading in the domain processor and in each affected aggregate validator.

## Reproduction

1. In a local Server test, dispatch `CommitMagicLinkIssue` (`IssuedAtUtc = default`, future UTC `ExpiresAtUtc`), `CommitMagicLinkUse` (`Action = Adjust`, `UsedAtUtc = default`), and `CommitMagicLinkTransition` (`Action = Revoke`, `AtUtc = default`) to `MagicLinkEventStoreDomainProcessor.ProcessAsync` with valid tenant, actor, and state.
2. Also invoke `MagicLinkConfirmationCapability` (`HandleIssue`, `HandleUse`, `HandleRevoke`, `HandleExpire`) and `TimeEntry.Handle(AdjustTimeThroughMagicLink, ...)` directly with `default` timestamps, and dispatch `CommitMagicLinkUse` (`Action = Confirm`) and `CommitMagicLinkTransition` (`Action = Expire`) with `default` timestamps while counting state/catalog reads and authorization calls.
3. Current source persists `StoredMagicLinkIssued`, `StoredMagicLinkUsed` plus `StoredTimeEntryAdjusted`, and `StoredMagicLinkRevoked` with default timestamps, which `MagicLinkConfirmationCapabilityProjectionHandler` parks and `TimeEntryEvidenceProjectionHandler` fails. `Confirm` and `Expire` also execute state reads and authorization before failing downstream. Expect immediate rejection with zero events, zero state/catalog reads, and zero authorization calls.

## Cause Hypothesis

The direct-command handlers for issue, use, and transition in `MagicLinkEventStoreDomainProcessor`, along with `MagicLinkConfirmationCapability` (`ValidateIssue`, `ValidateTransition`, `ValidateUse`) and `TimeEntry.ValidateExternalAdjustment`, check only whether the timestamp offset is nonzero. The default `DateTimeOffset` has a zero offset and bypasses those checks.

## Acceptance Criteria

- **BUG-01:** IF CommitMagicLinkIssue supplies a default issuance timestamp, THEN the domain processor shall reject the command before catalog lookup.
- **BUG-02:** IF CommitMagicLinkUse supplies a default usage timestamp, THEN the domain processor shall reject the command before state loading.
- **BUG-03:** IF CommitMagicLinkTransition supplies a default transition timestamp, THEN the domain processor shall reject the command before state loading.
- **BUG-04:** WHEN the domain processor rejects a default magic-link timestamp, it shall return only the existing rejection marker.
- **BUG-05:** IF a direct caller passes a default timestamp to MagicLinkConfirmationCapability, THEN the aggregate shall reject issuance, use, revocation, or expiry.
- **BUG-06:** IF external adjustment receives a default timestamp, THEN the Time Entry aggregate shall reject the adjustment.
- **BUG-07:** WHEN a magic-link command supplies a valid UTC timestamp, the domain processor shall preserve existing issuance, use, and transition behavior.
- **BUG-08:** WHEN capability and evidence projections replay valid magic-link events, both projections shall publish without parking or failure.
- **BUG-09 — Regression tests:** WHEN the test suite runs, new regression tests shall fail before the fix.
- **BUG-10 — Regression pass:** WHEN the fix is applied, new regression tests shall pass across every affected case.
- **BUG-11 — No-change proof:** IF the reproduction already passes on current source, THEN the implementer shall record reproducible proof in Notes (superseding BUG-01–BUG-10).

## Verification

| Case | Input | Observable result |
| --- | --- | --- |
| BUG-01–04 | `CommitMagicLinkIssue`, `CommitMagicLinkUse` (`Confirm` and `Adjust`), `CommitMagicLinkTransition` (`Revoke` and `Expire`) with `0001-01-01T00:00:00Z` | Only `MagicLinkCommitRejected`; zero capability or Time Entry events; zero state/catalog reads; zero authorization calls. |
| BUG-05–06 | Direct `MagicLinkConfirmationCapability` (`HandleIssue`, `HandleUse`, `HandleRevoke`, `HandleExpire`, `IsValidForUse`, `IsValidForAdjustment`) and `TimeEntry.Handle(AdjustTimeThroughMagicLink, ...)` with `default` | Rejection with zero domain events for `Handle*` methods; `false` for `IsValidForUse` and `IsValidForAdjustment`. |
| BUG-07–08 | Valid UTC instants across issue, confirm, adjust, revoke, and expire | Existing emitted batches unchanged; capability and evidence projections publish without parking or failure. |

Extend `MagicLinkEventStoreDomainProcessorTests`, `MagicLinkConfirmationCapabilityCommandServiceTests`, and `TimeEntryAggregateTests` / `ExternalContributionCommandServiceTests`, retaining existing projection guards (`DefaultTerminalTimestampIsParkedWithoutPublishing` and `MalformedRecognizedEffectsNeverPublishFreshEvidence`). Run local Debug/source regression suites only; no deployment or launch verdict change.

## References

- parent — none
- finding — _bmad-output/initiative-timesheets/deferred-work.md, Deferred from: code review of bug-direct-recording-accepts-a-default-submission-timestamp-plan (2026-12-19)
- architecture — _bmad-output/initiative-timesheets/architecture/architecture.md, AD-5 — Confirm the recorded contribution exactly once
- origin — _bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-direct-recording-accepts-a-default-submission-timestamp-plan.md, Code Review
- limits — docs/launch-readiness.md, Launch-Scope Classification

## Notes

- Decision: 2026-12-19. Approved as `medium` risk, `P2` severity in standalone `backlog/` — malformed direct magic-link commands can persist unprojectable events that park capability or evidence projections while HTTP magic-link paths supply clock UTC instants.
- Decision: 2026-12-19. Ordered `after: [1]` because both tickets edit `TimeEntry.cs` validators and tests; no runtime behavior depends on ticket 1.
- Verified source locations (2026-12-19): `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs` (`ProcessAsync` inline use, `ProcessIssueAsync`, `ProcessTransitionAsync`), `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkConfirmationCapability.cs` (`ValidateIssue`, `ValidateTransition`, `ValidateUse`), `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs` (`ValidateExternalAdjustment`), `src/Hexalith.Timesheets.Projections/MagicLinks/MagicLinkConfirmationCapabilityProjectionHandler.cs`, and `src/Hexalith.Timesheets.Projections/TimeEntries/TimeEntryEvidenceProjectionHandler.cs`.
- Note that `ExpiresAtUtc == default` is already rejected by `ExpiresAtUtc <= issuedAtUtc` and clock expiry checks, while `ProcessRecordAsync`, `ProcessConfirmationAsync`, and `ProcessExportAsync` already reject default timestamps.
