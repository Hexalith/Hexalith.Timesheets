---
ticket: 4
status: "done"
type: "feature"
title: "Persist workload-authenticated external confirmation"
v6_key: "6-4-persist-workload-authenticated-external-confirmation"
baseline_revision: "cc09d6383290e0b717de0bc53cd4c19ef1360ae3"
---

# Story 6.4 — Persist workload-authenticated external confirmation

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `POST /api/timesheets/external-contributions/{timeEntryId}/confirm` passes `null` as `TimeEntryState` to `ExternalContributionCommandService.ConfirmAsync`, so workload confirmations always fail (`not-recorded`) and never persist `StoredTimeEntryConfirmed` via EventStore.

**Approach:** Enroll internal EventStore command `CommitTimeEntryConfirmation`, add a domain processor branch, and wire `TimeEntryConfirmationSubmissionService` to the HTTP route so confirmation loads the tenant-scoped owner from EventStore, verifies contributor/target/authority, commits once, and acknowledges only after bounded exact-event readback.

## Boundaries & Constraints

**Always:**
- Persist only via `Hexalith.EventStore` (`CommitTimeEntryConfirmation` enrolled in `TimesheetsRouteCatalogDeclarations`, processed by `MagicLinkEventStoreDomainProcessor`); keep `TimeEntry` pure (`Handle`/`Apply`).
- Resolve tenant/actor from trusted server claims via `HttpContextTimesheetsTrustedContextAccessor.ResolveActorId` (reject `workload:` subjects).
- Validate `ConfirmExternalTimeEntry` (including `state.TimeEntryId` and `state.Target`) before same-source `NoOp`; reject conflicting confirmation sources on already-confirmed entries.
- Leave zero events on any stream on refusal (fail-closed pre-submit checks + `DomainResult.NoOp()` in processor).
- Return `202 Accepted` only after verified readback of matching `StoredTimeEntryConfirmed` bound to the deterministic command identity, preserving approval/correction/lock state.
- Bound stream reads, polling, and readback by `MagicLinkSubmissionPollingOptions` + caller `CancellationToken`; log only low-cardinality outcomes (`policy-refusal`, `indeterminate-commit`, `committed`, `already-confirmed`) + `TraceId`.

**Never:**
- Alter public contracts, magic-link confirmation (`CommitMagicLinkUse`), fail-closed `DenyAll*`/`Unavailable*` kernel defaults, `InternalSurfaceGuard`, `AppHost`, or `ServiceDefaults`.
- Reference `"EventStore"` in `ExternalContributionEndpoints.cs` or terms from `DiagnosticsPrivacyTests.SensitiveLoggingTerms` in logs.
- Insert aggregate state directly in the Story 6.4 HTTP success test; record the entry via `POST /api/timesheets/external-contributions/`.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output | Error Handling |
|----------|--------------|----------------|----------------|
| Record then confirm | HTTP-recorded entry (`Draft`/`Submitted`/`Approved`), matching tenant/actor/contributor/target | 1 `StoredTimeEntryConfirmed` committed & verified; `202 Accepted`; approval/lock/correction preserved | N/A |
| Duplicate pre/post restart | Same request + tenant + actor sent twice, including after host/actor restart (empty status store) | Re-authorizes, verifies stream event, `202 Accepted`; still 1 confirmation event | N/A |
| Lost submit ack | Gateway throws after actor commit | Status poll + readback verify commit; `202 Accepted`; 1 event | N/A |
| Wrong tenant or contributor | Mismatched tenant claim, `command.Contributor != state.Contributor`, or denied guard | 0 events written; logs `policy-refusal` | `403` opaque ProblemDetails |
| Unrecorded or conflicting source | Missing stream, non-external entry, or confirmed with different `Source` | 0 events written; logs `policy-refusal` | `403` opaque ProblemDetails |
| Route/body ID mismatch or null | `timeEntryId != command.TimeEntryId?.Value` | Rejected before service | `400` opaque ProblemDetails |
| Missing/human auth | Anonymous or non-workload JWT | Rejected at `EventStoreWorkload:any` | `401 Unauthorized` |
| Timeout / gateway fault | Delayed status/readback or gateway 5xx | Withholds acceptance; logs `indeterminate-commit`; retry recovers | `403` opaque ProblemDetails |
| Direct `/process` refusal | Bad origin/actor/tenant/aggregate, corrupt replay, or denied guard | `DomainResult.NoOp()` (0 events appended) | No stream write |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs` (`L111-140`, `L974-1023`) -- Aggregate `Handle(ConfirmExternalTimeEntry)` & `ValidateExternalConfirmation`.
- `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs` -- Blueprint for workload submission/readback (`CreateMessageId`, `SubmitAndReadStatusWithPreflightAsync`, `HasCommittedStatus`).
- `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs` (`L83-124`, `L269-352`) -- Keyed processor; keep 4- and 5-param constructors; see `CommitApprovedTimeExport` `DomainResult.NoOp()` pattern.
- `src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs` (`L18-46`) & `ServiceCollectionExtensions.cs` (`L97`) -- Command catalog + DI (`TimesheetsProjectionRouteCatalogDeclarations` reflects automatically).
- `src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs` (`L41-70`) -- Confirm route; opaque copy `"External contribution request was not accepted."`.
- **Reuse:** `StoredTimeEntryConfirmed` (already folded in `TimeEntryState`, projections, and `MagicLinkDurableSubmissionService.Deserialize<T>`), `ExternalContributionCommandService.ConfirmAsync`, `MagicLinkDurableSubmissionService.ReadStoredEventsAsync`, `MagicLinkHttpBoundaryFactory`, `FinanceReceiptActorGateway` / `CreateMagicLinkActor`.

## Tasks & Acceptance

**Execution:**
- [x] `src/Hexalith.Timesheets.Server/TimeEntries/Commands/CommitTimeEntryConfirmation.cs` -- Create internal intent record `(ConfirmExternalTimeEntry Command, TenantReference Tenant, PartyReference Actor, DateTimeOffset ConfirmedAtUtc)` -- Enrolled command payload.
- [x] `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs` -- Run `ValidateExternalConfirmation` before same-source `NoOp`, check `state.TimeEntryId` and `state.Target`, reject conflicting `ContributorConfirmationSource` -- Enforces confirm-once without bypass.
- [x] `src/Hexalith.Timesheets.Server/TimeEntries/ExternalConfirmationLog.cs` & `TimeEntryConfirmationSubmissionService.cs` -- Implement low-cardinality `LoggerMessage` outcomes and scoped submission service (coarse guard -> bounded owner stream load/fold -> `ExternalContributionCommandService.ConfirmAsync` -> deterministic `messageId` -> verified stream recovery or bounded commit/readback) -- Durable workload confirmation with zero stream pollution on refusal.
- [x] `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs` -- Add `ProcessConfirmationAsync` for `CommitTimeEntryConfirmation` returning `DomainResult.NoOp()` on refusal/replay failure -- Authoritative actor verification without rejection-event pollution.
- [x] `src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs` & `ServiceCollectionExtensions.cs` -- Enroll `CommitTimeEntryConfirmation` (`commit-time-entry-confirmation`) and `TryAddScoped<TimeEntryConfirmationSubmissionService>` -- Wires catalog, adapter, and DI.
- [x] `src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs` -- Wire `/{timeEntryId}/confirm` to `TimeEntryConfirmationSubmissionService`, `TimeProvider`, and `ResolveActorId` -- Replaces `state: null` skeleton without mentioning `"EventStore"`.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/HttpRouteCatalogFixture.cs`, `MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs`, `MagicLinkConfirmationHttpBoundaryTests.Retry.cs` -- Update counts (`9->10`, `5->6`), add `timesheets-commit-time-entry-confirmation`, add changed-intent check -- Keeps catalog tests synced.
- [x] `tests/Hexalith.Timesheets.Server.Tests/TimeEntryConfirmationSubmissionServiceTests.cs`, `ExternalContributionCommandServiceTests.cs`, `MagicLinkEventStoreDomainProcessorTests.cs` -- Unit-test I/O Matrix cases, log categories, processor `NoOp` refusals, and cancellation -- Verifies server/privacy invariants.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs` -- Add composed HTTP + workload auth + `/process` receiver + real `AggregateActor` restart-recovery tests (record via HTTP, confirm, duplicate pre/post restart with cleared status store, approval preservation, wrong tenant/contributor zero-effect refusal, log privacy) -- Proves Story 6.4 end-to-end.

**Acceptance Criteria:**
- Given an entry recorded via `POST /api/timesheets/external-contributions/` under composed workload auth, when confirmed via `POST /api/timesheets/external-contributions/{timeEntryId}/confirm` through `/process` and EventStore readback, then one `StoredTimeEntryConfirmed` commits and survives host/actor restart with approval state preserved.
- Given a different tenant or contributor confirms that entry, when handled by HTTP or `/process`, then an opaque refusal is returned, zero events are appended to any stream, and logs disclose no sensitive data.

### Review Findings

#### Patch
- [x] [Review][Patch] [HIGH] Reject `default(DateTimeOffset)` across all confirmation layers (prevents poisoning `TimeEntryEvidenceProjectionHandler.ValidateEvidence`) and deserialize `CommitTimeEntryConfirmation` with strict JSON options (`RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false`) (`blind-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs:1003`, `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:110,635`, `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:373,395`]
- [x] [Review][Patch] [HIGH] Exclude volatile `ConfirmedAtUtc` from `CommitTimeEntryConfirmation`'s idempotency intent adapter so concurrent/retried submissions with the same `messageId` do not fail with canonical-intent conflict (`blind-hunter+edge-case-hunter`) [`src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs:45-63`]
- [x] [Review][Patch] [HIGH] Catch `FormatException` from malformed base64 replay payloads in `MagicLinkEventStoreDomainProcessor.ProcessConfirmationAsync` so corrupt replay returns `DomainResult.NoOp()` instead of HTTP 500 (`edge-case-hunter`) [`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:371-381`]
- [x] [Review][Patch] [MEDIUM] Require `status.IsRejected` in `TimeEntryConfirmationSubmissionService.IsRejectedStatus` so infrastructure/retryable `CommandStatus.Rejected` responses with `FailureReason` log `indeterminate-commit` instead of `policy-refusal` (`edge-case-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:640-650`]
- [x] [Review][Patch] [MEDIUM] Require non-null matching `state.ConfirmedContributor` and `state.ConfirmationTenant` whenever `state.ContributorConfirmationSource is not null` in `TimeEntry.ValidateExternalConfirmation` (`edge-case-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs:1036-1050`]
- [x] [Review][Patch] [MEDIUM] Validate `MetadataVersion == 1`, `PayloadVersion is null or 1`, and `ProtectionMetadata is null` in `TimeEntryConfirmationSubmissionService.DeserializeOwnerEvent` (`edge-case-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:539-547`]
- [x] [Review][Patch] [MEDIUM] Retry transient gateway failures in `LoadOwnerStreamAsync` within `deadlineToken` and short-circuit empty HTTP 200 streams as missing before invoking resource authorization (`blind-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:133-155,189-203,323-411`]
- [x] [Review][Patch] [MEDIUM] Assert zero guard checks, zero stream reads, and zero gateway submissions for the synthetic `workload:timesheets` case so test-double fallback cannot mask `ResolveActorId` regressions (`verification-gap`) [`tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs:299-303`]
- [x] [Review][Patch] [MEDIUM] Add `Work`-targeted Time Entry verification for `MagicLinkEventStoreDomainProcessor.ProcessConfirmationAsync` (`verification-gap`) [`tests/Hexalith.Timesheets.Server.Tests/MagicLinkEventStoreDomainProcessorTests.cs`]
- [x] [Review][Patch] [MEDIUM] Add `TimeEntryConfirmationSubmissionService.FoldOwnerState` unit tests covering `MagicLinkCommitRejected`, `TimeEntryRejected` + `TimeEntryCorrected`, `TimeEntryApprovedCorrected`, and `TimeEntryAdjustedThroughMagicLink` (valid and scope-mismatched) (`verification-gap`) [`tests/Hexalith.Timesheets.Server.Tests/TimeEntryConfirmationSubmissionServiceTests.cs`]
- [x] [Review][Patch] [MEDIUM] Add unit test covering `ReadCommittedEventPageAsync` polling past a stale/empty `StreamReadPage` before the committed confirmation event appears (`verification-gap`) [`tests/Hexalith.Timesheets.Server.Tests/TimeEntryConfirmationSubmissionServiceTests.cs`]
- [x] [Review][Patch] [MEDIUM] Add service and HTTP boundary tests for null/blank `Contributor` and `Source` guards before `CreateMessageId` (`verification-gap`) [`tests/Hexalith.Timesheets.Server.Tests/TimeEntryConfirmationSubmissionServiceTests.cs`, `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs`]
- [x] [Review][Patch] [LOW] Enforce `committedSequence >= 2 && committedSequence > events.Length` during post-commit confirmation readback (`blind-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:216-259`]
- [x] [Review][Patch] [LOW] Snapshot `MagicLinkSubmissionPollingOptions` defensively in `TimeEntryConfirmationSubmissionService` constructor so post-construction mutation cannot bypass `IsValid()` (`blind-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:68-75`]
- [x] [Review][Patch] [LOW] Add unit tests for non-`MissingStream` HTTP 404 and page-2 HTTP 404 classification as `indeterminate-commit` in `LoadOwnerStreamAsync` (`verification-gap`) [`tests/Hexalith.Timesheets.Server.Tests/TimeEntryConfirmationSubmissionServiceTests.cs`]

#### Deferred
- [x] [Review][Defer] [HIGH] Deterministic `CreateMessageId` permanently blocks retries after transient `NoOp`, `TimedOut`, or `PublishFailed` (`blind-hunter+edge-case-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:115,164-214`] — deferred: keep Story 6.4 aligned with frozen Spec 6.4 Design Notes and resolve attempt-scoped retry recovery uniformly across both external recording and confirmation endpoints in Story 6.5.
- [x] [Review][Defer] [MEDIUM] Owner-stream replay pipeline (~230 lines) duplicated from `EventStoreMagicLinkConfirmationCapabilityStateLoader` (`blind-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:36-39,323-580`] — deferred: keep magic-link state loader untouched in Story 6.4 (Spec Never #1) and consolidate shared owner-stream replay in Story 6.5.
- [x] [Review][Defer] [LOW] `ProcessConfirmationAsync` omits `envelope.MessageId`, `CorrelationId`, and `CausationId` validation (`blind-hunter`) [`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:383-427`] — deferred: align processor envelope identity checks with the attempt-scoped `messageId` model settled in Story 6.5 instead of tightening a formula slated to change next story.
- [x] [Review][Defer] [MEDIUM] Adopt `HttpContextTimesheetsTrustedContextAccessor.ResolveActorId(user)` and injected `TimeProvider` on sibling recording endpoint `POST /api/timesheets/external-contributions/` (`blind-hunter+verification-gap`) [`src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:30,35`] — deferred: pre-existing on the untouched sibling recording route (Story 6.5 scope; already tracked in `../../../deferred-work.md`).

#### Rejected
- `blind-hunter` (`low`): Mismatched `TimeProvider` between `TimeEntryConfirmationSubmissionService` and `MagicLinkDurableSubmissionService` and missing `deadline.Cancel()` in `finally` — both use `TimeProvider.System` in production, tests already have the internal 4-arg `TimeProvider` constructor on `MagicLinkDurableSubmissionService`, and `ConfirmAsync` awaits all I/O with no unawaited task requiring `deadline.Cancel()`; altering `MagicLinkDurableSubmissionService`'s public constructor adds public API surface for negligible benefit.
- `blind-hunter` (`false` / spec-contradicting): `400` vs `403` validation split and collapsing `IndeterminateCommit` into `Task<bool>` / HTTP `403` in `ExternalContributionEndpoints.cs` — explicitly required by frozen spec I/O Matrix Rows 6 and 8 (sibling `POST /` endpoint sub-claim was preserved under Deferred above).
- `blind-hunter` (`low`): Untyped `string` parameter / shared `EventId = 1402` in `ExternalConfirmationLog` and `PolicyRefusal` classification for duplicate/non-canonical confirmation events — `ExternalConfirmationLog` is `internal` with one caller passing only its 4 constants, `{Outcome}` already distinguishes outcomes per spec Always #6, and splitting `HasVerifiedStoredConfirmation` adds branching for tampered/unreachable multi-confirmation streams.
- `edge-case-hunter` (`false` / spec-contradicting): Concurrent confirmation by another authorized actor fails `messageId`/`UserId` check in `HasVerifiedStoredConfirmation` — frozen spec Always #5, I/O Matrix Row 2, and Design Notes explicitly require `202 Accepted` readback bound to the same `(tenant, actor, ...)` deterministic command identity.

#### Group 1 Review (2026-11-28)

##### Patch
- [x] [Review][Patch] [HIGH] Run `ValidatePriorConfirmation` on `TimeEntry.HandleMagicLinkConfirmation`, rejecting prior non-`"magic-link"` confirmations and malformed prior state while preserving magic-link-to-magic-link re-confirmation (resolved Decision 1, Option 1) (`blind-hunter+edge-case-hunter+acceptance-auditor`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs:119-145,1057-1092`]
- [x] [Review][Patch] [MEDIUM] Promote `TimeEntryState` replay-scope tracking (`ReplayedEntryId`, `ReplayedTenant`, `HasInconsistentReplayScope`) to `public` properties with `private set` so EventStore JSON snapshots preserve them across rehydration (resolved Decision 2, Option 1) (`blind-hunter+edge-case-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryState.cs:12-14`]
- [x] [Review][Patch] [HIGH] Reject leading/blank `party_id` or `NameIdentifier` claims and conflicting non-workload `ClaimTypes.NameIdentifier` claims on the non-binding path of `ExternalContributionRequestContext.Resolve`, and ensure normalized claims are not shadowed by earlier identities (`blind-hunter+edge-case-hunter+acceptance-auditor`) [`src/Hexalith.Timesheets/Runtime/ExternalContributionRequestContext.cs:43-69`]
- [x] [Review][Patch] [MEDIUM] Reject unexpected `eventstore:bound-*` claims (such as `bound-projection-type` or `bound-topic`) and avoid appending duplicate `tenant_id`/`party_id` claims in `ExternalContributionRequestContext.Resolve` (`blind-hunter`) [`src/Hexalith.Timesheets/Runtime/ExternalContributionRequestContext.cs:25-39,68-69`]
- [x] [Review][Patch] [MEDIUM] Emit `ExternalConfirmationLog.PolicyRefusal` + `TraceId` when `ExternalContributionRequestContext.Resolve(httpContext)` returns `null` on `POST /{timeEntryId}/confirm` (and enforce strict duplicate-property rejection on confirmation JSON body deserialization) (`blind-hunter+acceptance-auditor`) [`src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:50-77`]
- [x] [Review][Patch] [MEDIUM] Use strict JSON options (`RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false`) in `TimeEntryConfirmationSubmissionService.DeserializeOwnerEvent` and `MatchStoredConfirmation` (`blind-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:42,603,686`]
- [x] [Review][Patch] [LOW] Observe faults on timed-out authorization tasks (`_accessGuard.AuthorizeAsync` and `_externalContributionService.ConfirmAsync`) before `WaitAsync(deadline.Token)` in `TimeEntryConfirmationSubmissionService.ConfirmAsync` to prevent `UnobservedTaskException` (`blind-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:119-125,146-152,203-209`]
- [x] [Review][Patch] [MEDIUM] Add integration test coverage for conflicting `party_id` and non-workload `ClaimTypes.NameIdentifier` claims alongside valid signed `eventstore:bound-*` bindings (`verification-gap`) [`src/Hexalith.Timesheets/Runtime/ExternalContributionRequestContext.cs:31-36,81-88`, `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs`]
- [x] [Review][Patch] [MEDIUM] Add integration test coverage for multi-value `tenant_id`/`tenant`, duplicate `party_id`, and duplicate non-workload `NameIdentifier` conflicts on the non-binding path of both external contribution routes (`verification-gap`) [`src/Hexalith.Timesheets/Runtime/ExternalContributionRequestContext.cs:43-53`, `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs`]
- [x] [Review][Patch] [MEDIUM] Add unit test coverage for pre-submit foreign-tenant and foreign-entry event payloads inside a matching-header owner page (`MatchesTimeEntryIdentity`) asserting `indeterminate-commit` before resource authorization or submission (`verification-gap`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:511-514,619-637`, `tests/Hexalith.Timesheets.Server.Tests/TimeEntryConfirmationSubmissionServiceTests.cs`]
- [x] [Review][Patch] [MEDIUM] Add unit test coverage for multiple matching or mixed non-matching/matching `StoredTimeEntryConfirmed` events in `HasVerifiedStoredConfirmation` asserting `policy-refusal` (`verification-gap`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:639-667`, `tests/Hexalith.Timesheets.Server.Tests/TimeEntryConfirmationSubmissionServiceTests.cs`]
- [x] [Review][Patch] [MEDIUM] Add HTTP integration test coverage for structurally invalid JSON (`JsonException`, e.g., `[]` or `{"timeEntryId":123}`) on `POST /{timeEntryId}/confirm` asserting opaque HTTP 400 and zero boundary calls (`verification-gap`) [`src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:57-65`, `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs`]

##### Deferred
- [x] [Review][Defer] [HIGH] Deterministic `CreateMessageId` wedges retries after retained terminal `TimedOut`, `PublishFailed`, or `NoOp` status, including `ProcessConfirmationAsync` returning `DomainResult.NoOp()` on transient `StaleProjection`/`UnavailableSiblingAuthority` denials (`blind-hunter+edge-case-hunter+acceptance-auditor`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:115,166-214`, `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:414-427`] — deferred: already scheduled for Story 6.5 attempt-scoped retry recovery across both external recording and confirmation to stay aligned with frozen Spec 6.4 Design Notes.
- [x] [Review][Defer] [MEDIUM] Owner-stream replay pipeline (~250 lines) duplicated from `EventStoreMagicLinkConfirmationCapabilityStateLoader` with hardcoded limits and redundant pre-submit guard call on unrecorded/wrong-contributor streams (`blind-hunter`) [`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:36-39,132-160,355-637`] — deferred: keep magic-link state loader untouched in Story 6.4 (`Never #1`) and consolidate shared owner-stream replay in Story 6.5.
- [x] [Review][Defer] [LOW] Non-retryable preflight status read in pre-existing shared `MagicLinkDurableSubmissionService.SubmitAndReadStatusWithPreflightAsync` (`blind-hunter`) [`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:33,608-615`] — deferred: pre-existing untouched shared code (outer `deadline.Token` already bounds the call and both clocks default to `TimeProvider.System` in production); retry hardening belongs with Story 6.5.
- [x] [Review][Defer] [LOW] Missing envelope `MessageId`/`CorrelationId`/`CausationId` checks in `ProcessConfirmationAsync` and missing null guards in pre-existing `TimeEntryState` capability `Apply` overloads (`blind-hunter`) [`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:383-413`, `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryState.cs:121-148`] — deferred: align envelope identity validation with the Story 6.5 attempt-scoped `messageId` model and consolidate capability `Apply` null guards alongside replay cleanup.
- [x] [Review][Defer] [LOW] Sibling recording route `POST /api/timesheets/external-contributions/` still passes `DateTimeOffset.UtcNow` instead of injected `TimeProvider` (`blind-hunter`) [`src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:40`] — deferred: pre-existing on sibling recording route and already scheduled for Story 6.5.

##### Rejected
- `blind-hunter` (`false`): Legacy owner-less `MagicLinkConfirmationCapabilityRevoked`/`Expired` rejected by `TimeEntryConfirmationSubmissionService.MatchesTimeEntryIdentity` — refuted: `MagicLinkEventStoreDomainProcessor.ProcessTransitionAsync` always sets `TimeEntryId = intent.TimeEntryId` on Time Entry owner-stream transitions, and `EventStoreMagicLinkConfirmationCapabilityStateLoader.MatchesTimeEntryIdentity` already enforces `item.TimeEntryId == timeEntryId` on owner streams; `allowMissingOwner: true` in `TimeEntryState.Apply` only accommodates direct domain-object replay of legacy capability-stream fixtures.
- `blind-hunter` (`false`): Unchecked `payload` dereference in `TimesheetsRouteCatalogDeclarations.CreateAdapters` confirmation adapter — refuted: `Adapter<T>` is `private static`, and `DeclaredIdempotencyIntentAdapter<TCommand>.CreateIntent` throws `InvalidOperationException` on null deserialized `payload` before calling `_semanticFields(payload)`.
- `blind-hunter` (`low`): Unvalidated `string outcome` parameter in `ExternalConfirmationLog.RecordOutcome` — rejected: `ExternalConfirmationLog` is `internal` with a single caller passing only its four `internal const string` constants; introducing an enum or validation branches adds complexity for a defect unlikely to occur in everyday use.

## Implementation Notes

- Confirmation requires valid UTC evidence at admission, replay, and readback. Command identity binds the actor, tenant, and confirmation payload. The server timestamp is stored as audit evidence and can differ across identical submissions.
- Owner replay and exact readback validate metadata version 1 and payload version 1 (including the implicit version). The review proposed requiring absent protection metadata. EventStore's stream controller emits canonical unprotected metadata for current and legacy events, so the service accepts those two shapes and absent metadata. The composed fixture now returns the same metadata as the controller. [Pinned stream controller](../../../../../references/Hexalith.EventStore/src/Hexalith.EventStore/Controllers/StreamsController.cs)
- The submitted-to-approved HTTP fixture persists the approval with the EventStore actor. It records and confirms the entry through the composed HTTP routes. The local catalog observer and isolated package consumer now require the enrolled confirmation route.
- Both external contribution routes normalize complete Timesheets bindings from the authenticated SDK workload principal. The route rejects incomplete or conflicting evidence before dispatch, and the gateway assertion binds the same Party. The composed fixture exercises signed incoming and outgoing bindings. The recording route now shares actor resolution. Its clock and attempt-scoped retry work remain in Story 6.5.
- Confirmation waits for authorization within the same deadline as persistence and readback. The workload decision rejects inconsistent scoped replay and incomplete prior confirmation evidence. A separately authorized magic-link capability retains its existing confirmation behavior. Existing SDK snapshots supply the scope properties present in their JSON. Historical fields overwritten before a snapshot remain available to the host's full owner-stream read.
- The HTTP route retries using deterministic message identity and exact owner-stream evidence. The timestamp-independent catalog adapter applies to keyed admission. The route's submission path uses message identity directly.

## Spec Change Log

## Review Triage Log

| # | Layer | Location | Verdict | Route | Evidence |
|---|-------|----------|---------|-------|----------|
| 1 | verification-gap | `src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:30` | medium | defer | Pre-verified: sibling `POST /api/timesheets/external-contributions/` still uses `FirstClaimValue(user, "party_id", ClaimTypes.NameIdentifier)` instead of `ResolveActorId`; pre-existing on untouched recording route (Story 6.5 scope). |
| 2 | verification-gap | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:165-172,222-238` | medium | patch | Pre-verified: no test exercises `wasPresentAtPreflight == true` with an earlier stored `ConfirmedAtUtc` and `outcome=already-confirmed`. |
| 3 | verification-gap | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:141-144,193`; `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:398` | medium | patch | Pre-verified: no test exercises `HasAmbiguousMagicLinkTerminalHistory` in either the confirmation service or domain processor. |
| 4 | verification-gap | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:302-559` | medium | patch | Pre-verified: no test covers multi-page `IsTruncated` pagination or malformed/gapped/cross-tenant stream pages in `LoadOwnerStreamAsync`. |
| 5 | verification-gap | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:180-183` | low | patch | Pre-verified: no test covers `CommandStatus.Rejected` mapping to `outcome=policy-refusal`; direct test addition. |
| 6 | blind-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:114-151` | high | patch | Verified: coarse `_accessGuard.AuthorizeAsync` runs outside `try`/`catch` and `deadline`, letting transient guard exceptions escape as HTTP 500 without logging; resource `_externalContributionService.ConfirmAsync` passes unbounded `cancellationToken` instead of `deadline.Token`. |
| 7 | blind-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs`; `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs` | low | reject | Verified fail-closed behavior matches the I/O Matrix (`indeterminate-commit` + retry recovers); `SubmitAndReadStatusWithPreflightAsync` preflight is pre-existing shared code and adding internal retry loops adds branching/complexity beyond a direct correction. |
| 8 | blind-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:34` | low | reject | Verified `MagicLinkDurableSubmissionService` public constructor uses `TimeProvider.System` (internal 4-arg constructor accepts `TimeProvider` for tests); zero production impact and propagating through DI would alter shared magic-link public constructors. |
| 9 | blind-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:185-197,617-631` | medium | patch | Verified: `IsCompletedNoOpStatus` omits `status.CommittedEventSequence is null`, and the refresh path maps `refreshedState.HasAmbiguousMagicLinkTerminalHistory` to `PolicyRefusal` instead of `IndeterminateCommit`. |
| 10 | blind-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:180-183` | medium | patch | Verified: `CommandStatus.Rejected` returns `PolicyRefusal` without validating `MessageId`, `StatusCode`, `TenantId`, `Domain`, and `AggregateId`. |
| 11 | blind-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:492-502,571-585` | medium | patch | Verified: `DeserializeOwnerEvent` accepts short names (`nameof(StoredTimeEntryConfirmed)` / `nameof(TimeEntryContributorConfirmed)`), while `HasVerifiedStoredConfirmation` checks only `FullName` and silently skips short-named confirmation events. |
| 12 | blind-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:217-227,597-615` | medium | patch | Verified: committed readback omits `page.Metadata` validation (`FromSequence`, `ToSequence`, `EventCount`, `LastSequenceReturned`, `LatestSequence`) and `streamEvent.UserId == context.Actor.PartyId`. |
| 13 | blind-hunter | `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:381-421` | medium | patch | Verified: `ProcessConfirmationAsync` checks only `current.Target is null` (allowing uninitialized target to reach `_accessGuard`) and omits `confirmed.ConfirmedAtUtc == intent.ConfirmedAtUtc` (envelope `MessageId` formula is intentionally not enforced on TimeEntry processors like `ProcessRecordAsync`). |
| 14 | blind-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs:1031-1045`; `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryState.cs:201-213` | medium | patch | Verified: `ValidateExternalConfirmation` omits `state.ConfirmedContributor is not null && state.ConfirmedContributor != command.Contributor`, allowing a post-correction contributor change to hit same-source `NoOp`; `TimeEntryState.Apply` is pre-existing untouched code. |
| 15 | blind-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:36-39,302-559` | low | reject | Verified stream folding duplicates `EventStoreMagicLinkConfirmationCapabilityStateLoader` with hardcoded limits; spec explicitly bounds confirmation by `MagicLinkSubmissionPollingOptions` and extracting a shared loader touches magic-link infrastructure beyond a direct correction. |
| 16 | blind-hunter | `src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:45,51` | medium | patch | Verified: `ConfirmExternalTimeEntry command` is non-nullable, so Minimal API parameter binding rejects a JSON `null` body with default 400 before the opaque `command?.TimeEntryId is null` guard executes (tenant claim extraction matches `HttpContextTimesheetsTrustedContextAccessor`; sibling `/` endpoint is deferred in #1). |
| 17 | blind-hunter | `_bmad-output/implementation-artifacts/tests/` | medium | patch | Verified: missing DI resolution/lifetime/null-options tests in `RuntimeRegistrationTests`, plus `Work` target, throwing logger, and gaps overlapping #2-#5. |
| 18 | edge-case-hunter | `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:370-379` | high | patch | Verified: `EventPayloadEvolutionException` inherits from `Exception` (not `InvalidOperationException`), and `TimeEntryState.Apply` can throw `ArgumentNullException` wrapped in `TargetInvocationException`; both escape `ProcessConfirmationAsync` instead of returning `DomainResult.NoOp()`. |
| 19 | edge-case-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:114-123` | high | patch | Verified (shared root cause with #6): coarse `_accessGuard.AuthorizeAsync` is outside `try`/`catch` and `deadline`. |
| 20 | edge-case-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:146-151` | medium | patch | Verified (shared root cause with #6): `_externalContributionService.ConfirmAsync` passes `cancellationToken` instead of `deadline.Token`. |
| 21 | edge-case-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:185-197` | medium | patch | Verified: `IsCompletedNoOpStatus` refresh accepts `HasVerifiedStoredConfirmation` without re-validating and re-authorizing `refreshedState` via `_externalContributionService.ConfirmAsync`. |
| 22 | edge-case-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:217-232` | medium | patch | Verified: two concurrent identical requests both observe `wasPresentAtPreflight == false` with different `clock.GetUtcNow()` values; the second fails `confirmed.ConfirmedAtUtc == confirmedAtUtc` and returns 403 `indeterminate-commit`. |
| 23 | edge-case-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:571-585` | medium | patch | Verified (shared root cause with #11): `HasVerifiedStoredConfirmation` ignores short-named confirmation event types accepted by `DeserializeOwnerEvent`. |
| 24 | edge-case-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs:1036-1045` | medium | patch | Verified (shared root cause with #14): `ValidateExternalConfirmation` does not check `state.ConfirmedContributor` after a correction changes `state.Contributor`. |
| 25 | edge-case-hunter | `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:68-74` | low | patch | Verified: `pollingOptions.Value.IsValid()` throws `NullReferenceException` instead of `OptionsValidationException` when `pollingOptions.Value` is `null`; trivial 1-line guard. |
| 26 | edge-case-hunter (claim) | `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:370-379` | high | patch | Verified (shared root cause with #18): corrupt replay throwing `EventPayloadEvolutionException` or `TargetInvocationException` wrapping `ArgumentException`/`NullReferenceException` escapes `/process` instead of returning `DomainResult.NoOp()`. |
| 27 | blind-hunter | `ExternalContributionEndpoints.cs` | high | patch | The SDK principal carries the signed tenant, domain and actor bindings. The routes expect normalized identity evidence, which the success fixture had supplied itself. |
| 28 | blind-hunter | `TimeEntryConfirmationSubmissionService.ConfirmAsync` | high | patch | Passing a cancellation token alone leaves an uncooperative authorization call pending and can allow acknowledgement after expiry. |
| 29 | blind-hunter | `TimeEntry.ValidateExternalConfirmation` | high | patch | A retained confirmation with matching tenant and contributor but no source can fold and be followed by a second confirmation. |
| 30 | blind-hunter | `MagicLinkEventStoreDomainProcessor.ProcessConfirmationAsync` | medium | patch | SDK replay applies scope-bearing history without checking the payload against the original record. A correction can replace the target while the original entry ID still matches. |
| 31 | blind-hunter | `MagicLinkConfirmationCapabilityCommandService.ConfirmResolvedAsync` | medium | patch | The shared aggregate check rejects a distinct valid capability because each capability supplies a different source. Keep the stricter rule on the workload path. |
| 32 | blind-hunter | `TimeEntry.Handle(ConfirmExternalTimeEntry)` | false | reject | The source is integration-supplied evidence. Capability acceptance additionally requires the separately verified capability and its paired stored use and confirmation lineage. No consumer was shown to grant capability authority from the source label. |
| 33 | blind-hunter | SDK ASP.NET Core tracing | medium | defer | The SDK read-surface filter omits this existing URL path. Installed HTTP telemetry privacy requires its own verification beyond the confirmation outcome logger. |
| 34 | blind-hunter | `SubmitAndReadStatusWithPreflightAsync` | low | reject | The declared adapter applies to keyed catalog submissions. This route uses the separate message-ID duplicate mechanism and exact stream proof. Its retry regression exercises that path independently of the adapter test. |
| 35 | blind-hunter | `ExternalContributionConfirmationPersistenceTests` | medium | defer | The actor-backed client supplies the gateway boundary. Native gateway admission, status and stream calls still need installed-host qualification. |
| 36 | blind-hunter | `MagicLinkDurableSubmissionService.SubmitAndReadStatusWithPreflightAsync` | medium | defer | A submit response that stays pending can consume the deadline before status polling starts. The shared path is pre-existing and the caller can retry to verify an already committed event. |
| 37 | blind-hunter | `TimeEntryConfirmationSubmissionService.LoadOwnerStreamAsync` | medium | patch | The response checks did not enforce the requested page size. The fold orders contiguous events and checks for ambiguous duplicates. |
| 38 | blind-hunter | `TimeEntryConfirmationSubmissionService.ConfirmAsync` | high | defer | Retained failure or no-op status can pin an identity without a committed event. Story 6.5 already owns attempt-scoped recovery. |
| 39 | edge-case-hunter | `TimeEntryConfirmationSubmissionService.ConfirmAsync` | high | patch | The same directly awaited guard can hold the request past its deadline or deliver a late decision. |
| 40 | edge-case-hunter | `TimeEntryConfirmationSubmissionService.ConfirmAsync` | high | defer | The same retained terminal status blocks a new attempt. Story 6.5 already owns this recovery. |
| 41 | edge-case-hunter | `TimeEntryConfirmationSubmissionService.Equivalent` | low | patch | Duplicate events with incompatible global positions could coalesce when their remaining evidence matches. |
| 42 | edge-case-hunter | `TimeEntry.Handle(ConfirmExternalTimeEntry)` | medium | patch | An existing link with a different capability source loses behavior that the story intends to preserve. |
| 43 | edge-case-hunter | `TimeEntry.ValidateExternalConfirmation` | high | patch | Missing prior source is treated as no confirmation even when the other confirmation fields prove otherwise. |
| 44 | edge-case-hunter | `MagicLinkEventStoreDomainProcessor.ProcessConfirmationAsync` | medium | patch | The rehydrated owner may contain a mismatched scoped submission. The aggregate ID check validates the original record only. |
| 45 | verification-gap | `TimeEntryConfirmationSubmissionService.MatchStoredConfirmation` | medium | patch | Mutate the stored entry, contributor, tenant and source independently under a valid envelope to verify exact readback. |
| 46 | verification-gap | `TimeEntryConfirmationSubmissionService.ConfirmAsync` | medium | patch | The existing timing tests do not wait on an authorization provider. Exercise each guard phase across the configured deadline. |
| 47 | verification-gap | `ExternalContributionConfirmationPersistenceTests` | medium | patch | The restart fixture uses a controlled clock without asserting the resulting stored UTC timestamp. |
| 48 | verification-gap | `ExternalContributionConfirmationPersistenceTests` | medium | patch | The simulated gateway substituted a valid page size for invalid requests that the platform rejects. |

## Design Notes

- **Zero stream pollution:** `AggregateActor` appends `MagicLinkCommitRejected` on `DomainResult.Rejection`. Matching `CommitApprovedTimeExport`, `ProcessConfirmationAsync` returns `DomainResult.NoOp()` on refusal/replay failure and pre-submit checks fail closed.
- **Restart recovery:** `messageId = CreateMessageId(JsonSerializer.Serialize(["confirm", tenantId, actorPartyId, timeEntryId, contributorPartyId, sourceSystem, externalRequestId]))`. When transient command status is gone after restart, `TimeEntryConfirmationSubmissionService` re-authorizes and verifies the owner stream's `StoredTimeEntryConfirmed` (`CorrelationId == messageId`, `CausationId == messageId`, matching fields) before returning `202`.

## Verification

**Commands:**
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` -- expected: exit 0
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false` -- expected: exit 0, zero warnings
- Run all 6 built xUnit v3 executables under `tests/<Project>/bin/Debug/net11.0/<Project>` -- expected: exit 0, zero failures

### Results on 2026-11-27

Verified `c11fd25a48c85712a4d2ff25423133d7a70daa36`, which contains the Story 6.4 implementation from `1972f9e3095579b57b1e0fe7b04ab8e6536cf52f`. Debug/source restore and warnings-as-errors build succeeded with zero warnings and errors. The compiled AppHost configuration and endpoint-model probes passed in `--configuration-only` mode.

All 11 cases in `ExternalContributionConfirmationPersistenceTests` passed. The fixture uses composed workload-authenticated HTTP and the enrolled `/process` receiver. It recreates the host and EventStore actor over retained in-memory actor storage with an empty command-status store. The tests verify one stored confirmation, approval and lock preservation, lost acknowledgement and readback retry, and opaque refusals with zero appended events. Installed-host restart and deployed persistence remain unverified.

All six test executables passed individually, with 3,086 passing cases and zero failures. Architecture passed 95, Contracts 109, Server 912, Projections 801, Integration 1,093, and Works 76. Integration had the five expected default skips, including the opt-in Dapr and performance cases.

### Follow-up verification on 2026-11-28

The reviewed worktree based on `bfdc00e6b3031b200bfd9d5e5e5c5471068dce1d` passed the Debug/source solution restore and warnings-as-errors build. The final Server run passed its authority context ownership test after the host resolver was narrowed to return identity evidence for the existing kernel factory.

All six suites passed with 3,142 passing cases, five expected Integration skips and zero failures. Architecture passed 95, Contracts 109, Server 966, Projections 801, Integration 1,095, and Works 76. The focused composed HTTP run passed 15 cases, covering one stored confirmation after actor and host recreation, the original UTC timestamp, preserved approval and lock, opaque refusals, zero-effect invalid inputs, and recovery after a lost acknowledgement or readback fault. The approved I/O matrix is covered by the composed fixture and Server tests.

The AppHost configuration and endpoint model checks passed. The isolated Release/package restore, packaging, manifest validation, and all six package consumers passed. The isolated runner tooling and package tooling passed 273 and 30 Python tests respectively.

The live baseline command `run-with-temp python3 scripts/run_isolated_magic_link_dapr.py --public-port 18080 --log-directory <local-receipts>` exited 1 before creating resources. The runner reported `Shared-service observation failed during redis_database; preservation is unproved` for Redis database 0. Installed gateway and deployed persistence qualification remain open.

## Migrated story contract

- v7 acceptance status — done
- Verify — Record and confirm through workload-authenticated HTTP with verified Party and target context. Reject missing or forged identities without sharing protected state.
- Epic requirements — R9, R10, R13
- Tracking — [unchanged v6 sprint tracker](../../../archive-v6/sprint-status.yaml)

As an external contributor integration, I want confirmation to apply once to the entry I recorded through the API.

**Acceptance criteria**

- Exercise the actual record route followed by `POST /api/timesheets/external-contributions/{timeEntryId}/confirm`. Load the tenant-scoped owner through EventStore, verify the recorded contributor and target, then acknowledge only a matching committed effect.
- Send the same confirmation twice and read the stream after restart. Exactly one contributor confirmation exists and approval state is preserved. A different tenant or contributor receives an opaque refusal with no effect on the stream.
- Use composed HTTP authentication, the enrolled command receiver and EventStore readback. The success case creates its entry through the API without inserting aggregate state into the test.

<a id="story-65-bound-external-recording-readback-and-expose-uncertain-outcomes"></a>

## Original build metadata

~~~yaml
title: 'Persist workload-authenticated external confirmation'
type: 'feature'
created: '2026-11-27'
status: 'done'
route: 'dispatch'
baseline_commit: 'cc09d6383290e0b717de0bc53cd4c19ef1360ae3'
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/implementation-artifacts/epic-6-context.md'
~~~
