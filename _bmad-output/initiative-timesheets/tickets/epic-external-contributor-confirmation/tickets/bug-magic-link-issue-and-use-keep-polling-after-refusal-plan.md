---
title: 'Magic-link issue and use keep polling after refusal'
type: bugfix
ticket: 10
created: '2026-12-19'
status: built
baseline_revision: 'ff1bc336c90b32c653adcb0c162c50470b86416c'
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
  - _bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md
  - docs/launch-readiness.md
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces:** R3, R4, R5

**Problem:** `MagicLinkDurableSubmissionService.SubmitAndObserveStatusAsync` catches every submit exception while `!callerCancellationToken.IsCancellationRequested`, so definitive gateway refusals on magic-link issue, confirm, and adjust keep polling until timeout instead of ending immediately.

**Approach:** Share the DW-202 definitive submit-refusal predicate in `SubmitAndObserveStatusAsync` for immediate and raced submit completions, cancelling active probe/delay/submit transport work on stop while preserving concurrent status observation, exact readback, cancellation propagation, keyed retry idempotency, and opaque HTTP 403 responses.

## Boundaries & Constraints

**Always:**
- Persist exclusively via `Hexalith.EventStore`; keep authorization fail-closed and HTTP/log outputs opaque (403 matching invalid-link denial; zero token, capability, or gateway reason disclosure).
- Apply definitive refusal classification (`400, 401, 403, 404, 405, 409, 413, 415, 422` with `Retryable is not true` and `RetryAfter is null`) to submit errors only.
- Require matching `Completed` status plus exact stored evidence: 1 `MagicLinkConfirmationCapabilityIssued` (issuer, token hash, scope, expiry, single-use) on capability stream for issue; 2 adjacent `MagicLinkConfirmationCapabilityUsed` + `TimeEntryContributorConfirmed`/`TimeEntryAdjustedThroughMagicLink` events (exact trusted prior values, scope, correlation/causation, distinct IDs) on Time Entry stream for confirm/adjust.
- Record red-green regression evidence (new refusal test failing before fix, passing after).
- Follow C# standards (one type per `.cs`, XML docs, `-warnaserror`, Debug with `-p:UseHexalithProjectReferences=true`).

**Never:**
- Alter revoke/expire (`SubmitTransitionAsync`), direct recording, Project workflow, workload confirmation, finance export, or period recovery behavior.
- Classify status-read errors as submit refusals, or resolve conflicting wire vs body HTTP status (DW-211).
- Touch `AppHost`, `ServiceDefaults`, topology, packages, release config, `references/`, or deployed acceptance gates (Stories 3.6, 3.7, 6.8; launch stays FAIL).

## I/O & Edge-Case Matrix

| ID | Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----|----------|--------------|---------------------------|----------------|
| BUG-01 / R3 | Immediate definitive refusal (issue/confirm/adjust) | Preflight absent; submit faults 400/401/403/404/405/409/413/415/422, `Retryable` null/false, `RetryAfter` null | Returns `false` before advancing poll clock: 1 preflight, 1 submit, 0 later probes/reads/effects | Opaque 403; no sensitive logs |
| BUG-01–03 / R3, R4 | Raced definitive refusal during probe or delay | Ack held; probe starts or delay begins; definitive refusal arrives before proof | Cancels active probe/delay immediately; stops before deadline; 0 further polls, no late success, 1 submit | Returns `false` and opaque 403 |
| BUG-02 / R5 | In-process HTTP refusal parity | Gateway refuses issue/confirm/adjust submit with 403 (`Retryable: false`, `RetryAfter: null`) | Status, headers, and ProblemDetails match invalid-link 403; `factory.Logs` omits token, capability, and gateway reason | Identical to invalid-link denial |
| BUG-03–05 / R4 | Pending ack or ambiguous submit fault | Ack held through completion, or faults with `HttpRequestException`, `TimeoutException`, 408, 429, 5xx, or retry-guided 409 (`Retryable: true` / `RetryAfter: "1"`) | Polls original `(tenant, messageId)` under original deadline without resubmit; succeeds on `Completed` + exact stored evidence; cancels pending submit | Bounded by original deadline; `false` on expiry |
| BUG-04–05 / R4 | Bad/stale proof or terminal failure | Missing/stale evidence, bad identity/sequence/scope/issuer/hash/prior values, incomplete pair, or `Rejected`/`TimedOut`/`PublishFailed` | Retries stale/transient reads within per-read & overall limits; rejects partial/conflicting proof; stops immediately on terminal non-Completed status | Returns `false`; cancels pending submit |
| BUG-06–07 / R3, R4 | Caller cancel & transport cleanup | Caller cancels during submit, poll, or readback; or observation ends with work in flight | Propagates `OperationCanceledException`; cancels pending submit/probe/readback tokens; 0 further polls/effects | Caller `OperationCanceledException` propagates |
| BUG-08 / R3 | Keyed use retry after restart | Replay verified keyed confirm/adjust against retained owner history | Preserves 1 use + contribution pair with original `UsedAtUtc` and prior values; 0 new submits | Returns `true` |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs` -- Target. Only `SubmitIssueAsync` (`L122-199`) and `SubmitUseAsync` (`L270-341`) call private `SubmitAndObserveStatusAsync` (`L343-428`). Extract DW-202 predicate from `SubmitAndReadStatusWithPreflightAsync` (`L726-727`) into `IsDefinitiveSubmitRefusal`. Keep `SubmitTransitionAsync`, `HasCommittedStatus`, `VerifyCommittedBatchAsync`, `IsRetryableGatewayFailure`, and shared-path semantics unchanged.
- `src/Hexalith.Timesheets/Endpoints/MagicLinks/MagicLinkConfirmationCapabilityEndpoints.cs` -- Read-only boundary. Issue (`L90-100` → `Denied()`), confirm (`L328-338`), and adjust (`L452-462` → `DeniedWithDiagnostics(..., Unknown)`) already map `false` to opaque 403. Do not edit.
- `tests/Hexalith.Timesheets.Server.Tests/MagicLinkDurableSubmissionServiceTests.cs` & `PollingTestTimeProvider.cs` -- Unit tests; reuse `PollingTestTimeProvider`, `ReceiptGateway`, `IssueReceiptGateway`, `IssueIntent`, `Intent`, `AdjustmentIntent`, `PriorValues`, `ResolvedCapability`.
- `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.cs` & `MagicLinkPersistedSubmissionTests.cs` -- HTTP harness (`MagicLinkHttpBoundaryFactory`, `ScriptedEventStoreGateway`, `CaptureFailureAsync`, `RenderedDiagnostics`, `AssertSensitiveDiagnosticsAbsent`). Add default-null `StatusProbeCount` and `ScriptSubmitAsync` hooks on `ScriptedEventStoreGateway`.

## Tasks & Acceptance

**Execution:**
- [x] `tests/Hexalith.Timesheets.Server.Tests/MagicLinkDurableSubmissionServiceTests.cs` -- Add definitive 403 refusal regression tests for issue, confirm, and adjust with `PollingTestTimeProvider` and run against unmodified code -- Captures red regression proof.
- [x] `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs` -- Extract `IsDefinitiveSubmitRefusal`, add `cancellationToken.ThrowIfCancellationRequested()` to `SubmitIssueAsync`, and update `SubmitAndObserveStatusAsync` to stop on immediate/raced definitive submit refusal while cancelling in-flight probe/delay/submit tokens -- Fixes DW-214 without altering other callers.
- [x] `tests/Hexalith.Timesheets.Server.Tests/MagicLinkDurableSubmissionServiceTests.cs` -- Expand unit tests for full BUG-01, BUG-03–BUG-08 matrix across issue, confirm, and adjust -- Proves refusal matrix, late race, ambiguous/pending ack, deadlines, exact readback, cancellation, cleanup, and keyed retry.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.cs` & `MagicLinkPersistedSubmissionTests.cs` -- Add default-null `StatusProbeCount`/`ScriptSubmitAsync` hooks and HTTP refusal parity + diagnostics tests for issue, confirm, and adjust (BUG-01, BUG-02) -- Proves opaque 403 parity, probe/read/effect counts, and sanitized diagnostics.
- [x] Build Debug/source (`-warnaserror`), run targeted tests, all 6 xUnit v3 executables, and AppHost guards probe -- Confirms green proof and zero regressions.

**Acceptance Criteria:**
- BUG-01 (R3): WHEN the gateway definitively refuses submission before verified success, the observer shall end without another poll or readback.
- BUG-02 (R5): WHEN submission fails definitively, the endpoint shall return the existing opaque 403 without disclosing tokens or protected details.
- BUG-03 (R4): WHILE acknowledgement remains pending, the observer shall permit status checks under the original command identity.
- BUG-04 (R4): IF submission remains uncertain, THEN the observer shall bound status and readback by the original deadline.
- BUG-05 (R4): WHEN the observer reports success, it shall require matching `Completed` status plus exact stored evidence.
- BUG-06 (R3): WHEN the caller cancels an active operation, the service shall propagate cancellation.
- BUG-07 (R4): WHEN observation ends, the service shall cancel outstanding transport work.
- BUG-08 (R3): WHEN a client retries a verified use under the same key, the owner shall retain one use and contribution pair.
- Regression evidence: Show the new refusal regression test failing before the fix and passing afterward.

## Implementation Notes

- **Red regression proof (before fix):** `DefinitiveForbiddenSubmitRefusalStopsImmediatelyWithoutPolling` (`issue`, `confirm`, `adjust`) failed 3/68 in `MagicLinkDurableSubmissionServiceTests` with `TimeoutException` while stuck polling after a definitive 403 submit refusal.
- **Files changed:**
  - [MagicLinkDurableSubmissionService.cs](../../../../../src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs) — extracted `IsDefinitiveSubmitRefusal`, added `cancellationToken.ThrowIfCancellationRequested()` to `SubmitIssueAsync`, and updated `SubmitAndObserveStatusAsync` with `submissionCts`/`probeCts`/`delayCts` cleanup and `ShouldStopAfterCompletedSubmission` racing. Also tightened `IsRetryableGatewayFailure` in `SubmitAndObserveStatusAsync` to check `deadlineToken` so an already-expired preflight/probe does not submit or spin past the deadline.
  - [MagicLinkDurableSubmissionServiceTests.cs](../../../../../tests/Hexalith.Timesheets.Server.Tests/MagicLinkDurableSubmissionServiceTests.cs) — added 17 test methods covering BUG-01 and BUG-03–BUG-08 across `issue`, `confirm`, and `adjust` (`167/167` passing).
  - [MagicLinkConfirmationHttpBoundaryTests.cs](../../../../../tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.cs) & [MagicLinkPersistedSubmissionTests.cs](../../../../../tests/Hexalith.Timesheets.IntegrationTests/MagicLinkPersistedSubmissionTests.cs) — added default-null `StatusProbeCount`/`ScriptSubmitAsync` hooks and `DefinitiveSubmitRefusalReturnsOpaqueForbiddenWithoutPollingOrDisclosure` (`issue`, `confirm`, `adjust`).
- **Independent verification (baseline `ff1bc336c90b32c653adcb0c162c50470b86416c`):** Debug/source restore & build (`-warnaserror`) 0 warnings/0 errors; `ArchitectureTests` 95/95; `Contracts.Tests` 110/110; `Server.Tests` 1,328/1,328 (`MagicLinkDurableSubmissionServiceTests` 167/167); `Works.Tests` 76/76; `Projections.Tests` 873/873; `IntegrationTests` 1,365 total (0 failed, 8 declared skips; targeted `DefinitiveSubmitRefusalReturnsOpaqueForbiddenWithoutPollingOrDisclosure` 3/3); `scripts/check_magic_link_apphost_guards.py --configuration-only` exit 0.
- **Post-review patches & re-verification:** Added `deadlineToken.ThrowIfCancellationRequested()` immediately before `SubmitWorkloadCommandAsync` in `SubmitAndObserveStatusAsync`, added `PreflightCancellationOrDeadlineExpiryPreventsCommandSubmission` (6 cases), tightened `CallerCancellationTakesPrecedenceOverDefinitiveSubmitRefusal` to collide cancellation directly inside the 403 submit callback, injected a known `IMagicLinkTokenGenerator` + custom Time Entry ID assertions + post-refusal `logsBefore` slicing in `DefinitiveSubmitRefusalReturnsOpaqueForbiddenWithoutPollingOrDisclosure`. Re-verified: Debug/source build (`-warnaserror`) 0 warnings/0 errors; `ArchitectureTests` 95/95; `Contracts.Tests` 110/110; `Server.Tests` 1,334/1,334 (`MagicLinkDurableSubmissionServiceTests` 173/173); `Works.Tests` 76/76; `Projections.Tests` 873/873; `IntegrationTests` 1,365 total (0 failed, 8 declared skips; targeted refusal test 3/3); `scripts/check_magic_link_apphost_guards.py --configuration-only` exit 0.

## Plan Change Log

## Review Triage Log

### Pass 1 (`quick`) — verdicts: high: 0, medium: 3, low: 1, false: 0, maybe-false: 0

| # | Finding | Verdict | Route | Evidence |
|---|---------|---------|-------|----------|
| 1 | `MagicLinkDurableSubmissionService.cs:354-390` missing `deadlineToken.ThrowIfCancellationRequested()` before `SubmitWorkloadCommandAsync` | medium | patch | Verified: lines 373–385 dispatch `SubmitWorkloadCommandAsync` before the first `deadlineToken.ThrowIfCancellationRequested()` at line 390, whereas `SubmitAndReadStatusWithPreflightAsync:825` checks it pre-dispatch. Adding the check prevents post-cancel/post-deadline dispatch. |
| 2 | `MagicLinkPersistedSubmissionTests.cs:41-149` `issue` refusal case passes `token = ""` without a known `tokenGenerator` and omits checking custom Time Entry IDs | medium | patch | Verified: `AssertProtectedMaterialAbsent` skips blank tokens and only checks hardcoded `time-entry-1`/`time-entry-2`, leaving the generated issuance token, its hash, `seededEntryId.Value`, and `proposed-http-refusal-entry` unchecked. Injecting a deterministic `IMagicLinkTokenGenerator` and asserting the custom entry IDs closes the BUG-02 gap. |
| 3 | `MagicLinkPersistedSubmissionTests.cs:68-73, 126-130` `RenderedDiagnostics(factory)` matches `Category=Unknown` from the earlier baseline request | medium | patch | Verified: `RenderedDiagnostics` aggregates all `factory.Logs.Records` including the baseline `invalidLinkResponse` log. Slicing `factory.Logs.Records` from a `logsBefore` snapshot taken immediately before the refusal request proves the refusal request itself logged `Category=Unknown`. |
| 4 | `MagicLinkDurableSubmissionServiceTests.cs:719-755` `CallerCancellationTakesPrecedenceOverDefinitiveSubmitRefusal` cancels `caller` before faulting `submitTcs`, so `probeTask` completes first | low | patch | Verified: `ProbeStatusAsync` binds `probe.Token` via `.WaitAsync`, so `caller.CancelAsync()` resolves `probeTask` before `submitTcs.TrySetException` runs. Updating the test to cancel `caller` alongside an immediate definitive 403 submit fault (and adding preflight-cancel-before-dispatch coverage for #1) makes the precedence test direct and non-misleading. |

## Design Notes

- **Shared predicate:** Consolidate DW-202 and DW-214 into `internal static bool IsDefinitiveSubmitRefusal(EventStoreGatewayException)` used by both `SubmitAndReadStatusWithPreflightAsync` and `SubmitAndObserveStatusAsync`.
- **Transport cleanup & racing:** Link `submissionCts` to `deadlineToken` inside `SubmitAndObserveStatusAsync` and cancel in `finally`. Wrap each `ProbeStatusAsync` in linked `probeCts` (with fault-observing continuation) and `Task.Delay` in linked `delayCts`. Check `submission` at loop top, via `Task.WhenAny(probeTask, submission)` when `!probeTask.IsCompleted`, after non-terminal probe, and via `Task.WhenAny(delayTask, submission)`. Terminal `probeTask` wins; definitive refusal or mismatched `MessageId` cancels `probeCts`/`delayCts` and returns `null`; matching success or ambiguous fault (including internal `TaskCanceledException` while neither caller nor deadline cancelled) sets `submission = null` and keeps awaiting `probeTask`/`delayTask`.

```csharp
private static bool ShouldStopAfterCompletedSubmission(
    Task<SubmitCommandResponse> submission, string messageId,
    CancellationToken callerCancellationToken, CancellationToken deadlineToken)
{
    try { return submission.GetAwaiter().GetResult().MessageId != messageId; }
    catch (EventStoreGatewayException ex) when (IsDefinitiveSubmitRefusal(ex))
    { callerCancellationToken.ThrowIfCancellationRequested(); deadlineToken.ThrowIfCancellationRequested(); return true; }
    catch (Exception) when (callerCancellationToken.IsCancellationRequested || deadlineToken.IsCancellationRequested)
    { callerCancellationToken.ThrowIfCancellationRequested(); deadlineToken.ThrowIfCancellationRequested(); return true; }
    catch (Exception) { return false; }
}
```

## Verification

**Commands:**
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` -- exit 0
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false` -- 0 warnings/errors
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home tests/Hexalith.Timesheets.Server.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Server.Tests -class Hexalith.Timesheets.Server.Tests.MagicLinkDurableSubmissionServiceTests` -- new refusal tests FAIL before fix, all PASS after
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests -class Hexalith.Timesheets.IntegrationTests.MagicLinkConfirmationHttpBoundaryTests` -- all PASS
- All 6 xUnit v3 executables (`ArchitectureTests`, `Contracts.Tests`, `Server.Tests`, `Works.Tests`, `Projections.Tests`, `IntegrationTests`) -- 0 failures
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home python3 scripts/check_magic_link_apphost_guards.py --configuration-only` -- exit 0
