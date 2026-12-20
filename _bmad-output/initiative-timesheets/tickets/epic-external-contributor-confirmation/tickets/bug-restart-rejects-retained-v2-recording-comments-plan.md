---
title: Recover retained v2 recording comments after status loss
type: bugfix
ticket: 13
created: '2026-12-20'
status: built
baseline_revision: 'fdd0641284c8d55f3f857ae6bdb3997c3132156b'
route: full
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
  - "_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-recording-succeeds-without-verified-publication.md"
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces:** R2, R4, R5

After a restart, a published recording can lose its status. A later repaired completion currently fails to recover the original v2 comment. When status is absent, establish the exact historical batch before dispatch and verify it again after scoped completion. Keep v3 mandatory for fresh comments.

## Boundaries & Constraints

**Always** preserve tenant and actor binding, server policy, redaction, projection, external display and finance suppression. Keep the 3.11 deadline, cancellation, limits, single dispatch and opaque outcomes.

**Never** trust caller publication fields, rewrite evidence, republish a duplicate or change public contracts, hosting, dependencies or launch classifications. Preserve the Platform 4.14 hold, blocked in-progress 3.6, 3.7 and 6.8 and launch FAIL. Leave 3.12, 3.14 and primary historical actor certification (DW-199) separate.

## I/O & Edge-Case Matrix

| ID | Scenario | Input | Result | Failure handling |
|---|---|---|---|---|
| R2, R4, R5 | Retained Draft or Submitted | Exact v2 before dispatch, matching Completed with or without sequence at a later clock | Empty 202, committed after dispatch or already-recorded for preflight completion | Changed first or second event denies |
| R4, R5 | Missing proof | Empty, partial, missing, unreadable or ambiguous history, v2 first seen after submit | No v2 acceptance | Opaque 403 |
| R2, R4 | Comment checks | Fresh v3 or no comment with verified completion | Normal success | Reject fresh v2, forged authority, inconsistent redaction, unsupported versions or invalid finance decisions |
| R2, R5 | Uncertain publication | Explicit or retained failure, absent or malformed completion | No receipt | One indeterminate-commit, opaque 403 |
| R2, R4 | Concurrent retries or stalled page | Same identity, bounded proof | One retained effect, at most one submit per call | Cancel outstanding work, propagate caller cancellation without uncertainty logging |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs` owns the status-null branch after preflight retries. Observe prior evidence only there for commented recordings, before calculating remaining submit time.
- `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs` owns read limits, actor and batch validation, comment matching and outcomes. Preserve both completion paths.
- `src/Hexalith.Timesheets.Contracts/Policies/TimeEntryCommentPolicy.cs` defines valid finance decisions. Reuse the existing publication issuer and strict comment checks.

## Tasks & Acceptance

- [x] `tests/Hexalith.Timesheets.Server.Tests/TimeEntryRecordSubmissionServiceTests.cs` — reproduce both states first. Exercise the matrix with frozen pages, copied bytes, changed identities, payloads, issued decisions, lineage, actor and limits.
- [x] In the two Server services above, capture request-local proof before dispatch and bind both forms of readback to it. Keep status presence separate from proof and preserve other observers.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionRecordingPersistenceTests.cs` — seed synthetic historical events through the actor using `ComposedConfirmationHost.ProcessThroughActorAsync` in `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs`. Race duplicate requests, exercise both completion forms and compare retained envelopes. Distinguish pre-submit reads from readback in existing fault scripts and counters.

**Acceptance Criteria:**

- BUG-01 (R4) WHEN status is absent, the service shall require pre-submit evidence for retained v2.
- BUG-02 (R2) WHEN completion returns, the service shall verify the same actor-bound batch.
- BUG-03 (R4) IF a new recording carries a comment, THEN it shall require v3.
- BUG-04 (R2) IF v2 carries a server finance decision, THEN the service shall refuse.
- BUG-05 (R5) IF proof conflicts or completion remains unverified, THEN HTTP shall return opaque 403.
- BUG-06 (R4) WHEN recovery succeeds, the original events and decisions shall remain unchanged.
- BUG-07 (R5) WHEN verification passes, HTTP shall return empty 202.
- WHEN correcting behavior, tests shall fail first and pass afterward. IF pre-existing behavior passes, THEN retain reproducible evidence without a behavior change.

## Implementation Notes

The scoped recording service obtains the current access guard through `AddTimesheetsServerKernel`. The guard verifies tenant, contributor and the requested Project or Work before gateway access, including on cached retries. Direct construction without the server guard fails closed. The owner still verifies new commands independently. The final cancellation check follows the byte comparison.

The recording observer checks history only after an absent preflight and only for a comment. A missing initial stream or a complete scan with no matching lineage permits dispatch without historical proof. Conflicting, partial or unreadable history stops the request. The scan verifies actor, scope, order, lineage, text and issued decisions, then copies the payloads before dispatch. Both completion paths compare the complete event envelopes and bytes. A pending status cannot stand in for preflight completion.

The prior scan and recovery scan each retain the 64-attempt, 5,000-event and 16 MiB limits from 3.11. All reads, polling and the single possible dispatch share the original deadline. Commented requests with absent status incur an extra owner read even on a fresh stream. No snapshot survives the request.

### Regression evidence

Run the Server executable with `-method Hexalith.Timesheets.Server.Tests.TimeEntryRecordSubmissionServiceTests.RetainedV2RecordingRequiresOriginalBatchAsync`. Before correction four of six cases failed. Both Draft and Submitted refused a retained comment after repair, with and without a sequence. Both completed preflight controls passed. The first correction still accepted all four negative cases in `NonterminalPreflightCannotProveHistoricalCommentAsync`. Separating completed preflight from status presence fixed those cases.

### EventStore compatibility

The standalone catalog now selects the published 7.5.1 packages. Their Server metadata identifies `964bf9c0576b0918533f045e5fd0177106a284df`. The [7.5.0 gateway behavior](bug-recording-succeeds-without-verified-publication-plan.md#gateway-evidence) also applies to 7.5.1. Both can repair a domainless Received on the next duplicate. The current source checkout sets the domain. If that scoped Received persists after failed repair, retries still return opaque 403. The upstream availability limitation remains open.

The composed HTTP tests use the in-process EventStore submit handler and actor with synthetic historical events. The real repair omits the sequence. A separate scripted gateway response supplies it to exercise the other readback path. These checks grant no installed gateway, runtime or deployment acceptance.

### Matrix verification

The final Debug source build passed with zero warnings and errors. The six local executables passed 4,074 tests with zero failures and eight opt-in or reserved skips. The 757 focused passes included 283 recording service, 83 recording HTTP, 268 shared submission, 111 period recovery and 12 diagnostics privacy cases. All 64 AppHost configuration checks and `git diff --check` passed.

| Criteria | Executed controls and results |
|---|---|
| BUG-01, BUG-02 | Six retained service cases passed. All 17 changes to IDs, attribution, lineage, metadata, times, bytes and policies denied the receipt. This includes mutating a reused buffer and replacing v2 with v3. |
| BUG-01, BUG-05 | Twelve prior-history cases covered empty, unrelated, partial, missing, ambiguous, unreadable and incorrectly scoped proof, with fresh v3 controls. Four pending status cases denied v2. Both HTTP cases that hid the pre-existing batch returned opaque 403 after actual completion. |
| BUG-03, BUG-04 | Seven forged or incompatible comment cases failed closed, including both Allowed and Excluded as server finance decisions on v2. Verified v3 and uncommented controls succeeded. |
| BUG-05 | All 16 failed-publication restart cases, both explicit failure controls and the absent, stalled and mismatched completion controls withheld success. They checked one indeterminate outcome. Caller cancellation during prior proof, submit, status or readback propagated without that log. |
| BUG-06, BUG-07 | Four concurrent HTTP cases at a later clock each retained a single Draft or Submitted batch with unchanged envelopes and no republication. Both attempts returned empty 202 with one dispatch each. Preflight completion returned empty 202 without dispatch. The deadline and allowance tests also passed. |
| R2, AD-2 | Two denied HTTP retries with missing or cached status returned opaque 403 with one policy refusal and no gateway calls. Five service tests covered Project and Work target binding, an absent guard, a stalled guard and caller cancellation. |

Release builds with published packages passed all 283 recording service tests on both 7.5.0 and 7.5.1. The 7.5.1 HTTP suite passed all 83 cases. With `-p:HexalithEventStoreVersion=7.5.0` on restore and build, the two 3.11 gateway methods, both new restart methods and the denied-retry method passed all 14 cases. All seven EventStore package references resolved to the requested version in each build.

## Plan Change Log

- After approval, the user separately requested the latest EventStore. Local dependency commit `0aec1550303dced391ac727eb61ab53c3713b17a` supplies stable 7.5.1 packages and source `cb6cbff5d500877441a0c81dfa14101547162496`. Keep that baseline intact. Six gateway controls passed in each build mode. The recording change itself stays dependency-neutral.
- Review required the existing access guard at the recording boundary. The Server registration in `Runtime/ServiceCollectionExtensions.cs` supplies it without a public signature change. [Standalone guidance](../../../../../README.md#build-and-test) documents scoped resolution. Both denied-retry controls returned 202 before correction. The rejection-prefix fixture uses an unavailable activity type to keep the owner rejection distinct from denial at the access guard.

## Review Triage Log

Both Quick review findings were corrected and reverified. No new deferrals. The separate EventStore scoped Received follow-up remains open. Launch remains **FAIL**.

| Finding | Verdict | Evidence and action |
|---|---|---|
| Current access before prior proof | High | Patch. The HTTP workload policy and context establish identity. The EventStore actor returns a cached result on an exact duplicate without invoking the domain recording guard. The new pre-submit scan therefore needs the existing command guard for contributor and target before gateway work. Test revoked access with no stream read or dispatch. |
| Cancellation during comparison | Medium | Patch. The last linked token check preceded the envelope and payload comparison. Check it after computing the result and before selecting the outcome so an expired deadline or cancelled caller wins. |

## Design Notes

Reuse bounded owner validation for prior evidence and recovery. An initial missing stream gives no historical proof and must allow fresh v3. Preserve the 64-page, 5,000-event and 16 MiB allowances. Snapshot event bytes and compare by content plus envelope fields. A changed v2 batch cannot qualify as fresh v3. Keep the preflight Completed control and the single publication gate.

## Verification

Run in a disposable copy under `run-with-temp`.

- `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false`
- `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`
- Run `tests/<Project>/bin/Debug/net11.0/<Project>` with `-class` for the two recording suites above, diagnostics privacy and shared submission consumers. Run all six executables individually. Require zero failures.
- `python3 scripts/check_magic_link_apphost_guards.py --configuration-only` and `git diff --check` must pass.
