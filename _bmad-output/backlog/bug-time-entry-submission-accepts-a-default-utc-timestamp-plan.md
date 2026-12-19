---
title: 'Time Entry submission accepts a default UTC timestamp'
type: bugfix
ticket: 1
created: '2026-12-19'
status: built
baseline_revision: 'b94f0ee1faa9547d574daaa7c44d53c17e9f0702'
route: oneshot
route_source: auto
risk: medium
review: quick
review_source: pinned
lenses_ran: [quick]
review_loop_iteration: 0
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-direct-recording-accepts-a-default-submission-timestamp-plan.md"
  - "docs/launch-readiness.md"
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `TimeEntry.ValidateSubmission` checks only `submittedAtUtc.Offset != TimeSpan.Zero`, so the default `DateTimeOffset` (`0001-01-01T00:00:00Z`) bypasses validation on `TimeEntry.Handle(SubmitTimeEntriesForApproval, ...)`, `TimeEntrySubmissionCommandService.SubmitAsync`, and `ExternalContributionCommandService.SubmitAsync`, emitting a `TimeEntrySubmitted` event that `TimeEntryEvidenceProjectionHandler` rejects and blocking projection replay.

**Approach:** Reject `default` submission timestamps alongside nonzero offsets in `TimeEntry.ValidateSubmission` while preserving valid UTC submissions (including Unix epoch) and keeping sibling validators (`ValidateCorrection`, `ValidateApprovedCorrection`, `ValidateApprovalDecision`, `TimesheetPeriod`) out of scope.

- **BUG-01:** IF the submission timestamp is default, THEN the Time Entry aggregate shall reject submission.
- **BUG-02:** IF the submission timestamp has a nonzero offset, THEN the Time Entry aggregate shall reject submission without normalization.
- **BUG-03:** WHEN the Time Entry aggregate rejects a submission timestamp, it shall emit zero domain events.
- **BUG-04:** IF a submission retry supplies a default timestamp, THEN the Time Entry aggregate shall reject instead of returning no-op.
- **BUG-05:** IF a caller submits through `TimeEntrySubmissionCommandService` with a default timestamp, THEN the service shall return a rejection.
- **BUG-06:** IF automatic external submission supplies a default timestamp, THEN `ExternalContributionCommandService` shall reject the submission stage.
- **BUG-07:** WHEN submission accepts a valid UTC instant, the Time Entry aggregate shall emit one submission event preserving that exact instant.
- **BUG-08:** WHEN the evidence projection replays a valid submission event, the projection shall store a `Submitted` entry.
- **BUG-09:** WHEN the test suite runs, new regression tests shall fail before the fix.
- **BUG-10:** WHEN the fix is applied, new regression tests shall pass across every affected case.
- **BUG-11:** IF the reproduction already passes on current source, THEN the implementer shall record reproducible proof in Notes (superseding BUG-01–BUG-10).

</frozen-after-approval>

## Implementation Notes

Selected `oneshot` because the production fix is a single condition update in `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs` (`ValidateSubmission`) plus focused regression tests across three Server test suites (`TimeEntryAggregateTests`, `TimeEntryAuthorizationTests`, `ExternalContributionCommandServiceTests`) totaling under 100 changed lines across 4 files. Risk is `medium` per the ticket because an emitted default submission timestamp blocks evidence projection replay. Sibling validators and deployment/launch verdicts remain out of scope.

- Added regression tests before modifying production code in `tests/Hexalith.Timesheets.Server.Tests/TimeEntryAggregateTests.cs` (`SubmitRejectsDefaultAndNonUtcTimestampsOnDraftAndRetry`, `SubmitAcceptsValidUtcInstantsAndPreservesExactTimestamp`), `tests/Hexalith.Timesheets.Server.Tests/TimeEntryAuthorizationTests.cs` (`ProjectSubmissionRejectsDefaultTimestampWithZeroDomainEvents`), and `tests/Hexalith.Timesheets.Server.Tests/ExternalContributionCommandServiceTests.cs` (`SubmitExternalTimeEntrySubmittedPolicyRejectsDefaultTimestampAtSubmissionStage`).
- Verified BUG-09 before the fix: running the three focused classes against unmodified `TimeEntry.cs` exited 1 (154 total, 5 failed, 0 skipped), failing exclusively on the five `default` timestamp cases (Draft direct, already-submitted retry returning `NoOp`, `TimeEntrySubmissionCommandService.SubmitAsync`, and `ExternalContributionCommandService.SubmitAsync` from `null` and matching-source Draft states).
- Updated `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs` (`ValidateSubmission`) to check `submittedAtUtc == default || submittedAtUtc.Offset != TimeSpan.Zero` with field `"submittedAtUtc"`, code `"utc-required"`, and message `"Submission timestamp must be a valid UTC instant."` matching `ValidateExternalConfirmation`.
- Rebuilt `Hexalith.Timesheets.slnx` in Debug/source mode with `-warnaserror` (0 warnings, 0 errors). Focused Server classes passed 154/154 (0 failed); focused `TimeEntryEvidenceProjectionHandlerTests` passed 90/90 (0 failed, keeping `MalformedRecognizedEffectsNeverPublishFreshEvidence`, `DirectRecordingAtUnixEpochReplaysSubmittedWithBothEvents`, and non-epoch UTC `Submitted` replay intact).
- Ran all six Debug executables individually: `ArchitectureTests` 95/0/0, `Contracts.Tests` 110/0/0, `Server.Tests` 1,355/0/0, `Projections.Tests` 875/0/0, `Works.Tests` 76/0/0, `IntegrationTests` 1,377 total (1,369 passed, 0 failed, 8 default skips for reserved infrastructure/perf lanes, `TIMESHEETS_LIVE_DAPR=1`, and `TIMESHEETS_PERF=1`). All 64 compiled AppHost configuration-only guards passed (`scripts/check_magic_link_apphost_guards.py --configuration-only`). No deployment or launch verdict change is claimed.

## Plan Change Log

## Review Triage Log

Quick review found no issues across BUG-01 through BUG-10, scope boundaries, architectural invariants, or repository coding rules. No patches or deferrals.

## Verification

**Commands:**
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` -- expected: exits 0.
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false` -- expected: exits 0 with 0 warnings and 0 errors.
- `tests/Hexalith.Timesheets.Server.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Server.Tests -class Hexalith.Timesheets.Server.Tests.TimeEntryAggregateTests` -- expected: fails on the new default-timestamp regression cases before the fix (BUG-09) and passes with 0 failures after the fix (BUG-01–BUG-04, BUG-07, BUG-10).
- `tests/Hexalith.Timesheets.Server.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Server.Tests -class Hexalith.Timesheets.Server.Tests.TimeEntryAuthorizationTests` -- expected: fails on the new default-timestamp service case before the fix (BUG-09) and passes with 0 failures after the fix (BUG-05, BUG-10).
- `tests/Hexalith.Timesheets.Server.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Server.Tests -class Hexalith.Timesheets.Server.Tests.ExternalContributionCommandServiceTests` -- expected: fails on the new default-timestamp automatic submission cases before the fix (BUG-09) and passes with 0 failures after the fix (BUG-06, BUG-10).
- `tests/Hexalith.Timesheets.Projections.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Projections.Tests -class Hexalith.Timesheets.Projections.Tests.TimeEntryEvidenceProjectionHandlerTests` -- expected: passes with 0 failures, preserving `MalformedRecognizedEffectsNeverPublishFreshEvidence` and valid `Submitted` replay across Unix epoch and non-epoch UTC instants (BUG-08).
- Run all six built Debug xUnit v3 test executables individually (`ArchitectureTests`, `Contracts.Tests`, `Server.Tests`, `Projections.Tests`, `Works.Tests`, `IntegrationTests`) and `DOTNET_CLI_HOME=/tmp/dotnet-cli-home python3 scripts/check_magic_link_apphost_guards.py --configuration-only` -- expected: 0 failures across every executable and guard check, reporting any default skips separately.
