---
title: Verify publication before acknowledging external recording
type: bugfix
ticket: 11
created: '2026-12-20'
status: built
baseline_revision: '8caff1b9c5940438cf5c0e78f0a25e63cf923883'
route: full
route_source: auto
risk: high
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

## Design Notes

Keep a single success gate. Use the existing actor fixture to distinguish repaired status from a mere receipt. Keep recovery-specific checks on sequence-less completion.

## Verification

Run in a disposable Debug/source workspace under `run-with-temp`.
Use the workspace instructions in AGENTS.md. Keep build outputs beneath $TMPDIR. The baseline used a private copy via rsync excluding bin, obj, node_modules, .git, references/*/references/ and references/*/_bmad*, then copied root .git excluding modules for MinVer. Set DOTNET_CLI_HOME=/tmp/dotnet-cli-home and NUGET_PACKAGES=$HOME/.nuget/packages. Keep existing planning changes intact. No staging, commits, dependency changes or live infrastructure.

- `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false`
- `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`
- Run each `tests/<Project>/bin/Debug/net11.0/<Project>` individually. Use `-class` with each fully qualified recording suite for focused evidence.
- `python3 scripts/check_magic_link_apphost_guards.py --configuration-only`
