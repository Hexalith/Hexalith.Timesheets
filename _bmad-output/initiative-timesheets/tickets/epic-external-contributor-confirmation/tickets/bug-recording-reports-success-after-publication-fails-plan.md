---
title: 'Recording reports success after publication fails'
type: bugfix
ticket: 9
created: '2026-12-19'
status: built
baseline_revision: '067563aae6c7163ceef6b5a02d4533fc55cda3b3'
route: full
route_source: auto
risk: medium
review: quick
review_source: pinned
lenses_ran:
  - quick
review_loop_iteration: 0
context:
  - _bmad-output/initiative-timesheets/deferred-work.md
  - _bmad-output/initiative-timesheets/architecture/architecture.md
  - _bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md
  - docs/launch-readiness.md
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces:** R2, R4, R5

**Problem:** When the EventStore 7.0.1 gateway acknowledges a recording with `ResultPayloadOmissionReason.PublishFailed` and command status is absent, `MagicLinkDurableSubmissionService.SubmitAndReadStatusWithPreflightAsync` still enables owner-stream recovery, so `TimeEntryRecordSubmissionService` reports `committed` (HTTP 202) from persisted events even though publication failed.

**Approach:** Inspect `SubmitCommandResponse.ResultPayloadOmissionReason` on the recording observation path so explicit `PublishFailed` immediately withholds success (opaque HTTP 403 and one `indeterminate-commit`), restrict missing-status recovery to `null` or `InFlight`, and verify the Draft/Submitted matrix in unit and composed HTTP tests.

## Boundaries & Constraints

**Always:**
- Persist exclusively via `Hexalith.EventStore`; keep authorization fail-closed and HTTP/log outputs opaque (no tenant, actor, entry, request ID, token, comment, or gateway details).
- Withhold success on explicit `ResultPayloadOmissionReason.PublishFailed` even with a matching owner batch; return `false`, opaque HTTP 403, and one `indeterminate-commit` log with one submit and one batch.
- Preserve `InFlight` and omitted-reason (`null`) verification within the original single deadline without resubmitting, honoring terminal `PublishFailed` status and caller cancellation.
- Show the new `PublishFailed` omission regression test failing before the fix and passing afterward.
- Follow C# standards (one type per `.cs` file, XML docs, `-warnaserror`, Debug with `-p:UseHexalithProjectReferences=true`).

**Never:**
- Alter non-recording callers (`ProjectTimeEntryWorkflowSubmission`, `TimeEntryConfirmationSubmissionService`, `SubmitIssueAsync`/`SubmitUseAsync`/`SubmitTransitionAsync`, `EventStoreApprovedTimeExportAuditRecorder`, `TimesheetPeriodDurableCoordinator`).
- Touch magic-link issue/use submit-refusal polling owned by ticket `3.10` (`bug-magic-link-issue-and-use-keep-polling-after-refusal.md`, DW-214).
- Alter the `null`-reason control or address DW-196 (lost terminal status without explicit reason) or DW-198 (retained v2 comments).
- Edit `AppHost`, `ServiceDefaults`, `references/`, packages, release config, or public API contracts.

## I/O & Edge-Case Matrix

| ID | Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----|----------|--------------|---------------------------|----------------|
| R2, R4, R5 (BUG-01–03) | Explicit `PublishFailed` omission (Draft & Submitted) | Status absent; ack matches `MessageId`/`CorrelationId` with `PublishFailed`; exact actor-bound batch available | `false`; 1 submit, 1 batch, 0 extra effects; 1 `indeterminate-commit` (no `committed`/`already-recorded`/`policy-refusal`); no protected details | Opaque HTTP 403 |
| R2, R4 (BUG-04) | `InFlight` with exact batch (Draft & Submitted) | Same fixture with only reason set to `InFlight`; status absent before/after readback; exact batch available | Matches `null` control: `true`, HTTP 202, 1 submit, 1 batch, 1 `committed` | No error expected |
| R2, R4 (BUG-04) | `InFlight` without proof | `InFlight` ack; status absent; owner stream missing or mismatched | `false`, 1 submit, 1 `indeterminate-commit` | Opaque HTTP 403 |
| R2, R4 (BUG-04–06) | `InFlight` -> `Completed`, and preflight `Completed` | `InFlight` with absent evidence then matching `Completed` + exact batch; separate preflight `Completed` run | Retry without resubmit -> 1 submit, HTTP 202, `committed`; preflight `Completed` -> 0 submits, HTTP 202, `already-recorded` | No error expected |
| R4 (BUG-05–06) | Terminal `PublishFailed` status or invalid ack/receipt | `PublishFailed` status before/after owner read, foreign ack IDs, or mismatched receipt/actor/payload/sequence | `false`, 1 `indeterminate-commit`, preserves all checks, no extra owner effects | Opaque HTTP 403 |
| R4 | Unknown future omission reason | Unrecognized `ResultPayloadOmissionReason` value with absent status | Fails closed: disables recovery (`canRecover = false`); requires `Completed` status | Opaque HTTP 403 if unverified |
| R2, R4 (BUG-06–07) | Stall to timeout vs caller cancel | `InFlight` ack; stall reads past deadline OR cancel caller token first | Single shared deadline timeout -> `false`, opaque 403, `indeterminate-commit`; cancel propagates `OperationCanceledException` without that log | Opaque 403 on timeout; rethrow on cancel |
| R4 | Omitted-reason (`null`) control | Existing `ResultPayloadOmissionReason == null` fixtures | Unchanged recovery and restart control behavior | Unchanged |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs` (`L661-806`, edit `L713-721`) -- `SubmitAndReadStatusWithPreflightAsync` validates `SubmitCommandResponse` and sets `canRecover`. Only `TimeEntryRecordSubmissionService` passes `enforceRecordingStatus: true` and `tryRecoverCommit`.
- `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs` (`L67-181`) -- Maps `default` observation to `false` + `ExternalRecordingLog.IndeterminateCommit` and propagates caller `OperationCanceledException`. No change expected.
- `src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs` (`L21-79`, `L132-138`) -- Maps `SubmitAsync` `true` -> HTTP 202, `false` -> opaque HTTP 403. No change expected.
- `references/Hexalith.EventStore/src/Hexalith.EventStore.Contracts/Commands/SubmitCommandResponse.cs` (`L12-19`) & `ResultPayloadOmissionReason.cs` (`L5-14`) -- Read-only EventStore 7.0.1 contract (`InFlight = 0`, `PublishFailed = 1`).
- `tests/Hexalith.Timesheets.Server.Tests/TimeEntryRecordSubmissionServiceTests.cs` (`L830-1067`, helpers `L1255-1359`) -- Reuse `PollingTestTimeProvider`, `RecordingOutcomeTestLogger`, `GatewayWithRecoveryStatus`, `RecoveryPage`, `Polling`, `Service`.
- `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs` (`L698-1301`) -- `ComposedConfirmationHost` / `ActorBackedGatewayClient` (`L1208-1235`); add default-null hooks for submit response and status scripting.
- `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionRecordingPersistenceTests.cs` (`L35-180`, `L345-408`) -- Keep `RecordingWithFailedPublicationRecoversOwnerBatchAfterRestartWhenStatusIsLost` intact as `null` control; add isolated Draft/Submitted HTTP tests for BUG-01–07.

## Tasks & Acceptance

**Execution:**
- [x] `tests/Hexalith.Timesheets.Server.Tests/TimeEntryRecordSubmissionServiceTests.cs` -- Add Draft/Submitted unit tests for the full I/O Matrix (running `PublishFailed` omission first to record red regression proof) -- Verifies deterministic service behavior and before/after regression evidence.
- [x] `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs` -- In `SubmitAndReadStatusWithPreflightAsync` (`L715-721`), return `default` when `enforceRecordingStatus && accepted.ResultPayloadOmissionReason == ResultPayloadOmissionReason.PublishFailed`, and require `accepted.ResultPayloadOmissionReason is null or ResultPayloadOmissionReason.InFlight` for `canRecover` -- Honors explicit `PublishFailed` immediately, fails closed on unknown reasons, and preserves `InFlight`, `null` control, and non-recording callers.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs` -- Add default-null hooks on `ComposedConfirmationHost` / `ActorBackedGatewayClient` to script `SubmitCommandResponse` (`ResultPayloadOmissionReason`, ack IDs) and status responses -- Enables isolated composed HTTP tests without altering existing tests.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionRecordingPersistenceTests.cs` -- Add isolated Draft/Submitted composed HTTP tests (shared tenant, actor, entry, source, external request ID, clock, deadline) covering BUG-01–07 (HTTP 202/403, single outcome log, privacy, submit counts, retained history) -- Proves end-to-end endpoint, service, logger, and EventStore actor state.

**Acceptance Criteria:**
- BUG-01 (R4): IF status is absent after explicit `PublishFailed`, THEN recording shall withhold success even with a matching owner batch.
- BUG-02 (R5): WHEN publication failure leaves recording unverified, the endpoint shall return opaque HTTP 403 without protected details.
- BUG-03 (R2): WHEN publication failure leaves recording unverified, the service shall log exactly one `indeterminate-commit` outcome.
- BUG-04 (R2): WHEN the gateway reports `InFlight`, the observer shall preserve same-identity verification within the original deadline.
- BUG-05 (R4): IF terminal status reports `PublishFailed` before verification finishes, THEN recording shall refuse success.
- BUG-06 (R4): WHEN the observer retries a read, it shall preserve the original command without resubmitting.
- BUG-07 (R2): WHEN the caller cancels observation, the service shall propagate `OperationCanceledException` without logging `indeterminate-commit`.
- Regression evidence: The new `PublishFailed` omission test shall fail on `067563aae6c7163ceef6b5a02d4533fc55cda3b3` before the fix and pass afterward.

## Implementation Notes

- Red regression proof on `067563aae6c7163ceef6b5a02d4533fc55cda3b3` before the production fix: `TimeEntryRecordSubmissionServiceTests` failed 6/169 cases (`ExplicitPublishFailedOmissionWithholdsSuccessEvenWithMatchingOwnerBatch` for Draft and Submitted returned `True` instead of `False`, and `UnknownOmissionReasonDisablesRecoveryAndRequiresCompletedStatus` recovered 4 cases instead of disabling recovery).
- Updated [MagicLinkDurableSubmissionService.cs](../../../../../src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs) (`L715-726`) to return `default` on `enforceRecordingStatus && accepted.ResultPayloadOmissionReason == ResultPayloadOmissionReason.PublishFailed` and restrict `canRecover` to `accepted.ResultPayloadOmissionReason is null or ResultPayloadOmissionReason.InFlight`.
- Extended [TimeEntryRecordSubmissionServiceTests.cs](../../../../../tests/Hexalith.Timesheets.Server.Tests/TimeEntryRecordSubmissionServiceTests.cs), [ExternalContributionConfirmationPersistenceTests.cs](../../../../../tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs), and [ExternalContributionRecordingPersistenceTests.cs](../../../../../tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionRecordingPersistenceTests.cs) across Draft and Submitted policies while preserving `RecordingWithFailedPublicationRecoversOwnerBatchAfterRestartWhenStatusIsLost` unchanged.
- Post-fix local verification passed: Debug/source `-warnaserror` build (0 warnings), Architecture (95), Contracts (110), Server (1,220 including 169 recording cases), Works (76), Projections (873), Integration (1,346 passed / 8 expected skips including 44 recording + 14 confirmation cases), and `check_magic_link_apphost_guards.py --configuration-only`.
- Applied 4 `quick`-review test patches (single-deadline second-read clamping + `ConcurrentQueue` in `TimeEntryRecordSubmissionServiceTests`, `ReadbackTimeout = 2 s` for composed caller cancellation, `InFlight` without owner proof + `InFlight` -> mismatched `Completed` receipt cases across Draft/Submitted in both suites, and isolated per-case seeded `storage` fixtures in `ExplicitPublishFailedOmissionWithholdsSuccessWhileInFlightRecoversSamePersistedBatch`).
- Final post-patch local verification passed: Debug/source `-warnaserror` build (0 warnings), Architecture (95), Contracts (110), Server (1,226 including 175 recording cases), Works (76), Projections (873), Integration (1,354 passed / 8 expected skips including 52 recording cases), and `check_magic_link_apphost_guards.py --configuration-only`.

## Plan Change Log

## Review Triage Log

### Pass 1 (`quick`) — verdicts: 0 high, 4 medium, 0 low, 0 false, 0 maybe-false

| Finding | Verdict | Route | Evidence |
| --- | --- | --- | --- |
| `TimeEntryRecordSubmissionServiceTests.cs:1599-1661` (`InFlightStallHonorsSingleDeadlineAndCallerCancellationPropagatesWithoutLogging`) does not prove single-deadline clamping across a second read and uses unsynchronized `List<CancellationToken>` | medium | patch | Verified at `L1617,1629,1649-1650`: `Polling(100, 40)` advances 10 ms + 50 ms synchronously without awaiting read #2, and even if read #2 started at 50 ms its 40 ms `ReadbackTimeout` (90 ms) would expire before 100 ms; `readTokens` is an unsynchronized `List`. Patch to await read #2 with `Polling(65, 40)` so read #2 clamps at 15 ms, and switch `readTokens` to `ConcurrentQueue<CancellationToken>`. |
| `ExternalContributionRecordingPersistenceTests.cs:611-666` (`InFlightComposedStallHonorsSingleDeadlineAndCallerCancellationPropagatesWithoutLogging`) keeps `ReadbackTimeout = 80 ms` when `cancelCaller` is `true` | medium | patch | Verified at `L613-614`: `Timeout` rises to 5 s while `ReadbackTimeout` remains 80 ms, risking timeout-driven cancellation under scheduling jitter instead of caller cancellation. Patch to set `ReadbackTimeout = cancelCaller ? TimeSpan.FromSeconds(2) : TimeSpan.FromMilliseconds(80)`. |
| Missing `InFlight` without owner proof in `ExternalContributionRecordingPersistenceTests.cs` (`BUG-04`) and missing `InFlight` -> mismatched `Completed` receipt in both suites (`BUG-05–06`) | medium | patch | Verified across `ExternalContributionRecordingPersistenceTests.cs:344-687` and `TimeEntryRecordSubmissionServiceTests.cs:1345-1546`: composed HTTP tests omit `InFlight` with absent owner evidence (`MissingStream` -> 403 + `indeterminate-commit`), and neither suite covers `InFlight` followed by a mismatched `Completed` receipt (`CorrelationId`/`EventCount`/`AggregateId`). Patch both test files to add these Draft/Submitted cases. |
| `ExternalContributionRecordingPersistenceTests.cs:344-462` (`ExplicitPublishFailedOmissionWithholdsSuccessWhileInFlightRecoversSamePersistedBatch`) reuses one mutable `storage` dictionary sequentially across `PublishFailed`, `InFlight`, and unknown-reason hosts | medium | patch | Verified at `L350,382,407,439`: sequential hosts execute against the same `InMemoryStateManager` rather than isolated fixtures. Patch to run each omission-reason comparison (`PublishFailed`, `InFlight`, `null` control, and unknown `(ResultPayloadOmissionReason)99`) in its own freshly seeded `storage` dictionary with identical tenant, actor, entry, source, external request ID, clock, and deadline. |

## Design Notes

In `MagicLinkDurableSubmissionService.SubmitAndReadStatusWithPreflightAsync` (`L715-721`):

```csharp
if (accepted.MessageId != messageId
    || (enforceRecordingStatus
        && (accepted.CorrelationId != messageId
            || accepted.ResultPayloadOmissionReason == ResultPayloadOmissionReason.PublishFailed)))
{
    return default;
}

canRecover = tryRecoverCommit is not null
    && accepted.CorrelationId == messageId
    && accepted.ResultPayloadOmissionReason is null or ResultPayloadOmissionReason.InFlight;
```

- EventStore 7.0.1 sets `ResultPayloadOmissionReason.PublishFailed` only for non-retryable publication failure (`SubmitCommandHandler.cs:965`). Returning `default` immediately avoids timeout delay, skips owner recovery, lets `TimeEntryRecordSubmissionService` propagate caller cancellation, and maps to `false` + `indeterminate-commit` -> HTTP 403.
- Gating `canRecover` to `null or InFlight` keeps the `null` control and `InFlight` identical while failing closed on any future omission reason.
- Scoping to `enforceRecordingStatus` / `tryRecoverCommit` keeps `ProjectTimeEntryWorkflowSubmission` (`committed-publication-failed`) and all other callers untouched.

## Verification

**Commands:**
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` -- expected: exit 0
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false` -- expected: exit 0, 0 warnings
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home tests/Hexalith.Timesheets.Server.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Server.Tests -class Hexalith.Timesheets.Server.Tests.TimeEntryRecordSubmissionServiceTests` -- expected: new `PublishFailed` omission test fails before fix; exit 0 after fix
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests -class Hexalith.Timesheets.IntegrationTests.ExternalContributionRecordingPersistenceTests` -- expected: exit 0
- Run all six built xUnit v3 executables (`ArchitectureTests`, `Contracts.Tests`, `Server.Tests`, `Works.Tests`, `Projections.Tests`, `IntegrationTests`) -- expected: exit 0, 0 failures
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home python3 scripts/check_magic_link_apphost_guards.py --configuration-only` -- expected: exit 0
