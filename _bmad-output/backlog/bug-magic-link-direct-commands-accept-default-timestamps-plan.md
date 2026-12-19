---
title: 'Reject default timestamps on direct magic-link commands'
type: bugfix
ticket: 2
created: '2026-12-19'
status: built
baseline_revision: '9d59b37a5dd0ffc974d5e465c37f34dedc30d868'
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

The default `DateTimeOffset` passes offset-only checks. Direct issue, adjustment and revocation can write events that prevent projection publication. Confirmation and expiry can load state and authorize before failing.

Reject default timestamps before replay or dependency calls. Use the existing `MagicLinkCommitRejected` marker alone. Apply the same rule to the underlying aggregates, including both use predicates, while preserving valid UTC batches and projection safeguards.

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

</frozen-after-approval>

## Implementation Notes

The oneshot route fits seven small timestamp guards and focused tests using existing fixtures. Risk is medium because invalid events can block capability or evidence replay. JSON strictness belongs to [backlog bug 3](bug-magic-link-processor-uses-permissive-json-deserialization.md). Deployment and the launch verdict remain out of scope.

- Added default timestamp cases to `MagicLinkEventStoreDomainProcessorTests.cs`, `MagicLinkConfirmationCapabilityCommandServiceTests.cs` and `ExternalContributionCommandServiceTests.cs` in `tests/Hexalith.Timesheets.Server.Tests/`. The processor tests count owner replay, gateway and catalog reads, and access checks. The expiry case also requires a UTC validation error because the expiry deadline alone already rejects the default instant.

- Against the original production sources the focused Debug run failed 12 of 229 cases, all new. Direct issue, adjustment and revoke returned success. Confirm and expire enumerated owner history. The aggregate cases reproduced each validation gap.
- In `src/Hexalith.Timesheets.Server/`, `MagicLinks/MagicLinkEventStoreDomainProcessor.cs` now validates timestamps immediately after deserialization. `MagicLinks/MagicLinkConfirmationCapability.cs` and `TimeEntries/TimeEntry.cs` reject default instants on direct aggregate calls. The new issuance error identifies `issuedAtUtc` while the existing offset handling remains intact. All 229 focused cases passed after the change.

- Debug/source restore and build succeeded with zero warnings and errors. The six executables reported 3,892 passed, zero failed and eight default skips. Architecture passed 95, Contracts 110, Server 1,367, Projections 875, Works 76 and Integration 1,369. Integration logged in-process projection retries and exited successfully. Reserved infrastructure, performance and live Dapr tests were skipped. All 64 compiled AppHost configuration checks passed.

## Plan Change Log

## Review Triage Log

Independent quick review found no issues. All verdict counts are zero. No patches or deferrals.

## Verification

- Run `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` and `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false` in a private `run-with-temp` workspace.
- Run `tests/Hexalith.Timesheets.Server.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Server.Tests -class Hexalith.Timesheets.Server.Tests.MagicLinkEventStoreDomainProcessorTests -class Hexalith.Timesheets.Server.Tests.MagicLinkConfirmationCapabilityCommandServiceTests -class Hexalith.Timesheets.Server.Tests.ExternalContributionCommandServiceTests` before and after the fix. Expect new failures first and zero failures afterward.
- Run all six Debug test executables separately, including valid actor batches and capability and evidence projection replay with both malformed-event guards. Run `python3 scripts/check_magic_link_apphost_guards.py --configuration-only`. Expect zero failures and identify any default skips.
