---
title: "Historical actor identity on Completed recording receipts"
ticket: ""
source: "_bmad-output/initiative-timesheets/deferred-work.md#dw-199-verify-historical-actor-identity-on-completed-external-recording-receipts"
status: blocked
blocked_reason: "EventStore has not certified the subject mappings for supported Timesheets histories."
interactive: true
review: medium
baseline_revision: "98e674af3bd996439cff1d4b665861c8169a1d49"
---

# DW-199 investigation

**Keep [DW-199](deferred-work.md#dw-199-verify-historical-actor-identity-on-completed-external-recording-receipts) open.** A retry can succeed with a sequenced Completed receipt and become indeterminate after sequence loss, even with identical events. The difference occurs when an event lacks the intended Party's `UserId`. We have no certified example of this happening in supported history. Preserve both acceptance rules.

## What the source establishes

On 2027-01-01, I compared the workload principal, command mapping, envelope, persistence and stream DTO code with `git show`. I checked 65 of 66 distinct EventStore gitlinks from Timesheets `dd10288` through `98e674a` and 62 local stable release tags containing `cf10b4c7e` and merged into `v8.2.2` (first tag `v3.121.0`). These sets overlap. They describe source coverage only.

- **Timesheets input.** At `dd10288`, the endpoint and outbound assertion used `party_id` then `NameIdentifier`. Commit `39e1455` excluded synthetic workload subjects from the outbound fallback. Commits `407acac` and `0752eab` added and hardened [signed binding resolution](../../src/Hexalith.Timesheets/Runtime/ExternalContributionRequestContext.cs#L25). The [outbound assertion](../../src/Hexalith.Timesheets/Runtime/EventStoreGatewayWorkloadAssertionSource.cs#L27) carries the resolved actor separately from tenant and domain. The service compares the contributor and actor separately.
- **Gateway identity.** Starting with the first recording pin `5976ec93a`, [workload authentication](../../references/Hexalith.EventStore/src/Hexalith.EventStore.ServiceDefaults/Authentication/WorkloadAssertionEvaluator.cs#L127) derived `workload:<caller>` as the name identifier and the bare caller from `azp` as `eventstore:workload`. EventStore v3.125.0 rejected repeated actor bindings even when identical (`db23b1935`). In v5.1.0, `fd07d0ab3` stopped emitting the legacy caller alias `dapr_caller_app_id`. Neither change turned the caller into a Party.
- **Command mapping.** The [ordinary workload command](../../references/Hexalith.EventStore/src/Hexalith.EventStore/Controllers/CommandsController.cs#L245) takes `UserId` from `eventstore:bound-actor`, falling back to the bare caller when absent. Only the bound actor supplies the verified actor extension. From `58e3ed95d` the separate signed bound route gives its verified principal precedence. [Recording](../../src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs#L838) uses the ordinary route. From `1d86b49eb` (v3.128.3), the separate `AuthenticatedSubject` field has no bare-caller fallback.
- **Owner write and read.** Both the original and current [recording processor](../../src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs#L367) require [command UserId and the verified actor](../../src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs#L702) to match the intended Party. A caller fallback alone cannot meet this gate. [Envelope conversion](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Server/Commands/SubmitCommandExtensions.cs#L58) and [event persistence](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Server/Events/EventPersister.cs#L330) copy the command user to each event. [Ordinary readback](../../references/Hexalith.EventStore/src/Hexalith.EventStore/Controllers/StreamsController.cs#L667) preserves nonblank values and maps blank values to null. The native proof exception introduced in `dc4674247` does not apply here.
- **Completion repair.** EventStore `f84fad626` (v5.7.0) added completion repair from a retained successful duplicate. The [current repair](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Server/Actors/AggregateActor.CommandRecovery.cs#L263) can restore the count without the range. Timesheets still requires verified Completed status. A retained comment batch found before dispatch also requires owner scans and unchanged evidence even when completion supplies a sequence.

The source links above point to the current checkout (EventStore v8.2.2 at `8661a6bb0`). The missing pin belongs to Timesheets `23b79a3`. Local Git could not resolve it. `gh api repos/Hexalith/Hexalith.EventStore/commits/fe7b4123a8e7ecb10d0c924f8f48ccd335cac476` returned HTTP 422, “No commit found for SHA”. The [in-process adapter](../../tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionConfirmationPersistenceTests.cs#L1397) assigns the signed actor to both fields itself. Neither a source match nor the adapter certifies deployed histories.

## Verification & AC Proof

The [paired tests](../../tests/Hexalith.Timesheets.Server.Tests/TimeEntryRecordSubmissionServiceTests.cs#L553) use one authorized request, one owner page and two preflight Completed responses differing only in `CommittedEventSequence`. The [command ID](../../src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs#L143) binds tenant, acting Party, entry, source system and external request. Event IDs, order, correlation, causation, payload and timestamps stay fixed. Each event independently has the intended actor, null, or a conflicting Party equal to the contributor.

| ID | Implementation | Executed test | Observed result |
| --- | --- | --- | --- |
| Draft | [Sequenced page](../../src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs#L184) and [owner scan](../../src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs#L297) | `CompletedRecordingComparesEnvelopeActorsWithAndWithoutSequenceAsync` | Sequenced accepted 3/3. Scan accepted only the matching recording (1/3). |
| Auto-submitted | [Ordered batch](../../src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs#L401) | Same theory, all nine recorded/submitted pairs | Sequenced accepted 9/9. Scan accepted only two matching actors (1/9). |
| Payload submitter | [Submission checks](../../src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs#L435) | `CompletedRecordingRejectsWrongSubmitterWithAndWithoutSequenceAsync` | Both withheld success with matching envelopes and a different payload submitter. |
| Retry | [Readback assertions](../../tests/Hexalith.Timesheets.Server.Tests/TimeEntryRecordSubmissionServiceTests.cs#L595) | All 13 cases | Each path read the owner. Successful retries logged `already-recorded`, failures logged `indeterminate-commit`. No resubmissions. |

All 13 cases passed in Debug with source references. In disposable copies, requiring actor equality on the sequenced path failed 10 cases. Removing the owner scan actor check also failed 10. Removing payload submitter equality failed the control. Production code remains unchanged.

The Debug source build passed with warnings as errors. The six xUnit executables reported 4,201 passes, eight infrastructure and performance skips and zero failures. A separate run of `ExternalContributionRecordingPersistenceTests` passed all 85 cases. `python3 scripts/check_magic_link_apphost_guards.py --configuration-only` passed without starting services.

## Evidence required from EventStore

Ask the authorized EventStore history owner for a dated, sanitized certification covering each supported writer and reader combination.

1. Inventory the deployed gateway, issuer, actor and reader versions, immutable builds, effective routes and binding configuration for each retention period. Include upgrades, imports and migrations. Resolve the missing pin or document why no supported history depends on it.
2. Trace the authenticated caller and subject, signed actor, intended Party, verified origin and actor extension, command `UserId`, persisted envelope `UserId` and returned `StreamReadEvent.UserId`. Distinguish workload identity, represented Party, contributor and submission payload submitter. Identify any aliasing, omission, normalization or redaction at each step.
3. Supply paired Draft and auto-submitted examples for each supported mapping. Link the original Completed receipt and any sequence-free repair to the same tenant, domain, entry, command ID, event count, ordered sequences, event IDs, correlation and causation. Include per-event actor comparisons and payload equality evidence. Use stable pseudonyms and equality markers. Exclude credentials, personal data and comment text.
4. Certify which matching, absent, conflicting or mixed values are legitimate, impossible or corrupt, with inventory coverage and exception counts. For any legitimate alternative, specify the authoritative equivalence check and how to distinguish it from a foreign actor. Replay the certified cases before deciding whether to require exact equality or retain a documented compatibility rule.

Installed history and deployed runtime remain **NOT VERIFIED**. Keep 54/57 stories complete and 12 numbered findings open. Stories 3.6, 3.7 and 6.8 remain blocked in progress. Platform 4.14 staging and deployment stay independently on hold. All [launch gates](../../docs/launch-readiness.md) remain unchanged and launch remains **FAIL**.

## Review

Independent medium two-pass review passed with no findings. The reviewer checked the regression matrix, gateway mapping, receiver, readback and persistence fixtures, and independently confirmed the Git inventory. Historical certification remains outstanding.
