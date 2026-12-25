---
title: 'Retry confirmation after a retained terminal decision'
type: bugfix
ticket: 12
created: '2026-12-24'
status: done
baseline_revision: '6b7a877da4c4306f76d87835ec9bd645adbe3032'
route: oneshot
route_source: pinned
risk: high
review: thorough
review_source: pinned
lenses_ran: [blind-hunter, edge-case-hunter, verification-gap, intent-alignment]
review_loop_iteration: 0
context:
  - '_bmad-output/initiative-timesheets/deferred-work.md'
  - '_bmad-output/initiative-timesheets/architecture/architecture.md'
  - '_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md'
  - 'docs/launch-readiness.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces:** R2, R4, R5

A retained zero-event decision can block confirmation after temporary loss of authority. Adopt published EventStore 7.6.0 and source `7642e92e54ded6f5337a0ab8f86929b34c1ce515`. Only the actor may authorize one successor. Recheck access and owner state, preserve logical identity and the deadline, and require exact readback. Keep legacy no-ops and definitive denials closed.

Verify concurrency, restart, missing status and lost replies against source and packages. Close [DW-195](../../../deferred-work.md#dw-195-recover-workload-confirmation-after-a-retained-terminal-outcome) only after successful tests and review. Keep Platform 4.14 on hold, Stories 3.6, 3.7 and 6.8 blocked, and launch **FAIL**. No deployment.

</frozen-after-approval>

## Implementation Notes

The existing candidate supplied the owner checks and actor-backed fixture. The published contract replaces its provisional wire adapter and removes the test fallback for an unsupported dependency.

- `Directory.Packages.props` selects 7.6.0 for the standalone catalog when the caller supplied no version. The root EventStore checkout matches tag `v7.6.0`. The Builds catalog and all other checkouts stay unchanged.
- `MagicLinkEventStoreDomainProcessor` signals pre-dispatch loss through the contract. `MagicLinkDurableSubmissionService` classifies the original receipt with its observed status, then uses the gateway SDK for the actor-selected successor under the existing deadline. Removed `ConfirmationRetry.cs`. The confirmation service still checks exact owner lineage. Recording keeps its own publication rules.
- `ExternalContributionConfirmationPersistenceTests` uses the retry actor method. The race waits for both requests before actor serialization. The legacy fixture discards the temporary signal before the actor records its no-op. `TimeEntryConfirmationSubmissionServiceTests` covers failed preflight statuses and contradictory successor receipts.

## Plan Change Log

On 2026-12-25 review extended the failure cases to include a stalled submission, loss of a duplicate reply, a second authority outage and approval between attempts. These checks use the same actor and deadline as the original scenarios.

## Review Triage Log

Four reviewers checked the change. The 12 findings comprise 1 high, 9 medium, 2 low, 0 false and 0 uncertain. Two pairs describe the same gaps. All ten groups route to patch. No findings were deferred or rejected.

| Reviewer and finding | Verdict | Disposition and evidence |
| --- | --- | --- |
| Blind 1 · original correlation | High | Patch. A positive event count passed the shared status check without checking the logical correlation. Check the original receipt and status before acceptance. The two wrong-correlation cases require an indeterminate result. |
| Blind 2 · definitive retry refusal | Medium | Patch. A refused successor submission reached the generic error handler. Classify a definitive submit refusal separately and check the policy-refusal log for HTTP 403. |
| Blind 3 · success log | Low | Patch. The predecessor preflight flag incorrectly labeled a fresh commit as already confirmed. Use the successor observation and check both commit and replay logs. |
| Blind 4 · tenant refusal log | Medium | Patch with Edge 1. The previous revoked request could supply the last log entry. Isolate the foreign request by the log count before it. |
| Blind 5 · repeated outage | Medium | Patch. Keep authority unavailable at the successor and restore it for replay. Verify two receiver calls in total and no confirmation. |
| Blind 6 · stale owner evidence | Medium | Patch. Approve the entry between attempts. Assert no second receiver call and unchanged approved and locked history. |
| Blind 7 · contradictory retained marker | Medium | Patch. After a missing preflight status, vary the receipt correlation, status correlation, omission or tenant. None may request a successor. |
| Blind 8 · deadline coverage | Medium | Patch with Verification 2. Consume half the original timeout before a stalled submit and expire the rest with the test clock. |
| Blind 9 · stale work register | Low | Patch. Replace the removed adapter link and reconcile the earlier dependency blocker with the verified versions at closure. |
| Edge 1 · privacy evidence | Medium | Patch with Blind 4. Require exactly one new refusal log from the signed cross-tenant request and check its contents. |
| Verification 1 · duplicate reply loss | Medium | Patch. Lose the original duplicate reply after restart. Check repaired zero-event status and unchanged history before losing the successor reply and recovering the sole event. |
| Verification 2 · unresponsive gateway | Medium | Patch with Blind 8. The successor task ignores cancellation and remains pending when the caller reaches the original deadline. |

Intent alignment confirmed the local scope. The HTTP fixture uses the real submit handler and actor with a gateway adapter, substituted router and in-memory stores. Restart recreates the host with retained actor storage and empty status. This covers the application protocol only. Installed transport and deployment remain unqualified.

## Verification

Use separate `run-with-temp` workspaces for Debug with `source=true` and Release with `source=false`. Set `configuration` and `source` as shell variables only. Exporting `configuration` affects the nested builds in the architecture probes.

- `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=$configuration -p:UseHexalithProjectReferences=$source -m:1 /nr:false`
- `dotnet build Hexalith.Timesheets.slnx --configuration $configuration --no-restore -p:UseHexalithProjectReferences=$source -warnaserror -m:1 /nr:false`
- Run `tests/$project/bin/$configuration/net11.0/$project -noColor` for the six xUnit projects. Use the filters below for the focused suites.
- `python3 scripts/check_magic_link_apphost_guards.py --configuration-only --configuration $configuration`

For Server, select the following classes with one `-class` per name under `Hexalith.Timesheets.Server.Tests` and add `-parallel none`. Run the full Server suite separately.

- `TimeEntryConfirmationSubmissionServiceTests`
- `TimeEntryRecordSubmissionServiceTests`
- `MagicLinkDurableSubmissionServiceTests`
- `AuthorizationServiceTests`
- `TimeEntryAuthorizationTests`

For IntegrationTests, use `-class Hexalith.Timesheets.IntegrationTests.ExternalContributionConfirmationPersistenceTests -class Hexalith.Timesheets.IntegrationTests.ExternalContributionRecordingPersistenceTests -verbose`.

The graph check inspected Timesheets project assets for Aspire, Client, Contracts, DomainService, Server, ServiceDefaults and Testing. Debug used EventStore project references at `7642e92e54ded6f5337a0ab8f86929b34c1ce515` (tag `v7.6.0`). Release used NuGet.org packages at 7.6.0 with that repository commit in all seven manifests and no external project references.

### Results on 2026-12-25

| Final check | Debug/source | Release/package |
| --- | --- | --- |
| Restore and warnings-as-errors build | Passed, 0 warnings | Passed, 0 warnings |
| Server including 715 focused cases | 1,599 passed | 1,599 passed |
| Confirmation persistence | 24 passed | 24 passed |
| Recording persistence | 85 passed | 85 passed |
| Architecture, Contracts, Projections, Works | 95, 110, 875, 76 passed | 95, 110, 875, 76 passed |
| AppHost guard script | Passed | Passed |

The integration rows count only the two named classes. The earlier unfiltered runs completed the then-current 106 cases from those classes. I interrupted both runs to rebuild the review fixes. The active 10,000-entry tests reported a disposed TestServer in Debug and cancellation in Release. Neither unfiltered run counts as a pass. Both workspace wrappers retained exit code 130 from that interrupt at cleanup. The table uses the individual final build, xUnit and guard reports. The guard script exercised configuration, endpoint models and graph construction without starting services.

Four Release architecture cases initially failed when an exported `configuration=Release` affected their nested Debug builds. Removing that environment variable restored all 95 cases. Two existing wall-clock tests failed once each under parallel load. Release's `CompletedProbeWinsOverSimultaneousDefinitiveSubmitRefusal` passed with all three inputs in three isolated repetitions per configuration and in both final Server suites. Debug's `StalledStatusTransportSubmitsOnceWithinThePollingDeadline` passed in the focused suite and full Debug rerun with `-parallel none`. No test timeout changed.

### Local acceptance decision

Story 3.12 and DW-195 passed the requested local verification and review on 2026-12-25. Concurrent retries after status loss reached one successor. A lost duplicate acknowledgement preserved the zero-event predecessor. A lost successor acknowledgement left one confirmation that a later authorized replay read without another submission. The event identity, original causation and correlation, approval and lock checks held. Ambiguous history and definitive refusal produced no additional effect.

DW-201 remains an independent AppHost check. Platform 4.14 stays on hold, Stories 3.6, 3.7 and 6.8 remain blocked and in progress, and launch remains **FAIL**. No deployment took place.
