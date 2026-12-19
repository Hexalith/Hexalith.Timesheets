---
id: 1
type: bug
title: "Time Entry submission accepts a default UTC timestamp"
parent: none
covers: []
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-direct-recording-accepts-a-default-submission-timestamp-plan.md"
  - "docs/launch-readiness.md"
after: []
assignee: ""
refined: true
hitl: false
risk: medium
severity: P2
---

# Time Entry submission accepts a default UTC timestamp

## Description

Direct Time Entry submission accepts a default submission timestamp (`0001-01-01T00:00:00Z`) because its offset is zero. Calling `TimeEntry.Handle(SubmitTimeEntriesForApproval, ...)`, `TimeEntrySubmissionCommandService.SubmitAsync`, or `ExternalContributionCommandService.SubmitAsync` with that value emits a `TimeEntrySubmitted` event that `TimeEntryEvidenceProjectionHandler` rejects, blocking projection replay. Reject default submission timestamps at the submission boundary while preserving valid UTC submissions.

## Reproduction

1. In a local Server unit test, start from a valid Draft `TimeEntryState` with verified tenant, actor, contributor, target, and active catalog (using matching `ExternalSource` on the Draft state, or `null` initial state, for `ExternalContributionCommandService.SubmitAsync`).
2. Invoke `TimeEntry.Handle(SubmitTimeEntriesForApproval, ...)` directly, `TimeEntrySubmissionCommandService.SubmitAsync`, and `ExternalContributionCommandService.SubmitAsync` (with automatic `Submitted` policy) using `submittedAtUtc = default` (`0001-01-01T00:00:00Z`).
3. Current source emits `TimeEntrySubmitted` with `SubmittedAtUtc == default`. Replaying that event through `TimeEntryEvidenceProjectionHandler` returns `ProjectionDispatchStatus.Failed` (`DeliveryIdentityConflict`). Expect a submission rejection with zero domain events on `TimeEntry.Handle` and `TimeEntrySubmissionCommandService`, and zero submission events on `ExternalContributionCommandService`.

## Cause Hypothesis

`TimeEntry.ValidateSubmission` checks only whether the timestamp offset is nonzero. The default `DateTimeOffset` has a zero offset, so it bypasses validation before emitting `TimeEntrySubmitted`, whereas `ValidateExternalConfirmation` and `TimeEntryEvidenceProjectionHandler.ValidateEvidence` already exclude the default value.

## Acceptance Criteria

- **BUG-01:** IF the submission timestamp is default, THEN the Time Entry aggregate shall reject submission.
- **BUG-02:** IF the submission timestamp has a nonzero offset, THEN the Time Entry aggregate shall reject submission without normalization.
- **BUG-03:** WHEN the Time Entry aggregate rejects a submission timestamp, it shall emit zero domain events.
- **BUG-04:** IF a submission retry supplies a default timestamp, THEN the Time Entry aggregate shall reject instead of returning no-op.
- **BUG-05:** IF a caller submits through TimeEntrySubmissionCommandService with a default timestamp, THEN the service shall return a rejection.
- **BUG-06:** IF automatic external submission supplies a default timestamp, THEN ExternalContributionCommandService shall reject the submission stage.
- **BUG-07:** WHEN submission accepts a valid UTC instant, the Time Entry aggregate shall emit one submission event preserving that exact instant.
- **BUG-08:** WHEN the evidence projection replays a valid submission event, the projection shall store a Submitted entry.
- **BUG-09 — Regression tests:** WHEN the test suite runs, new regression tests shall fail before the fix.
- **BUG-10 — Regression pass:** WHEN the fix is applied, new regression tests shall pass across every affected case.
- **BUG-11 — No-change proof:** IF the reproduction already passes on current source, THEN the implementer shall record reproducible proof in Notes (superseding BUG-01–BUG-10).

## Verification

| Case | Input | Observable result |
| --- | --- | --- |
| BUG-01–04 | `0001-01-01T00:00:00Z` and `1970-01-01T01:00:00+01:00` on Draft and already-submitted retry | Rejection with zero domain events; no no-op on default retry. |
| BUG-05–06 | `0001-01-01T00:00:00Z` via `TimeEntrySubmissionCommandService` and `ExternalContributionCommandService` (automatic Submitted) | Submission stage rejects with zero submission events. |
| BUG-07–08 | `1970-01-01T00:00:00Z` and a non-epoch UTC instant | One `TimeEntrySubmitted` preserving exact UTC instant; evidence projection stores one `Submitted` entry. |

Extend `TimeEntryAggregateTests`, `TimeEntryAuthorizationTests`, and `ExternalContributionCommandServiceTests`, keeping existing projection validation (`MalformedRecognizedEffectsNeverPublishFreshEvidence`) intact. Run local Debug/source regression suites only; no deployment or launch verdict change.

## References

- parent — none
- finding — _bmad-output/initiative-timesheets/deferred-work.md, Deferred from: code review of bug-direct-recording-accepts-a-default-submission-timestamp-plan (2026-12-19)
- architecture — _bmad-output/initiative-timesheets/architecture/architecture.md, AD-3 — Preserve entry and period decisions independently
- origin — _bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-direct-recording-accepts-a-default-submission-timestamp-plan.md, Code Review
- limits — docs/launch-readiness.md, Launch-Scope Classification

## Notes

- Decision: 2026-12-19. Approved as `medium` risk, `P2` severity in standalone `backlog/` — a default submission timestamp from a direct aggregate or service caller can block evidence projection replay while HTTP and direct-receiver recording paths already reject `default`.
- Decision: 2026-12-19. Keep scope strictly on `TimeEntry.ValidateSubmission` and its submission service callers. Sibling validators (`ValidateCorrection`, `ValidateApprovedCorrection`, `ValidateApprovalDecision`, and `TimesheetPeriod`) share the same omission and remain out of scope for this ticket.
- Verified source locations (2026-12-19): `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs` (`ValidateSubmission`), `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntrySubmissionCommandService.cs`, `src/Hexalith.Timesheets.Server/TimeEntries/ExternalContributionCommandService.cs`, and `src/Hexalith.Timesheets.Projections/TimeEntries/TimeEntryEvidenceProjectionHandler.cs` (`ValidateEvidence`).
