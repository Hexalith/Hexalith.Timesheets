---
title: Verify publication before acknowledging external recording
type: bugfix
ticket: 11
created: '2026-12-20'
status: done
baseline_revision: '8caff1b9c5940438cf5c0e78f0a25e63cf923883'
route: full
route_source: auto
risk: high
review: thorough
review_source: pinned
lenses_ran: [blind-hunter, edge-case-hunter, verification-gap, intent-alignment]
review_loop_iteration: 0
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md"
  - "docs/launch-readiness.md"
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces:** R2, R4, R5

A retained recording can survive failed publication. Two missing status reads around an exact owner batch currently allow a false receipt. Require a scoped terminal completion and exact owner evidence together. Preserve EventStore 7.0.1 repair for published duplicates.

## Boundaries & Constraints

**Always** preserve the original deadline, cancellation, command identity, comment policy, owner attribution and opaque responses. Keep the Platform 4.14 hold, blocked in-progress Stories 3.6, 3.7 and 6.8 and launch FAIL.

**Never** change dependencies, deployment, AppHost, ServiceDefaults, public contracts, confirmation retry admission (3.12, DW-195), retained comment handling (3.13, DW-198) or capability replay (3.14, DW-212).

## I/O & Edge-Case Matrix

| ID | Scenario | Input / State | Expected behavior | Failure handling |
|---|---|---|---|---|
| R4, R5 | Failed publication after restart | Absent or domainless status, bare, InFlight, unknown or PublishFailed acknowledgement | One original batch, no republish | Opaque 403 and one indeterminate outcome |
| R2, R4 | Successful restart | Absent or legacy Received repaired at a later clock | Actual scoped Completed, null sequence, matching ordered actor-bound batch | Refuse missing evidence |
| R2, R5 | Delayed completion | Bare, InFlight or lost reply | One submit, empty 202, committed after readback | Preflight completion skips submit and logs already-recorded after verification |
| R4 | Invalid evidence | Foreign IDs, scope, count, code, sequence, contradictory status, retry flag, payload, order, lineage, actor, pages or scan limits | Withhold success | Indeterminate |
| R2, R5 | Terminal outcomes | Late PublishFailed, TimedOut, stall or exhaustion | Refuse and cancel outstanding I/O | Verified rejection or definitive submit refusal logs policy-refusal, caller cancellation propagates silently |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs` owns preflight, one dispatch and terminal polling. Preserve acknowledgement guards, failure classification and other callers.
- `src/Hexalith.Timesheets.Server/MagicLinks/DurableSubmissionObservation.cs` carries a recording-only bypass.
- `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs` owns strict completion checks, sequence readback and bounded recovery.
- `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs` supplies the composed gateway, real actor and placeholder switch.

## Tasks & Acceptance

- [x] `tests/Hexalith.Timesheets.Server.Tests/TimeEntryRecordSubmissionServiceTests.cs` and `tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionRecordingPersistenceTests.cs` demonstrate false success before correction. Cover the matrix for Draft and Submitted. Compare IDs, count, order, actor and lineage.
- [x] Remove the statusless success route in the three Server files above. Reuse scoped completion validation and both owner readers.
- [x] Verify both suites, diagnostics privacy and shared submission consumers, then run all six local executables and configuration guards.

**Acceptance criteria**

- BUG-01 (R4) WHEN a recording succeeds, it shall have matching Completed and exact owner evidence.
- BUG-02 (R4) IF the sequence is absent, THEN recovery shall verify contiguous pages, actor and batch boundary within 64 pages, 5,000 events and 16 MiB.
- BUG-03 (R5) IF publication fails or remains unverified, THEN HTTP shall return opaque 403.
- BUG-04 (R2) WHEN uncertain, recording shall emit exactly one indeterminate-commit.
- BUG-05 (R4) IF acknowledgement reports PublishFailed, THEN observation shall stop immediately.
- BUG-06 (R2) WHEN awaiting completion, recording shall poll the same identity within the original deadline without resubmitting.
- BUG-07 (R2) WHEN the caller cancels, cancellation shall propagate without an indeterminate log.
- BUG-08 (R5) WHEN both proofs match in time, HTTP shall return empty 202.
- WHEN correcting behavior, tests shall fail first and pass afterward. IF all cases already pass, THEN record reproducible proof without a behavior change.

## Implementation Notes

- Before correction, the unchanged Debug/source build passed with zero warnings and errors, both recording classes passed (175 service, 52 integration) and the configuration-only guards passed. The EventStore source at `dd6675c3b4fb612bd29273fde91205a95ca1d435` matched v7.0.1 for command recovery, idempotency, submission, command and stream contracts.
- Regression reproduced in a disposable copy with production code unchanged. In the two methods below, change only the expected service result to false and restart HTTP status to Forbidden, rebuild and run the indicated executable filters.
  - Server.Tests `-method Hexalith.Timesheets.Server.Tests.TimeEntryRecordSubmissionServiceTests.InFlightAndOmittedReasonRecoverMatchingOwnerBatchIdentically` failed 4/4. Both Draft and Submitted returned true for bare and InFlight replies with missing status.
  - IntegrationTests `-method Hexalith.Timesheets.IntegrationTests.ExternalContributionRecordingPersistenceTests.RecordingWithFailedPublicationRecoversOwnerBatchAfterRestartWhenStatusIsLost` failed 1/1. Retry returned HTTP 202 after failed publication instead of 403.

- Permanent regression tests on unchanged production reproduced all eight failures. InFlightAndOmittedReasonCannotProvePublicationEvenWithMatchingOwnerBatch returned true in all four cases. RecordingWithFailedPublicationRefusesAfterRestartWhenStatusIsLost returned 202 for both states with either an absent status or a domainless placeholder. The same eight cases passed after correction.
- Removed the alternate recovery callback, Recovered flag and early return. The observer polls the original command until terminal status or deadline. Only a scoped Completed can enter the existing sequenced read or actor-bound recovery scan. Explicit PublishFailed and foreign replies stop after one preflight and one dispatch.
- The focused Debug/source runs passed 206 service cases, 61 recording HTTP cases, 12 diagnostics privacy checks, 268 shared submission cases and 111 period recovery cases. The actor fixture repaired all four published restart combinations without a sequence. Failed publication retained one batch, no republish and one opaque refusal per attempt.
- An intermediate broad run used a stale Server test assembly and failed 11 cases. Rebuilt with final test sources, including corrected malformed-page and missing-stream fixtures. The full Server run passed 1,441 cases.

- Final Debug/source restore and warnings-as-errors build passed with zero warnings and errors. The six xUnit reports contain 3,975 passes, zero failures and eight opt-in or reserved performance and infrastructure skips. Architecture passed 95, Contracts 110, Server 1,441, Projections 875, Works 76 and Integration 1,378. All 267 recording cases ran. Configuration-only AppHost guards and scoped diff checks passed. This is local evidence only.

- Post-review verification passed on the updated fixtures. Every reason starts from an independent failed publication with the default setup timeout. All 16 first-restart combinations retained the 500 ms retry limit, refused without republishing and preserved the original IDs. Both the cold restart test and all six executables passed again with the same counts, followed by the configuration guards. No production timeout changed.

### Verification after the dependency sync

- Reviewed the recording fix at `b028d3abd14772b3f10e6d9ea63d29cf59224733` with the subsequent sync at `c77bfde55cb01ddf4979c65589ea472234d9face`. Only test documentation and names changed during review. No production code or dependency revisions changed.
- The standard restore below failed with NU1109. Parties pins Commons.UniqueIds 3.0.8 while EventStore.Contracts 7.5.0 requires at least 3.0.9. Appending `-p:HexalithCommonsVersion=3.0.9` to both restore and build selected the root catalog value in the disposable workspace. The Debug/source build had zero warnings and errors.
- Both focused classes passed against EventStore source `a2bf800cf2705ec6b6550436cd5db846f732bec3` (206 service and 61 HTTP cases). The restart cases cover missing status and the legacy domainless placeholder. The scoped Received control in `RecoveryRequiresExactOwnerEvidenceAndRespectsObservedStatus` refuses without reading the stream.
- Across six executables, 3,975 tests passed, eight were skipped and none failed. All 64 configuration-only AppHost checks passed. This run establishes local behavior only. Launch remains **FAIL**.

### Regression check after the test signature review

- At `2c6588e6550584a256536096410899080e6df3e4` with the four test names and summaries updated, both focused classes passed (206 service and 61 HTTP cases). The build used the same Commons override described above.
- In a separate disposable copy, keep these tests and dependencies and replace only the three Server files in the Code Map with their contents at `baseline_revision`. Run the two executables with `-method` and the fully qualified names of `InFlightAndOmittedReasonCannotProvePublicationEvenWithMatchingOwnerBatchAsync` and `RecordingWithFailedPublicationRefusesAfterRestartWhenStatusIsLostAsync`. Both exited 1. All four service cases returned true and all four HTTP cases returned 202 after failed publication. The current code refused all eight.
- The final Debug source build passed with zero warnings and errors using `-p:HexalithCommonsVersion=3.0.9` on restore and build. Across six executables, 3,975 tests passed, zero failed and eight opt-in or reserved cases were skipped. All 64 AppHost configuration checks passed. Live Dapr and deployed acceptance remain unverified.

### Thorough review evidence on 2026-12-20

Local and remote main were `5ad5a43caa211d1ff791188c726d2603c7b262c2`. Standard Debug/source restore and warnings-as-errors build passed without version overrides. The actual Parties graph resolved EventStore.Contracts 7.5.0 and Commons.UniqueIds 3.0.9.

| Acceptance | Verification |
|---|---|
| BUG-01 and BUG-02 | Both states require scoped Completed. Foreign sequence-less completion never opens the stream. Contiguous actor-bound reads verify both sides of the batch boundary, even after a transient fault. Test exact and excess 5,000-event and 16 MiB boundaries, and stop after 64 page attempts. The transport cannot cap the byte size of a page before receipt. A page crossing the byte limit cannot establish proof. |
| BUG-03 and BUG-04 | All 16 failed-publication restarts exercise an absent or legacy placeholder status. The endpoint returns opaque 403, logs one indeterminate outcome and retains the original IDs, payloads, actor, order and lineage with no further publication. Verified rejection and definitive submission refusal remain policy refusals. |
| BUG-05 and BUG-06 | Explicit PublishFailed stops after preflight and one dispatch. A retryable status following InFlight can still complete on the original identity. Delayed, missing, lost-reply and stalled paths retain one deadline. No repeated submission. |
| BUG-07 and BUG-08 | Cancellation propagates through submit, status and readback with no uncertainty log. Matching completion plus exact evidence returns empty 202, with committed after dispatch or already-recorded on preflight and zero dispatches. |
| Regression | Before changing main production code, the updated service class failed eight of 220 cases. Two missed automatic completion, two failed to preserve the cursor or head after a fault and four fetched another page after exhausting the allowance. All 220 passed with the correction. |

#### Gateway evidence

The local EventStore.Server 7.5.0 package metadata identifies tag `v7.5.0` at `007f17c657d84b5c26ec7b499cdcfe94d4704635`. The workspace instead references `a2bf800cf2705ec6b6550436cd5db846f732bec3`. Both versions use the same actor repair criteria. Their gateway fallbacks differ.

Run the IntegrationTests executable with `-method Hexalith.Timesheets.IntegrationTests.ExternalContributionRecordingPersistenceTests.GatewayFallbackCannotProvePublicationAfterFailedRepairAsync` and `-method Hexalith.Timesheets.IntegrationTests.ExternalContributionRecordingPersistenceTests.RecordingReadbackTimeoutIsOpaqueAndRestartRecoversOneBatchAsync`. Repeat in a second disposable source copy using the tagged EventStore source in place of its pinned checkout. Both exercise the EventStore submit handler, catalog authority and aggregate actor with in-memory stores and the fixture's workload status visibility rules. Neither starts a deployed gateway.

- A successful repair from absent or legacy Received yields scoped Completed without a sequence and one verified batch in both states.
- When the conditional repair write fails, 7.5.0 writes domainless Received. The first request returns 403. The next request repairs the retained row and returns empty 202.
- The newer source writes scoped Received. The next request polls that visible status without another submission and returns 403 if it persists. Recovery of this row belongs to EventStore. No fallback can replace verified completion. No republish or extra batch occurred.

### Local acceptance decision

Accepted on 2026-12-20 for BUG-01 through BUG-08. Replacing just the three Server files from the original baseline in a disposable copy reproduced four false service successes and eight false HTTP receipts across the independent restart rows. The final focused run passed 220 service and 75 HTTP cases, 12 diagnostics privacy checks, 266 shared submission cases and 111 period recovery cases. All six gateway and restart cases passed separately on each source revision with a version-specific fallback assertion.

The six local executables passed 4,003 cases with zero failures and eight opt-in or reserved skips. The configuration-only guard command passed all 64 checks. The final fixture ordering and environment cleanup were rechecked with both gateway revisions, the complete recording class, the 95 architecture tests and all six Works probes with `hexalithcommonsversion=0.0.1` inherited. AppHost validation used Debug and started no resources. No runtime, installed gateway, staging or deployment acceptance. Launch remains **FAIL**.

## Plan Change Log

## Review Triage Log

Quick review found two medium issues. Independent verification found one more medium issue. No high, low, false or uncertain findings.

| Finding | Verdict | Action and evidence |
|---|---|---|
| Shared restart state | Medium | Patch. CreateActor reuses the mutable state manager by tenant and entry. Seed each reason separately to compare first retries. |
| Missing proof of publication attempt | Medium | Patch. Zero published also permits a command interrupted before publication. Verify the publisher received the original IDs in order and the matching correlation. |
| Setup deadline | Medium | Patch. An extra focused run passed 60 of 61. The initial Draft command was still Processing with zero events after 500 ms. Use the normal host timeout for setup separately from the retry deadline. |

### Resumed Quick review

| Finding | Verdict | Action and evidence |
|---|---|---|
| Current EventStore fallback | Medium, unverified impact | Defer gateway compatibility. A separate dependency sync after the fix changed the catalog to 7.5.0. The gateway can write a scoped Received after routing. The actor accepts only an absent status or a matching domainless Received for sequence-less repair. The fixture exercises those two cases. Whether a published duplicate encounters a retained scoped fallback needs gateway evidence. |
| New and renamed async tests | Low | Patch. Added XML summaries and the required Async suffix to eight public tests in the two recording suites. |

### Quick review of the remaining changes

| Finding | Verdict | Action and evidence |
|---|---|---|
| Debug restore after the dependency sync | Medium | Defer. The standard restore reproduced NU1109 in Parties.Contracts. The separate sync selected EventStore.Contracts 7.5.0, which requires Commons.UniqueIds 3.0.9 while Parties selects 3.0.8. The recording fix changed no dependency pointers. |
| Four test signatures changed without renaming the methods | Low | Patch. The restart test and three recovery tests gained parameters or changed their types. Their declarations still lacked XML summaries and the required Async suffix. No active filters reference the old names. |

### Thorough review on current main

| Lens and finding | Verdict | Evidence and action |
|---|---|---|
| Blind 1 · scoped gateway fallback | Medium | Carried from the resumed review. The requested handler probe now confirms that a visible scoped Received suppresses redispatch. The released 7.5.0 fallback differs. See gateway evidence below. |
| Blind 2 · armed publication retry | Medium | Patched. EventStore maps retryable PublishFailed to InFlight. Both states missed subsequent completion. Only recording now keeps observing that status. An explicit failed acknowledgement still stops immediately. |
| Blind 3 · scan reset | High | Patched. After a transient failure the reader restarted from zero and reset all counters. Resume the failed cursor with the existing evidence and remaining limits. |
| Blind 4 · extra page at an exhausted limit | Medium | Patched. Both states fetched 51 pages of 100 or three pages of 8 MiB. Stop at 50 or two respectively and cap the next request by the remaining event count. |
| Blind 5 · immediate deadline advance | Medium | Patched the delayed-completion control to wait for multiple missing observations before allowing success. |
| Blind 6 · combined acknowledgement cases | Low | Patched. Each state, placeholder and omission reason now has its own theory row and independent actor storage. |
| Blind 7 · initial delivery proof | Medium | Patched. Check publication of the ordered IDs with matching correlation and the successful count before restart. |
| Blind 8 · payload comparison | Medium | Patched. Compare retained bytes alongside event IDs, order, attribution and lineage. |
| Blind 9 · graph environment injection | False | The lowercase injection deliberately exercises cleanup before spawning the graph probe. Explicit MSBuild overrides remain in the argument list. |
| Blind 10 · Works probe environment | Medium | Patched. An inherited lowercase Commons version changed the partial catalog result to 0.0.1 in two cases. Remove test-only overrides case-insensitively as the graph fixture does. |
| Blind 11 · synthetic graph | False | The graph fixture tests propagation. The standard solution restore exercises the actual Parties transitive floor, resolving EventStore.Contracts 7.5.0 and Commons.UniqueIds 3.0.9 without overrides. |
| Blind 12 · repeated reference metadata | False | Both passes forward identical evaluated properties. The second includes SDK-added references. No divergent assignment occurs in restore, build or the override fixture. |
| Blind 13 · stale reproduction | Low | Updated deferred-work guidance with the current filter and baseline. Keep the original bug report as historical reproduction. |
| Edge 1 · lowercase property | Medium | Confirmed with the isolated Works probe. Covered by the case-insensitive cleanup above. |
| Edge 2 · removed method | Low | The old method exists only at the pre-fix revision. The reproduction notes and current filter distinguish them. |
| Edge 3 · disappearing continuation | High | Patched. A transient lookahead fault followed by a shorter head returned success in the new test on main. The scan now preserves the head and refuses regression. |
| Verification 1 · premature polling stop | Medium | The controlled clock checks two absent post-submit probes, no early read and completion on the fourth status call. |
| Verification 2 · foreign repair | Medium | Added a foreign tenant with no sequence and exact local batch in both states. Neither may read the owner. |
| Verification 3 · boundary evidence | Medium | Added an exact batch with lookahead at and beyond both the event and byte limits, for both states. |
| Alignment 1 · dependency freeze | False | The separate sync and version forwarding predate this review on main. No dependency or catalog changed in the recording work. |
| Alignment 2 · gateway surface | Medium | Carried. Exercised the actual submit handler with conditional repair failure, an in-process actor and bound status translation. Installed transport remains outside local acceptance. |
| Alignment 3 · actor on sequence-bearing receipts | False | BUG-02 requires actor-bound recovery without a sequence. Sequenced receipts retain identity and payload verification. DW-199 still owns historical subject qualification. |
| Alignment 4 · cumulative allowances | High | The recovery loop now charges every attempt and preserves progress across a transient fault. |
| Alignment 5 · adjacent stories and holds | False | The wider diff includes planning history only for the other tickets. This review changes no deployment gate or launch classification. |
| Local run · cold HTTP setup | Medium | Initial focused runs timed out before the owner read in the 200 ms missing-stream and 250 ms stall cases. Give the composed host two seconds, keep the short read timeout, and retain the independent fake-clock deadline tests. |

## Design Notes

Keep a single success gate. Use the existing actor fixture to distinguish repaired status from a mere receipt. Keep recovery-specific checks on sequence-less completion.

## Verification

Run in a disposable Debug/source workspace under `run-with-temp`.
Use the workspace instructions in AGENTS.md. Keep build outputs beneath $TMPDIR. The baseline used a private copy via rsync excluding bin, obj, node_modules, .git, references/*/references/ and references/*/_bmad*, then copied root .git excluding modules for MinVer. Set DOTNET_CLI_HOME=/tmp/dotnet-cli-home and NUGET_PACKAGES=$HOME/.nuget/packages. Keep existing planning changes intact. No staging, commits, dependency changes or live infrastructure.

- `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false`
- `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`
- Run each `tests/<Project>/bin/Debug/net11.0/<Project>` individually. Use `-class` with each fully qualified recording suite for focused evidence.
- `python3 scripts/check_magic_link_apphost_guards.py --configuration-only`
