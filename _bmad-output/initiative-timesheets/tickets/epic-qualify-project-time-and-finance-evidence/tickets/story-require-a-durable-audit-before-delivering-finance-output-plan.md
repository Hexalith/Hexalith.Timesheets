---
title: "Require a durable audit before delivering finance output"
type: bugfix
ticket: 2
v6_key: "6-2-require-a-durable-audit-before-delivering-finance-output"
created: '2026-12-18'
status: done
baseline_revision: '45d3c0c38c859c3d84199fd29762b783f6717a4d'
route: oneshot
route_source: auto
risk: high
review: quick
review_source: pinned
lenses_ran: [quick]
review_loop_iteration: 0
context:
  - AGENTS.md
  - README.md
  - docs/boundary-decision-record.md
  - docs/launch-readiness.md
  - _bmad-output/initiative-timesheets/architecture/architecture.md
  - _bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md
---

# Story 6.2 — Verify custom finance receipts

<frozen-after-approval reason="human-owned intent">

## Intent

**Traces:** R12, R13

Finance operators need a receipt that identifies who requested the export and when it was generated. A custom recorder can currently echo invalid evidence or return a partial acknowledgement and still release the file. Withhold all rows and bytes in those cases. Preserve original custom acknowledgements, EventStore recovery of one matching receipt after lost acknowledgement, and side-effect-free preview.

</frozen-after-approval>

## Acceptance decision

The product owner accepted Story 6.2 on 2026-12-19 through `c455dc7`, including the [redacted-row follow-up](../../../plan-6-2-redacted-row-utf16.md). Rejection, uncertainty or a mismatch withholds every row and CSV byte. After a lost acknowledgement, a retry over retained actor state recovers one matching metadata-only receipt with the original timestamps. Malformed text that survives redaction cannot create or recover a receipt. Valid v1 output, supported legacy acknowledgements and side-effect-free preview remain compatible.

The [verification record](#verification) covers the six suites. The acceptance rerun passed the Debug source build, 36 export integration tests, 141 export server tests and the configuration-only AppHost checks. The actor fixture retains in-memory storage. [Installed finance qualification](../../../../../docs/launch-readiness.md#launch-scope-classification) still requires release gateway and requester authority, snapshot continuity and receipt recovery after a live restart. Launch remains **FAIL**.

## Implementation Notes

Preview and generation validate the authorized request before reading the ledger. Malformed attribution, filter text or snapshot evidence blocks delivery. Invalid attribution is omitted from the response. Custom recorders retain their own tenant naming rules.

- `ApprovedTimeExportReceipt.cs` and `ApprovedTimeExportService.cs` share validation with `EventStoreApprovedTimeExportAuditRecorder.cs`. Only the built-in recorder can recover previously committed timestamps when a retry clock runs behind. The retry still needs a valid request time.
- `ApprovedTimeExportIntegrationTests.Receipt.cs` checks that invalid attempts leave an empty or previously committed owner unchanged.
- `ApprovedTimeExportServiceTests.Evidence.cs` covers two supported legacy acknowledgements without a row digest. A recorder may pass through the scope or reconstruct it without the cursor. Both must retain a supplied checkpoint and snapshot time. The [finance export guide](../../../../../README.md#finance-export-policy-and-audit-recording) describes the compatibility rule.

## Plan Change Log

Review clarified that an original recorder can pass the current scope through its positional event constructor. A missing row digest alone cannot distinguish this supported acknowledgement from a partial response when the request ID is absent.

The December 18 decisions require control-free attribution without a new length limit and preserve any supplied snapshot time even for legacy acknowledgements.

## Review Triage Log

- High, patched. A requester ID with an unpaired surrogate could change during serialization. Validate requester and tenant text before recording. The new requester case reproduced delivery before the patch.
- Medium, patched. Reconstructing the original event while preserving its scope caused a valid legacy export to be withheld. The regression test accepts the unchanged scope and a reconstruction that retains snapshot time. It rejects a reconstruction that drops a supplied time. An explicit request ID still requires the row digest.

### Resumed Quick review

- Medium, patched (F7). The fallback erases a supplied snapshot time before comparison. Retain the time even when the recorder omits the cursor and row digest.
- High, patched (F1). The v1 identity serializes filter and snapshot strings without checking their UTF-16. A malformed identifier can change during serialization.
- Medium, patched (F6). The constructor and rune checks admit embedded control characters in attribution. Apply the recorded control-character decision.
- Medium, patched (F2). The default snapshot instant has a zero offset and passes the existing timestamp check.
- Medium, patched (F3). On recovery the recorder substitutes stored times before comparing the request. Reject absent request times independently of clock ordering.
- Medium, patched (F4). The shared evaluation can read the ledger and return a ready preview before checking attribution or request time.
- Medium, patched (F5, F12). A pre-record failure claims uncertain completion and returns invalid attribution through the shared audit metadata constructor.
- Medium, patched (F8–F11, F15–F18). The existing tests omit incomplete legacy scopes, invalid EventStore requests, the tenant grammar boundary and blocked metadata checks. Extend the service and actor tests.

### Quick review of the committed fixes

- High, [resolved on December 19](#redacted-row-utf-16). Two malformed correction reasons could match one receipt because JSON replaced both lone surrogates and the CSV omitted the reason.
- Medium, patched. The shared attribution check allowed an EventStore-ineligible tenant to reach the ledger. Preview and generation now check storage naming before ledger access for the built-in recorder only.
- Medium, patched. A supplied blank checkpoint could occupy the only event on an owner that generation cannot match. A direct invalid attempt now leaves the stream empty and a valid retry commits once.
- Medium, patched. Failed filter validation copied malformed text into the blocked scope and both audit filter references. Both responses now omit the malformed fields and preserve valid filters.
- Low, patched. Added the required XML summaries to the public receipt validation tests.

### Redacted row UTF-16

The [follow-up](../../../plan-6-2-redacted-row-utf16.md) reproduced one actor event for three exports with identical CSV and row digests. The reasons differed only in their final code unit, U+D800, U+DC00 or U+FFFD. Both new tests failed against the original service.

Generation validates the strings that reach the v1 JSON writer after comment redaction. Invalid text blocks both hashes and all recorder calls. Preview still avoids reading export lineage.

- `MalformedCorrectionReasonsCannotCreateOrRecoverTheSameReceipt` checks both malformed suffixes before and after a valid commit. The valid reason includes U+FFFD and a surrogate pair. Its row and CSV hashes match fixed values captured from the original v1 implementation. A valid retry reads the same actor stream without resubmitting and returns the exact reason and CSV.
- `GenerationChecksUtf16AfterRedactionAndBeforeCustomRecording` blocks the entire export for a malformed comment, lineage name, rejection reason or historical comment on page two. Malformed current and historical comments excluded by policy do not block delivery.

## Verification

On 2026-12-19 the .NET 11 Debug source build passed with zero warnings and errors. The six suites passed 3,658 tests with eight default skips and no failures. Architecture passed 95, Contracts 110, Integration 1,330, Projections 871, Server 1,176 and Works 76. All 64 AppHost configuration, model and construction probes passed. The separate performance-enabled run passed 36 export cases, six read journeys and one performance case.

The [thorough review](../../../plan-6-2-redacted-row-utf16.md#review-triage-log) strengthened test assertions and clarified the preview and historical receipt limitations. The rebuilt regressions, Server suite and all 43 focused cases passed after review. Python checks passed 52 tooling, 30 index and 273 fixture tests. The actor fixture retains in-memory state. Installed-host qualification remains open.

Run from a disposable repository copy under `run-with-temp` with `DOTNET_CLI_HOME="$TMPDIR/cli"` and the existing NuGet cache.

```bash
dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false
dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false
for suite in ArchitectureTests Contracts.Tests IntegrationTests Projections.Tests Server.Tests Works.Tests; do
    project="Hexalith.Timesheets.$suite"
    "tests/$project/bin/Debug/net11.0/$project"
done
python3 scripts/check_magic_link_apphost_guards.py --configuration-only
integration=tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests
TIMESHEETS_PERF=1 "$integration" -class 'Hexalith.Timesheets.IntegrationTests.ApprovedTimeExport*'
TIMESHEETS_PERF=1 "$integration" -class Hexalith.Timesheets.IntegrationTests.ReportExportDashboardQueryPerformanceLaneTests
TIMESHEETS_PERF=1 "$integration" -class Hexalith.Timesheets.IntegrationTests.ReportExportDashboardReadJourneyE2ETests
python3 -m unittest discover -s scripts/tests -v
python3 scripts/test_magic_link_index_selection.py -v
python3 -m unittest discover -s scripts -p test_isolated_magic_link_dapr.py -v
```

---

## Previous acceptance record

### Original intent and boundaries

The user selected the recommended fallback while the installed Platform handoff was unavailable.

Release each authorized approved-time export only after reading back its matching durable EventStore receipt. Recover a committed receipt after a lost acknowledgement or restart, including when an attempt has a later clock time. Preserve the existing deterministic CSV, supported filters, preview semantics and fail-closed delivery guard. This is the remaining local implementation of [Story 6.2](../../../archive-v6/epics.md#story-62-require-a-durable-audit-before-delivering-finance-output).

Use the existing server recorder extension point and the Timesheets EventStore domain receiver, workload gateway and authoritative stream read facilities. Scope idempotency to the request and tenant. Bind requester, original request and generation instants in UTC, correlation, normalized filters and output scope, freshness, row count, format/version and final CSV SHA-256. A receipt carries only audit metadata. Keep preview side-effect free. Existing callers and custom recorders must retain their supported contract. An unconfigured gateway or missing trust must withhold output.

### Code Map

- The service and recorder in `src/Hexalith.Timesheets.Server/Exports` already check the audit acknowledgement before delivery. The default recorder cannot acknowledge. Extend the contracts only as needed for a stable request identity and preserve existing caller signatures.
- `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs` demonstrates durable submission, status verification and stream readback. `MagicLinkDurableSubmissionService.cs` already implements workload retries and status handling.
- Integrate the command through `MagicLinkEventStoreDomainProcessor.cs`, `TimesheetsRouteCatalogDeclarations.cs`, the public discovery surfaces and `ServiceCollectionExtensions.cs`. Verify exact route counts and catalog consumers including the isolated fixture and package inventory. Preserve existing command policies and receiver authorization. Distinguish authenticated workload identity from the finance requester.
- The server and integration export suites cover authorization, uncertainty, metadata, cancellation and exact output. `MagicLinkEventStoreActorPersistenceTests.cs` shows how to exercise the real EventStore actor and inspect committed envelopes. Use the .NET 11 SDK from `../../../../../global.json`.

### Tasks & Acceptance

- [x] Implement idempotent EventStore submission, receipt readback and normal server registration. Demonstrate that the reader verifies the authoritative owner, persisted event identity and payload.
- [x] Given a successful export, compare the persisted metadata and hash against the returned file. Check that raw rows and comments are absent from persistence and that preview does not create a receipt.
- [x] Given an acknowledgement lost after commit, retry from a fresh service/receiver with the same stable request and verify one persisted receipt, its original timestamps and matching delivered bytes. Verify concurrent or repeated retries cannot append a second receipt. Reject a conflicting requester, scope or content under the same request. A malformed, unavailable or unverifiable readback returns zero rows and bytes. Honor caller cancellation.
- [x] Update affected route admission/inventory assertions and operational documentation. Run focused tests and the Debug source solution suites. Preserve existing committed dependency pointers and leave the five deployed magic-link entries open.

### Verification

The integration tests exercise competing first writes and lost acknowledgements through a real EventStore aggregate actor. They inspect the stored event and recreate the service provider, receiver, gateway, command-status store and actor over retained in-memory actor storage. The recovered CSV and redacted rows match the digests in the single receipt. A live host restart remains a deployment qualification item.

The warnings-as-errors Release package build passed. All six isolated NuGet consumers passed against the candidate packages. The package-mode finance, preview and receiver tests passed all 163 cases. The 270 fixture checks and the opt-in report/export/dashboard performance test also passed.

The Debug solution built with warnings as errors against the committed dependency revisions. Across all six source test suites, 2,956 tests passed, five were skipped and zero failed.

### Review triage

| Finding | Assessment and disposition |
| --- | --- |
| Receiver denial could occupy the request stream | High. EventStore persists domain rejection events. A refused finance command must complete with zero owner events so that an authorized retry can proceed. |
| Recovery could miss scope-specific export revocation | High. The initial receiver bound the project, work and contributor. Both new and recovered deliveries need that same authorization. |
| Gateway canonicalizes the storage tenant | Medium. Use the EventStore tenant contract for the stream and retain the domain tenant for policy and receipt comparisons. |
| Public record changes could alter old command identities | Medium. Pin the v1 derivation and test a known vector. |
| A different well-formed event ID can pass syntactic validation | The authoritative read supplies an opaque EventStore-issued event ID. The verifiable evidence is the sole owner event, its type, command lineage, requester and matching contents. Document this trust boundary. |
| Blocked output omitted the stable request ID | Medium. Return the supplied valid ID for reconciliation while withholding the rows and bytes. |
| The persisted request key had no bound | Medium. Enforce the same 256-character limit and control-character exclusions used for retry keys elsewhere in Timesheets. |
| Changed traversal page size can stop recovery | Low. The first receipt binds normalized filters. Document the requirement to retain the normalized page size and cover equivalent inputs. |
| The fixture did not distinguish tenant streams | Medium. Verify independent tenants sharing a request ID against separately addressed actor state. |
| Snapshot-only drift was untested | Medium. Change snapshot metadata while holding the CSV constant and verify the retry withholds delivery. |
| A second review independently identified scoped authorization on recovery | High. Cover revocation after a committed receipt through the normal export service. |
| A second review independently identified rejection-event persistence | High. Exercise a refusal followed by a legitimate first write and read the actor stream. |
| A null ledger query could fault before authorization | Medium. Validate after authorization and propagate cancellation. Cover generation and preview. |
| The event identifier is opaque | Low. The workload readback and command linkage establish attribution. An additional identity service would add no independent witness. |
| A single-page CSV can omit parts of the returned correction history | High. Bind the redacted row representation as well as the CSV in the receipt. |
| Receiver-side export revocation lacked a test | Medium. Exercise a correctly attributed request with denied scope and inspect the owner stream. |
| Independent requests could accidentally share one owner | Medium. Exercise two explicit request IDs and the correlation fallback against one tenant. |
| Equivalent filter representations lacked a recovery case | Medium. Check normalized period and page size on retry. |

### Review Findings

- [x] [Review][Patch] Recover an existing receipt when the retry host clock precedes the new request timestamp. Verify timestamp ordering for persisted receipts and new writes.
- [x] [Review][Patch] Accept a qualified empty EventStore owner for first write and isolate finance owners from unrelated receiver commands.
- [x] [Review][Patch] Propagate cancellation before early returns, and recheck the export grant after row reauthorization.
- [x] [Review][Patch] Validate lossless request IDs and preserve legacy custom acknowledgements for calls that omit a request ID.
- [x] [Review][Patch] Verify request and receipt JSON fields, cursor-only and as-of-only drift, and update the default recorder documentation.
- [x] [Review][Defer] Verify requester attribution and receipt recovery through the installed gateway and receiver. The local actor test substitutes the workload transport. Installed-host qualification is tracked in [launch readiness](../../../../../docs/launch-readiness.md).
- [x] [Review][Defer] Carry the existing ledger scope and traversal issues into Story 6.3. The [finance export deferrals](../../../../implementation-artifacts/spec-finance-export-local-deferrals.md) track effective superseded scope and the distinction between empty and withheld pages.

The review build passed with warnings as errors on both the refreshed references and the committed dependency revisions. The six .NET suites on the refreshed references reported 2,970 passed, five skipped and zero failed. All 133 focused finance cases passed against the committed revisions. All 273 Python Dapr fixture checks passed when run on their own after the .NET suites exited. The earlier concurrent fixture run encountered `/proc` process-inspection permission errors.

#### Rejected

- Explicit IDs and fallback correlations share the tenant-scoped identity namespace. The supported retry preserves its original identity form. The existing owner derivation preserves receipts and refuses reuse across forms.
- The row digest is stable for the current v1 contract. The README now requires preserving the v1 digest input when changing DTOs or serialization.
- The recorder extension continues to accept the original exact-event acknowledgement. Only the built-in recorder attests the original timestamps of a recovered EventStore receipt.
- A separate per-row finance grant would change the existing authorization contract. Export authorizes the requested scope and projection reads authorize each returned current and historical scope.

### Migrated story contract

- v7 acceptance status — done after product-owner acceptance on 2026-12-19
- Verify — Inject rejection or lost acknowledgement before delivery. Verify no output until a matching durable receipt exists and retries do not duplicate it.
- Epic requirements — R12, R13
- Tracking — [unchanged v6 sprint tracker](../../../archive-v6/sprint-status.yaml)

As a finance operator, I want each delivered CSV to match a durable receipt identifying its requester, scope and contents.

**Acceptance criteria**

- On a recorder rejection, timeout or uncertain commit, the result reports no generated export and exposes neither CSV bytes nor rows. The default service also fails closed if durable recording is unavailable.
- Use a stable request identity and verify a matching EventStore audit before releasing output. Match the requester, tenant, filters, row count, format version and SHA-256 of the delivered bytes against the stored receipt. Check its UTC request and generation times, correlation and freshness. Inspect the persisted receipt to verify that it contains only audit metadata and excludes comments and row bodies.
- Inject a lost acknowledgement after commit and retry, including after restart. Exactly one matching audit exists. Reusing an identity for different scope or content cannot release an unaudited file.

### Original build metadata

~~~yaml
title: 'Recover one durable receipt for each finance export'
type: 'feature'
created: '2026-11-23'
status: 'done'
route: 'dispatch'
review_loop_iteration: 0
baseline_commit: '124dc5b5241163b30ad6ad45a029f7d96e05cdb4'
context:
  - '{project-root}/AGENTS.md'
  - '{project-root}/_bmad-output/implementation-artifacts/epic-6-context.md'
~~~

## Code Review

### 2026-12-18

**Code review complete.** All 20 patches verified, 13 findings rejected and no decisions or deferrals outstanding. *(2 decisions resolved: `F6` → `patch` Option 2; `F7` → `patch` Option 2.)*

- [x] [Review][Patch] (`F6`, medium, `blind-hunter+edge-case-hunter`, decision → Option 2) Reject `char.IsControl` on `Requester.PartyId`, `Tenant.TenantId`, and `CorrelationId` in `HasValidAttribution` without adding a new length cap [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportReceipt.cs:49-53]
- [x] [Review][Patch] (`F7`, medium, `blind-hunter`, decision → Option 2) Require `LedgerAsOfUtc` whenever `scope.LedgerAsOfUtc` is non-null in the legacy fallback (allow omitting only `OutputRowsHashSha256` and `LedgerCursor` when `RequestId` is `null`), update the `(false, false)` test to a negative case, and update `README.md` [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportService.cs:159-171]
- [x] [Review][Patch] (`F1`, high, `blind-hunter`) Unpaired-surrogate validation omits six remaining receipt string fields (`Filters.Project/Work/Contributor/ActivityTypeId`, `OutputScope.LedgerCheckpoint/LedgerCursor`, plus `Filters.TenantLocalPeriodKey` in direct `IsValid`) [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportReceipt.cs:49-53]
- [x] [Review][Patch] (`F2`, medium, `blind-hunter+edge-case-hunter`) `HasValidTimestamps` permits non-null `OutputScope.LedgerAsOfUtc == default(DateTimeOffset)` [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportReceipt.cs:56-59]
- [x] [Review][Patch] (`F3`, medium, `blind-hunter+edge-case-hunter+intent-alignment`) `canRecover` bypasses `HasValidAttribution` and `RequestedAtUtc != default`, not only lagging-clock ordering (and EventStore `default` `requestedAtUtc` is untested) [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportService.cs:120-126]
- [x] [Review][Patch] (`F4`, medium, `blind-hunter+edge-case-hunter+intent-alignment`) Attribution and `default` request-time validation runs after protected reads and drifts from `PreviewAsync` [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportService.cs:121-126]
- [x] [Review][Patch] (`F5`, medium, `blind-hunter`) Pre-record blocking returns an uncertain-completion message before calling the recorder [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportService.cs:122-126]
- [x] [Review][Patch] (`F8`, medium, `verification-gap+blind-hunter`) Verification gap: legacy acknowledgement retaining `LedgerCursor` without `LedgerAsOfUtc` is untested [tests/Hexalith.Timesheets.Server.Tests/ApprovedTimeExportServiceTests.Evidence.cs:329-393]
- [x] [Review][Patch] (`F9`, medium, `verification-gap+blind-hunter+intent-alignment`) Verification gap: EventStore recorder path lacks coverage for missing and unpaired-surrogate `Requester` [tests/Hexalith.Timesheets.IntegrationTests/ApprovedTimeExportIntegrationTests.Receipt.cs:1]
- [x] [Review][Patch] (`F10`, medium, `verification-gap+blind-hunter`) Verification gap: custom-recorder acceptance of well-formed non-EventStore tenant IDs is untested [tests/Hexalith.Timesheets.Server.Tests/ApprovedTimeExportServiceTests.Evidence.cs:300-327]
- [x] [Review][Patch] (`F11`, medium, `verification-gap+blind-hunter`) Verification gap: non-UTC `RequestedAtUtc` offset on acknowledged receipts is untested in `HasValidTimestamps` [tests/Hexalith.Timesheets.Server.Tests/ApprovedTimeExportServiceTests.Evidence.cs:329-393]
- [x] [Review][Patch] (`F12`, low, `blind-hunter+edge-case-hunter`) `Blocked` echoes `Actor`, `Tenant`, and `CorrelationId` verbatim without scrubbing invalid values [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportService.cs:212-216]
- [x] [Review][Patch] (`F13`, low, `blind-hunter`) `TryGetOwnerTenant` leaves `storageTenant` populated when `HasValidAttribution` returns `false` [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportReceipt.cs:61-63]
- [x] [Review][Patch] (`F14`, low, `blind-hunter`) Incomplete XML summaries on `HasValidAttribution` and `HasValidTimestamps` (missing fields and `<param>`/`<returns>`) [src/Hexalith.Timesheets.Server/Exports/ApprovedTimeExportReceipt.cs:48-55]
- [x] [Review][Patch] (`F15`, low, `blind-hunter`) Missing other negative cases inside the `OutputRowsHashSha256 is null` legacy branch and missing `OutputScope = null!` case [tests/Hexalith.Timesheets.Server.Tests/ApprovedTimeExportServiceTests.Evidence.cs:329-393]
- [x] [Review][Patch] (`F16`, low, `blind-hunter+intent-alignment`) `InvalidAuditEvidenceNeverReachesCustomRecorder` omits invalid-tenant end-to-end case, `""`/`null!` `CorrelationId`, trailing surrogate `\uDC00`, and `reader` assertion [tests/Hexalith.Timesheets.Server.Tests/ApprovedTimeExportServiceTests.Evidence.cs:300-327]
- [x] [Review][Patch] (`F17`, low, `blind-hunter`) `LegacyCustomRecorderCanAcknowledgeAnExportWithoutNewReceiptFields` omits assertions on `Export.Scope.LedgerAsOfUtc` and `Export.Audit.OutputScope.LedgerCheckpoint` [tests/Hexalith.Timesheets.Server.Tests/ApprovedTimeExportServiceTests.Evidence.cs:442-447]
- [x] [Review][Patch] (`F18`, low, `blind-hunter+intent-alignment`) `AssertNoDelivery` omits `AuditResult`, `OutputRowsHashSha256`, `GeneratedAtUtc`, and `ReadinessDetail` checks [tests/Hexalith.Timesheets.Server.Tests/ApprovedTimeExportServiceTests.Evidence.cs:552-562]
- [x] [Review][Patch] (`F19`, low, `blind-hunter`) Custom-recorder documentation omits enforced validation and legacy rules [README.md:219-222]
- [x] [Review][Patch] (`F20`, low, `blind-hunter+intent-alignment`) Story plan document mismatches ("both legacy formats" vs three variants, duplicate `# ` heading / `<frozen-after-approval>` blocks, `context` list) and incomplete post-patch verification record (omits exact commands and remaining suites) [_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-require-a-durable-audit-before-delivering-finance-output-plan.md:1-70]

#### Rejected

- `R1` (`medium`, `blind-hunter`) — Require explicit legacy opt-in when `RequestId` is null: rejected because removing implicit legacy fallback would break unmodified original custom recorders and edit the frozen intent ("Preserve original custom acknowledgements"); tracked as an accepted residual trade-off (`F19` documents supplying `RequestId`).
- `R3` (`low`, `blind-hunter`) — Original 4-parameter `1a4ad11` scope recorders omitting `LedgerCheckpoint` are rejected when a checkpoint is present: intentional since `124dc5b` for snapshot binding; doc omission is tracked in `F19`.
- `R9` (`false`, `blind-hunter`) — `IsWellFormed` returns `true` for `null`: `IsWellFormed(string)` is `private static` non-nullable and unreachable with `null` because callers guard `!string.IsNullOrWhiteSpace` or read getter-only `PartyId`/`TenantId` validated by `ThrowIfNullOrWhiteSpace`.
- `R31` (`medium`, `edge-case-hunter`) — Commit claim vs releasing output without row digest when `RequestId` and `OutputRowsHashSha256` are null: same root cause as `R1`; rejected because fixing it in code for unmodified legacy recorders conflicts with the frozen intent.
- `R36` (`low`, `intent-alignment`) — Consumer HTTP export route absent and installed-host qualification open: outside `dbc64da`'s frozen intent (and the `2026-11-23` fallback acceptance); tracked separately in `docs/launch-readiness.md` (lines 118, 122).
- `R37` (`false`, `intent-alignment`) — Ticket 6.2 fault-injection (rejection/lost-ack/retry) untouched by diff: already covered in pre-existing `ApprovedTimeExportIntegrationTests.Receipt.cs` over in-memory actor storage; the missing EventStore test for `dbc64da`'s `Requester` check is tracked in `F9`.
- `R40` (`false`, `intent-alignment`) — Custom-recorder durability and deduplication unenforced in code: inherent to the required `IApprovedTimeExportAuditRecorder` extension point; the default kernel recorder enforces single-event EventStore persistence.
- `R41` (`medium`, `intent-alignment`) — Partial acknowledgements still accepted when `RequestId` and `OutputRowsHashSha256` are omitted: same root cause as `R1` and `R31`; `LedgerAsOfUtc` omission is retained separately in `F7` and the missing test in `F8`.
- `R42` (`false`, `intent-alignment`) — `Export.Scope` retains full scope while `Export.Audit.OutputScope` carries legacy subset: intentional and asserted by `ApprovedTimeExportServiceTests.Evidence.cs:444-447` so `Export.Audit` reports only what was actually attested.
- `R43` (`false`, `intent-alignment`) — Tenant-grammar split between custom and EventStore recorders: intentional per plan (`L36`); missing test is tracked in `F10` and doc omission in `F19`.
- `R44` (`false`, `intent-alignment`) — Concrete-type `canRecover` excludes wrappers around `EventStoreApprovedTimeExportAuditRecorder`: intentional security boundary (`ApprovedTimeExportService.cs:147`, plan `L38`, `L133`) preventing untrusted recorders from attesting recovered timestamps.
- `R47` (`low`, `intent-alignment`) — Added `cancellationToken.ThrowIfCancellationRequested()` at line 119 untested: defensive checkpoint between synchronous in-memory steps; testing deterministically would require artificial hooks.
- `R49` (`false`, `intent-alignment`) — `DomainResult.NoOp()` on `finance-export-<ULID>` instead of rejection event and untouched R12/R13 clauses: mandated by `AGENTS.md` to keep the single-event stream empty for retries; other R12/R13 clauses belong to other stories.
