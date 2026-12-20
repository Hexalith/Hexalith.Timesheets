---
title: 'Reject duplicate and incomplete direct-command JSON'
type: bugfix
ticket: 3
created: '2026-12-19'
status: built
baseline_revision: 'dc3ab59a38560ee27b13246d552cda0a717ea043'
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

Five direct command handlers accept duplicate JSON keys or supply defaults for missing constructor arguments. An omitted receipt flag can silently become false. Require the existing strict confirmation settings for issue, use, transition, recording and finance export. Preserve the refusal and successful event contracts for each owner.

- **BUG-01:** IF a direct command JSON payload contains duplicate properties, THEN the magic-link domain processor shall reject deserialization.
- **BUG-02:** IF a direct command JSON payload omits a required constructor parameter, THEN the magic-link domain processor shall reject deserialization.
- **BUG-03:** WHEN deserialization fails for Issue, Use, Record, or Transition commands, the domain processor shall return only the existing rejection marker.
- **BUG-04:** WHEN deserialization fails for CommitApprovedTimeExport, the domain processor shall return a no-op without rejection events.
- **BUG-05:** WHEN deserialization fails for any direct command, the domain processor shall perform zero state or catalog reads.
- **BUG-06:** WHEN deserialization fails for any direct command, the domain processor shall perform zero authorization calls.
- **BUG-07:** WHEN a caller sends valid strict JSON including explicit null optional fields, the domain processor shall preserve existing command outcomes.
- **BUG-08 — Regression tests:** WHEN the test suite runs, new regression tests shall fail before the fix.
- **BUG-09 — Regression pass:** WHEN the fix is applied, new regression tests shall pass across every affected case.
- **BUG-10 — No-change proof:** IF the reproduction already passes on current source, THEN the implementer shall record reproducible proof in Notes (superseding BUG-01–BUG-09).

</frozen-after-approval>

## Implementation Notes

The oneshot route fits five changes to serializer calls and focused tests using existing command fixtures. Risk is medium because a rejected valid receipt would block finance output and a rejection event could occupy a first-write-only stream. The baseline also includes the approved ticket 2 regression test extensions in the working tree. Preserve them and the early timestamp guards.

- In `tests/Hexalith.Timesheets.Server.Tests/MagicLinkEventStoreDomainProcessorTests.cs`, shared the timestamp tests’ counters with the JSON cases. A valid finance control reaches the write path. Both invalid scope variants run on an empty owner and on an unreadable JSON element to detect any attempt to load state.
- All ten new cases failed against the unchanged processor. Duplicates reached successful issue, confirm and record outcomes. Missing adjustment also allowed confirmation. The other malformed ordinary commands replayed owner history. Both malformed receipts bypassed the no-op requirement.
- In `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs`, removed the unused permissive options and applied the existing strict options at all five payload reads. Kept sender serialization, receipt rehydration, exception handling and refusal contracts unchanged. All 143 processor cases and all 31 approved export integration cases passed.

- Debug source restore and warning-as-error build passed. The six test executables reported 3,915 passed, zero failed and eight default skips for infrastructure, live Dapr and performance. The integration suite logged in-process projection retries and exited successfully. All 64 compiled AppHost checks passed. This evidence is local only.

- The quick review identified duplicate keys within unmapped objects. All five additional cases failed with typed options alone. The shared `DeserializeCommand<T>` now checks the entire document before binding each of the five commands and rejects a null root before replay. A distinct, well-formed extra field still permits receipt creation. All 148 processor cases and all 31 receipt integration cases passed.

- The final Debug build completed with zero warnings and errors. After the review fix, all six suites passed with 3,920 successful tests and the same eight skips. All 64 compiled AppHost checks passed again.

## Plan Change Log

## Review Triage Log

Quick review found one medium issue, patched locally. No high, low, false or uncertain findings and no deferrals.

- **Medium, patched** [src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:664] Typed deserialization skipped duplicate keys inside an unknown object, allowing malformed commands to reach owner replay or produce events. Document validation now catches these keys while retaining the existing strict constructor checks and stream-specific refusals.

## Verification

- Use a private `run-with-temp` copy. Run `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` then `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`.
- Run `tests/Hexalith.Timesheets.Server.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Server.Tests -class Hexalith.Timesheets.Server.Tests.MagicLinkEventStoreDomainProcessorTests` before and after the fix. Exercise duplicates and required omissions on all five commands. Confirm zero replay, catalog reads and authorization, the sole rejection marker on ordinary refusals and zero events on receipt refusals. Preserve explicit nulls on confirmation and system expiry.
- Run `tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests -class Hexalith.Timesheets.IntegrationTests.ApprovedTimeExportIntegrationTests`. Run each of the six Debug executables and `python3 scripts/check_magic_link_apphost_guards.py --configuration-only`. Expect zero failures. No live deployment or launch verdict change.

## Code Review

### 2026-12-20

**Code review complete.** 0 decision-needed, 5 patch, 0 defer, 3 rejected.

**All five review patches applied.** The finance processor now returns an eventless `DomainResult.NoOp()` when a property name contains an unpaired Unicode surrogate (BUG-04). The command parser translates the decoding exception during duplicate detection. Owner-state access remains outside that catch.

All five commands reject duplicates in mapped and unmapped objects, case variants of mapped names, missing constructor arguments, malformed property names and JSON null roots before replay, catalog access or authorization (BUG-01–06). Additional disposable probes covered escaped duplicates inside arrays. Explicit null adjustment and actor values retained the existing confirmation and system expiry outcomes (BUG-07).

Of the 30 malformed-command cases, 27 failed against `dc3ab59`. Three controls preserved the existing early refusal of null roots for Issue, Use and Transition. Before the final patch, only the finance `invalid-name` case failed with `InvalidOperationException` on .NET 11.0.1. Afterward all 163 processor cases and all 31 approved export integration cases passed, including first-write and retry checks (BUG-08–09). BUG-10 does not apply.

**Ticket 3 is ready to mark done.** The Debug source build passed with zero warnings and errors. The six test executables reported 3,935 passed, eight default skips and zero failures. The integration suite passed after logging in-process projection retries. All 64 compiled AppHost configuration checks passed. This verification covers local behavior only. The launch verdict is unchanged.

- [x] [Review][Patch] **Medium** Translate property-name decoding failures during command parsing and cover the finance refusal with the `invalid-name` case. [src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:672]
- [x] [Review][Patch] **Medium** Cover a JSON `null` root for all five commands with early-refusal assertions. [tests/Hexalith.Timesheets.Server.Tests/MagicLinkEventStoreDomainProcessorTests.cs:1026] [tests/Hexalith.Timesheets.Server.Tests/MagicLinkEventStoreDomainProcessorTests.cs:1078]
- [x] [Review][Patch] **Low** Check the typed duplicate guard using `TenantId` and `tenantId` in the same nested object. [tests/Hexalith.Timesheets.Server.Tests/MagicLinkEventStoreDomainProcessorTests.cs:1151]
- [x] [Review][Patch] **Low** Assert zero gateway, catalog and system authorization calls alongside the export guard and owner checks. [tests/Hexalith.Timesheets.Server.Tests/MagicLinkEventStoreDomainProcessorTests.cs:1137]
- [x] [Review][Patch] **Low** Correct the two ticket 2 timestamp references and include the test and helper names. [_bmad-output/backlog/bug-magic-link-direct-commands-accept-default-timestamps-plan.md:79-80]

#### Rejected

- **False** (R4, blind-hunter). Existing finance integration tests verify persisted receipt data and message identity beyond the event-type assertion in the positive control.
- **Low** (R5, blind-hunter). The fixture matches a single serialized scope flag and asserts its presence. A more complex mutation helper would only guard against a future property reorder.
- **False** (R9, intent-alignment). Processor fixtures use the production web format. Existing actor and submission tests separately cover successful and refused outcomes.
