---
ticket: 9
status: done
review: quick
review_source: pinned
lenses_ran: [quick]
type: "refactor"
title: "Reduce repeated ledger folds while preserving evidence"
v6_key: "6-9-reduce-repeated-ledger-folds-while-preserving-evidence"
baseline_revision: "5538628b97d2dc311d787f4bba6bd2524f21f91a"
context:
  - AGENTS.md
  - references/Hexalith.AI.Tools/hexalith-llm-instructions.md
  - references/Hexalith.AI.Tools/hexalith-state-instructions.md
  - docs/performance-evidence.md
---

# Story 6.9 — Reduce repeated ledger folds while preserving evidence

<frozen-after-approval reason="human-owned intent">

## Intent

The Approved-Time Ledger supplied-history projection scans and normalizes the tenant history again for each entry it encounters. Normalize once per page request, then apply the existing lifecycle fold to each owner’s canonical events.

## Boundaries & Constraints

- Preserve checkpoint and tenant checks, owner-local sequence semantics, deterministic duplicate selection and replay, and existing lifecycle validation. A query filter cannot hide a bad lifecycle in the supplied history.
- Preserve row identity, current values, original values, superseded lineage, comment policy, filters, sorting, cursors, freshness, and finance CSV bytes.
- Measure only the supplied-history page fold. The SDK ledger generation and production query reader have a separate storage path. Consider new materialization only if the agreed budget is missed.
- Proceed with the local comparison at 60, 240 and 960 entries. Representative qualification stays open for the reporting owner to set the entry count and both budgets.

## I/O & Edge-Case Matrix

| Scenario | Input | Expected behavior |
|---|---|---|
| Replay | Interleaved owners, equal local sequences across owners, wrapped events, identical duplicates, approved correction | Stable replay with one canonical delivery per owner and sequence. Retain current and superseded evidence and exact CSV bytes. |
| Invalid input | Contradictory same-owner sequence, illegal lifecycle, wrong checkpoint tenant, or foreign retained envelope or payload in a history with ledger candidates | Fail closed even when the query would exclude that owner. |
| No ledger events | Empty or terminal-only history | Preserve the existing empty ledger behavior after normalization. |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Projections/ApprovedTimeLedger/ApprovedTimeLedgerProjection.cs` uses `CandidateIds` and projects each candidate from the entire supplied history. `OperationalReports/ActualTimeReportProjection.cs` also uses this entry point.
- `src/Hexalith.Timesheets.Projections/TimeEntries/TimeEntryStoredEventNormalizer.cs` unwraps payloads, stably sorts by sequence, and deduplicates by owner and sequence, including magic-link terminal events.
- `src/Hexalith.Timesheets.Projections/TimeEntries/TimeEntryEvidenceProjection.cs` owns lifecycle validation, payload tenant checks and event lineage. Its public entry point also serves other projection callers.
- `tests/Hexalith.Timesheets.IntegrationTests/FrozenLedgerTestReader.cs` feeds the supplied-history fold through the finance path. The existing CSV-writer golden uses prebuilt rows.

## Tasks & Acceptance

- [x] `tests/Hexalith.Timesheets.IntegrationTests/ApprovedTimeExportIntegrationTests.cs` and `Exports/Golden/` — Freeze row evidence and exact UTF-8 CSV from the pre-change Project/Work correction journey. Compare replay and paged export to these expectations.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/ApprovedTimeLedgerFoldPerformanceLaneTests.cs` — Add an opt-in synchronous lane using the record/submit/approve fixture pattern in `ReportExportDashboardQueryPerformanceLaneTests.cs`. Run it against the baseline before editing the fold.
- [x] `ApprovedTimeLedgerProjection.cs` and `TimeEntryEvidenceProjection.cs` — Group the normalized lifecycle events by owner in canonical order and share the bulk evidence fold. Validate retained envelopes and payloads across the whole history before producing rows. Keep the public single-owner input checks and normalization intact.
- [x] `tests/Hexalith.Timesheets.Projections.Tests/ApprovedTimeLedgerProjectionTests.cs` — Pin contradiction, lifecycle, and tenant guards across interleaved streams, including terminal evidence and owners excluded by filters.
- [x] `docs/performance-evidence.md` — Record before and after revisions, build/runtime/load, median elapsed and median calling-thread allocation, and the reporting owner’s qualification status.
- [x] `docs/performance-evidence.md` — Repeat the matched comparison and golden check. At 960 entries, check the revised medians against 5 ms and 4,000,000 calling-thread bytes per 50-row page.

Given the same Debug/source build graph and one synchronous 50-row request, when each variant is warmed and measured five times at 60, 240, and 960 entries with three lifecycle events per entry, then the results report both medians and verify that each call returns the expected page.

Given the approved representative workload and budgets, when the same comparison is run at that volume, then report the result against both limits and revisit materialization only on a miss.

## Implementation Notes

- Pre-change AppHost inspection completed using Aspire CLI 17.0.0 in isolated mode. Aspire reported the Timesheets resource healthy and the EventStore resources finished. The session was stopped before the local builds.
- The matrix is covered by the Project/Work correction golden integration test and the ledger tests for mismatched checkpoints, invalid interleaved histories, stable retained duplicates, and empty or terminal-only history. These passed before and after the change.
- The revised Debug/source build completed with no warnings or errors. The focused lanes passed 98 projection tests, 34 finance and ledger integration tests, and all three performance cases. The [measurement record](../../../../../docs/performance-evidence.md#story-69--approved-time-ledger-supplied-history-page) includes the fixture, configuration, results, and pending reporting-owner qualification.
- Review restored whole-history envelope validation before payload tenant checks. Added regression tests for the compound tenant fault, an orphaned Work lifecycle, contradictory terminal-only delivery, and wrapped magic-link adjustment and confirmation.
- The final Debug/source solution build passed with zero warnings and errors. The final focused runs passed 130 projection tests and 103 integration tests. Architecture, Contracts, Server, and Works passed 95, 109, 1,080, and 76 tests respectively. All three benchmark cases passed for each variant in the paired run at one-minute load averages of 17.02 to 15.90.
- The unfiltered Integration run was stopped at the review-fix handoff after more than 16 minutes without a summary. The unfiltered Projections executable reported `MagicLinkV6MigrationTests.ExplicitMigrationPreservesAmbiguityAndEveryTenantAcrossRepeatedSourceScans` failing its retired-shard cleanup assertion and was stopped later. The same method passed in isolation on both the revised and baseline builds.

## Spec Change Log

- 2026-12-07 — The reporting owner approved 960 time entries, a maximum median of 5 ms per 50-row page, and a maximum median of 4,000,000 calling-thread bytes per page. This resolves the pending input in the frozen intent. It does not expand qualification to the production reader.

## Review Triage Log

| Layer | Finding | Verdict | Route and evidence |
|---|---|---|---|
| Blind | Terminal-only contradiction lacks a test | medium | Patch. The mixed contradiction and benign terminal-only tests allow an early return that bypasses normalization. |
| Blind | A filtered owner without a recording lacks a test | medium | Patch. The current invalid lifecycle fixture discovers the owner from a recording, so skipping orphan owners would pass it. |
| Blind | Wrapped adjustment and confirmation lack a grouped ledger exercise | medium | Patch. The single-owner evidence tests bypass the new grouping and the export golden contains other lifecycle events. |
| Blind | Baseline benchmark instructions omit harness setup | medium | Patch. The new test class is absent at the named baseline revision. |
| Blind | Host contention makes individual sample comparisons uncertain | low | Reject. Both runs report matching configuration, high host load and five warmed samples. A controlled, paired run belongs with representative qualification. |
| Blind | The measurement only runs the fixed entry counts | low | Reject for this run. The approved local workload fixes the three sizes. The reporting-owner follow-up can set its eventual fixture once the volume is known. |
| Blind | General run instructions use obsolete SDK paths | medium | Patch. The documented paths differ from the SDK-pinned build output for the same executable. |
| Blind | Spec and sprint status differ during review | false | Reject. The spec tracks local workflow progression. Sprint status remains in progress for outstanding representative qualification. |
| Edge case | Payload validation can preempt the delivery tenant guard | medium | Patch. An earlier null payload tenant and later foreign envelope change the failure type in the grouped path. |
| Verification gap | Wrapped magic-link lifecycle is absent from grouped ledger coverage | medium | Patch. Cover the effective adjusted duration and both lineage entries directly. |
| Verification gap | Contradictory terminal-only input is absent from normalization coverage | medium | Patch. Pin the conflicting owner/sequence behavior when there are no ledger candidates. |
| Verification gap | The performance lane lacks an approved workload and budget gate | medium | Defer. The reporting owner must supply tenant volume and both limits before an acceptance check can enforce them. |
| Quick | Foreign terminal-only history now fails instead of producing an empty ledger | low | Defer the historical matrix reconciliation. Story 6.7 hardening at `dfe0b3f876cbccc24477e26ba2fdaa06010f29d0` deliberately made this input fail closed and added explicit coverage. Do not loosen cross-tenant validation during a benchmark qualification. |
| Quick | A clean archive lacks the pinned submodule sources | medium | Patch. The matched Debug/source graph imports Builds and references sibling projects. Document how to populate both disposable trees from the exact root gitlinks. |
| Quick | The NFR10/NFR11 waiver points at the removed proposal path | low | Correct the same moved approval link in the performance record and launch performance row without changing the waiver. |
| Quick | The previous unfiltered Integration and Projections runs did not establish broad verification | medium | Verified against the later completed six-suite run on the same source. The original interrupted results remain historical. |

## Verification

- Run the Projections ledger and evidence tests and the Integration finance export tests against the revised Debug/source graph.
- Run the same filtered ledger fold executable with `TIMESHEETS_PERF=1` before and after. Verify the golden test passes on both variants.
- Broad verification used `run-with-temp tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests` (interrupted without a summary) and `run-with-temp tests/Hexalith.Timesheets.Projections.Tests/bin/Debug/net11.0/Hexalith.Timesheets.Projections.Tests` (one retired-shard cleanup assertion failed before termination, exit 143). The focused check with `-method Hexalith.Timesheets.Projections.Tests.MagicLinkV6MigrationTests.ExplicitMigrationPreservesAmbiguityAndEveryTenantAcrossRepeatedSourceScans` passed on both variants.
- Representative qualification: both variants built without warnings or errors and passed all three benchmark cases and the golden correction test. The revised 960-entry page passed both approved budgets at 3.2278 ms and 3,236,544 bytes. The revised build also passed 29 focused finance and ledger integration tests and 114 projection tests. The [paired-run record](../../../../../docs/performance-evidence.md#representative-workload-and-budgets) documents the control files, load, commands, and restore workaround.
- The revised source also built as a full Debug/source solution without warnings or errors, and its compiled AppHost configuration probes passed. Fresh unfiltered Architecture, Contracts, Server, and Works suites passed. The archive's first Architecture pass lacked a Git index, so the suite was rerun against the unchanged workspace index and passed 95/95. The final [six-suite record on the same compiled source](../../../plan-6-10-period-recovery-post-hardening.md#verification) reports 3,622 passed and eight opt-in skips, with no failures. This follow-up changed only documentation, so the duplicate Projections run was stopped before the duplicate Integration run began.

## Migrated story contract

- v7 acceptance status — done after product-owner sign-off on 2026-12-17
- Verify — Compare golden rows and CSV bytes and repeat warmed 60, 240 and 960-entry performance measurements. Evaluate a representative size against an agreed owner budget.
- Epic requirements — R11, R12
- Tracking — [unchanged v6 sprint tracker](../../../archive-v6/sprint-status.yaml)

As a reporting operator, I want a ledger page to avoid repeatedly processing unrelated entries’ histories.

**Acceptance criteria**

- Normalize the supplied history once and fold canonical events by owner. Preserve tenant checks, invalid sequence handling, duplicates, replay ordering, effective rows and superseded correction lineage. Compare rows and exported CSV bytes with golden cases.
- Run the 60, 240 and 960 entry series with three lifecycle events per entry, a 50-row page and five warmed measurements per size. Record configuration, median elapsed time and calling-thread allocations before and after under comparable load.
- Agree a representative tenant size and budget with the reporting owner and evaluate it. Consider materialization only if the measured fold still misses that budget.

## Acceptance decision

- 2026-12-17 — The product owner approved closure of the supplied-history ledger fold. The December 7 paired run covered 60, 240 and 960 entries. Both builds matched the golden effective and superseded ledger rows, correction lineage and exact UTF-8 CSV bytes. At 960 entries, the revised 50-row page met both limits at 3.2278 ms and 3,236,544 calling-thread bytes. [Paired qualification](../../../../../docs/performance-evidence.md#representative-workload-and-budgets)
- The historical matrix wording remains deferred. Valid same-tenant terminal-only history returns an empty page, and the tested Story 6.7 guard rejects foreign terminal-only envelopes and payloads. [Deferred note](../../../deferred-work.md#deferred-from-story-69-qualification-review-2026-12-08)
- Launch remains **FAIL** while Stories 3.6, 3.7 and 6.8 await deployed acceptance. [Launch readiness](../../../../../docs/launch-readiness.md#release-gate-decision-table)

## Original build metadata

~~~yaml
title: '6.9 Reduce repeated ledger folds while preserving evidence'
type: 'refactor'
created: '2026-11-29'
status: 'done'
route: 'dispatch'
review_loop_iteration: 0
baseline_commit: '5538628b97d2dc311d787f4bba6bd2524f21f91a'
context:
  - '{project-root}/AGENTS.md'
  - '{project-root}/references/Hexalith.AI.Tools/hexalith-llm-instructions.md'
  - '{project-root}/references/Hexalith.AI.Tools/hexalith-state-instructions.md'
~~~
