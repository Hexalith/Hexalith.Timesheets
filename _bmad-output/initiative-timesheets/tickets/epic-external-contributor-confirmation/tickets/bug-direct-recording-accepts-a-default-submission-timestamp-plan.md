---
title: 'Reject invalid direct recording timestamps before writing Time Entry events'
type: bugfix
ticket: 8
created: '2026-12-19'
status: built
baseline_revision: 'fb06dfc10788099b88a1db0d18966f9767c57f13'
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
  - "_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md"
  - "docs/launch-readiness.md"
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces:** R2, R4

A direct EventStore recording can persist a default submission instant that prevents evidence replay. Validate timestamps before recording under either policy, matching the existing HTTP rule and preserving server authority, EventStore ownership and historical replay.

- BUG-01 (R2) If the instant is default, the receiver shall reject the whole command.
- BUG-02 (R2) If the offset is nonzero, the receiver shall reject the input without normalization.
- BUG-03 (R4) When rejecting either timestamp, the receiver shall return only the existing rejection marker and leave owner and projection empty.
- BUG-04 (R4) When automatic submission accepts UTC input, the batch shall contain one recording followed by one submission.
- BUG-05 (R4) When that pair is applied and replayed, the owner and single projected entry shall be Submitted with both events in projection lineage.
- BUG-06 (R2) When Draft policy accepts UTC input, the receiver shall record a single Draft with the original external source.
- BUG-07 (R4) When submitting automatically, the event shall preserve the tenant, entry, submitter and exact UTC instant.
- R2, R4 If the actor mismatches or the catalog is stale, valid UTC shall still produce zero business effects.

</frozen-after-approval>

## Implementation Notes

The receiver already rejects nonzero offsets. One adjacent check and focused tests suffice. A bad timestamp can prevent a projection rebuild, so risk is medium. Scope excludes publication failure (3.9), magic-link polling (3.10), migration and deployment.

- Added direct policy, actor and catalog cases to `MagicLinkEventStoreDomainProcessorTests.cs`. With only the new tests and the original receiver, the focused Server command exited 1. Of 103 cases, only the Draft and Submitted default cases failed. Both returned `IsRejection == false`.
- Added the default check in `MagicLinkEventStoreDomainProcessor.ProcessRecordAsync` before catalog access. The existing offset check and rejection marker remain in place. The same 103 tests passed after correction.
- Added rejection and stored-pair replay to `TimeEntryEvidenceProjectionHandlerTests.cs`. All 88 focused tests passed. The Debug/source solution built without warnings or errors. The pre-edit Aspire model-only run exited 0 with no running AppHost reported by `aspire describe`.

- A disposable Debug test project reused `RecordDirectlyAsync` and sent each returned batch, serialized with its wrapper names and sequence numbers, through `TimeEntryEvidenceProjectionHandler` into `InMemoryReadModelStore`. All eight cases passed. The six refusals left the entry key absent. Draft retained the source and one recording. Submitted retained the source and both events in order. The permanent suites test those boundaries separately to keep their project references unchanged.

- Six Debug executables passed 3,668 tests with zero failures. Architecture passed 95, Contracts 110, Server 1,184, Projections 873, Works 76 and Integration 1,330. Eight performance and infrastructure cases skipped by default. All 64 configuration-only AppHost probes passed. No live or deployed acceptance is claimed.

## Plan Change Log

## Review Triage Log

Quick review found no issues across BUG-01 through BUG-07 and the R2/R4 authority controls. No patches or deferrals.

## Verification

Run in a disposable workspace under `run-with-temp`. Reproduce the default failure first. If all cases already pass, retain proof and leave behavior unchanged.

- `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false`
- `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`
- `tests/Hexalith.Timesheets.Server.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Server.Tests -class Hexalith.Timesheets.Server.Tests.MagicLinkEventStoreDomainProcessorTests` covers both policies with default, UTC epoch and the same epoch at +01:00, plus authority controls.
- `tests/Hexalith.Timesheets.Projections.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Projections.Tests -class Hexalith.Timesheets.Projections.Tests.TimeEntryEvidenceProjectionHandlerTests` checks stored rows and lineage.
- Run each of the six Debug test executables individually, then `python3 scripts/check_magic_link_apphost_guards.py --configuration-only`. Require zero failures and report any skips separately.
