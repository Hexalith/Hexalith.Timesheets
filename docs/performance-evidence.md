# Performance Evidence Lane

Launch-relevant targets:

- Common command acknowledgements (NFR10): `500 ms p95` in a warmed local service.
- Common Project and Work actual-time report queries over tenant/project/period filters (NFR11): `2s p95`.

Verdict vocabulary used below: **pass / concern / fail / waived**.

## Current Evidence Scope — 2026-10-20

The NFR10 and NFR11 measurements below are historical in-process results on the SDKs, runtimes, and fixtures listed with each run. The default release run leaves `TIMESHEETS_PERF` unset and skips the opt-in lanes. The static EventStore-backed wire-path placeholder remains skipped. The earlier AppHost graph last demonstrated local persisted magic-link correctness on 2026-10-18. Latency qualification for the current graph and deployed topology remains open.

Wire-path waiver approval: the approved [2026-09-12 course correction](../_bmad-output/initiative-timesheets/sprint-change-proposal-2026-09-12/sprint-change-proposal-2026-09-12.md#3-recommended-approach) §3 carries forward the existing performance waiver from Stories 1.11/4.10 and the approved 2026-06-20 readiness repair. Owners: Stories 1.11 and 4.10, aggregated by the release owner. Risk: in-process timings exclude persistence, Dapr transport, state store, and deployed contention. Revisit condition: realistic persisted runtime fixtures support NFR10/NFR11 measurements. Local correctness proof does not close this waiver. The overall launch verdict stays **FAIL** for unfinished deployed acceptance; see [launch readiness](launch-readiness.md).

## Story 6.9 — Approved-Time Ledger supplied-history page

The comparison on 2026-11-29 used baseline commit `5538628b97d2dc311d787f4bba6bd2524f21f91a` and the Story 6.9 working-tree revision on the same commit. The revised Git blobs are `1682cf0ffa859059a1b8a8e6ba7c3a09772f149d` for `ApprovedTimeLedgerProjection.cs` and `359f9d1d54c7a97ad5d6240b9f1858c0248bff20` for `TimeEntryEvidenceProjection.cs`.

Both variants used the Debug source-reference graph (`UseHexalithProjectReferences=true`), .NET SDK `11.0.100`, and .NET runtime `11.0.0` on Ubuntu 26.04 x64 under WSL2, with an AMD Ryzen 9 9950X3D and 14 visible logical processors. The baseline came from a disposable Git archive with the same dependency sources and a MinVer override matching the working-tree version (`2.2.1-preview.0.16`). The two executables ran back to back. The one-minute system load average was 17.02 at the start and 15.90 at the end of the baseline run, and 15.90 at both points in the revised run.

The lane runs five warm-up calls and five measured calls per volume in one test class. It measures one synchronous, 50-row page over three lifecycle events per entry (record, submit, approve), then checks the expected ordered row IDs, row state, continuation cursor, and freshness. Fixture setup and assertions occur outside the samples. Allocations are measured on the calling thread.

| Entries | Lifecycle events | Baseline median (ms) | Revised median (ms) | Baseline median allocation (bytes) | Revised median allocation (bytes) |
|---:|---:|---:|---:|---:|---:|
| 60 | 180 | 3.7315 | 0.3382 | 2,064,064 | 192,680 |
| 240 | 720 | 70.8044 | 0.8241 | 32,784,560 | 796,904 |
| 960 | 2,880 | 620.2548 | 3.2128 | 542,787,584 | 3,213,472 |

To reproduce the baseline, use an isolated checkout of the baseline commit and copy `tests/Hexalith.Timesheets.IntegrationTests/ApprovedTimeLedgerFoldPerformanceLaneTests.cs` from the revised checkout to the same path in the baseline checkout. Restore and build each checkout with the matching Debug source-reference commands below, then run the same harness in both checkouts.

```bash
TIMESHEETS_PERF=1 run-with-temp \
  tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests \
  -class "Hexalith.Timesheets.IntegrationTests.ApprovedTimeLedgerFoldPerformanceLaneTests" \
  -showLiveOutput
```

### Representative workload and budgets

On 2026-12-07 the reporting owner approved 960 time entries (2,880 lifecycle events) for the representative tenant. One 50-row page must stay at or below **5 ms median elapsed time** and **4,000,000 bytes median calling-thread allocation**. Revisit materialization only if the revised fold misses either budget. The SDK ledger generation and production reader use a separate storage path outside this measurement.

The 2026-12-07 paired qualification used the same harness in two Debug/source-reference builds of `3f0389985b349975bd4665f44ee902aacf2504f6`. The control used the pre-change `ApprovedTimeLedgerProjection.cs`, `TimeEntryEvidenceProjection.cs`, and `TimeEntryEvidenceListProjection.cs` from `5538628b97d2dc311d787f4bba6bd2524f21f91a`. The evidence-list file keeps the control build compatible with the earlier fold API and is not on the measured ledger path. The rest of the source and pinned dependencies were identical. Both used .NET SDK 11.0.100 and runtime 11.0.0 on Ubuntu 26.04 x64 (WSL2) with an AMD Ryzen 9 9950X3D and 28 visible logical processors. The one-minute load average was 23.22 to 21.93 for the control and 21.93 throughout the revised run.

| Time entries | Baseline median (ms) | Revised median (ms) | Baseline median allocation (bytes) | Revised median allocation (bytes) |
|---:|---:|---:|---:|---:|
| 60 | 5.4437 | 0.2245 | 2,064,064 | 194,152 |
| 240 | 49.5414 | 0.7980 | 32,784,560 | 802,696 |
| 960 | 661.9572 | 3.2278 | 542,787,584 | 3,236,544 |

**Pass.** The revised 960-entry page met both limits. Both builds matched the golden effective and superseded ledger rows, correction lineage, and exact UTF-8 CSV bytes on the Project/Work correction journey. No separate materialization is indicated by this benchmark.

To reproduce the paired run, create two disposable archives of the revised commit. Git archives omit submodule contents, so also archive the pinned root gitlinks for Builds, Commons, EventStore, McpCli, Parties, Projects, and Tenants into their respective `references/` paths in both trees. Replace only the three named files in the control. Build `tests/Hexalith.Timesheets.IntegrationTests/Hexalith.Timesheets.IntegrationTests.csproj` with `-p:Configuration=Debug -p:UseHexalithProjectReferences=true -p:MinVerVersionOverride=2.2.1-preview.0.16 -p:HexalithCommonsVersion=3.0.6 -m:1 /nr:false` for both restore and build, adding `--no-restore -warnaserror` to build. Without the Commons override, restore exits 1 with NU1109 in `Hexalith.Parties.Contracts` because Commons.UniqueIds 3.0.4 is below the EventStore.Contracts 6.0.0 minimum of 3.0.5. The override uses the existing root Builds catalog version without changing dependency configuration. Run the benchmark command above and the xUnit method `Hexalith.Timesheets.IntegrationTests.ApprovedTimeExportIntegrationTests.SeededApprovedBillableProjectAndWorkRowsExportWithFreshnessLineageAndNoEmptyFile` on both builds.

## NFR10 — Capture and governance command acknowledgement evidence

Story 1.11 makes NFR10 a measured launch-readiness lane so Epic 5 aggregates this evidence instead of creating the first measurement path. The measured lane drives the **real in-process composed command pipeline** (authorization gate → aggregate decision → acknowledgement result) for the capture and governance command surface and records the per-scenario p95. Each measured iteration asserts the real acknowledgement outcome (dispatched / accepted), so a degenerate or no-op path cannot register as "fast".

### Measured run

- Test: `CaptureAndGovernanceCommandPerformanceLaneTests.Capture_and_governance_command_acknowledgements_record_nfr10_p95_evidence` (`tests/Hexalith.Timesheets.IntegrationTests`).
- Opt-in: `TIMESHEETS_PERF=1` (the lane is skipped by default; see "How to run the performance lane").
- Iterations: 100 warm-up (discarded) + 500 measured per scenario; p95 via sorted nearest-rank.
- Machine / runtime: AMD Ryzen 9 9950X3D (16 logical CPUs), Ubuntu 26.04 (WSL2), .NET SDK 10.0.301 / runtime 10.0.9, Debug build, single run.

| Command scenario (kind) | p95 (ms) | min (ms) | median (ms) | max (ms) |
|---|---|---|---|---|
| Record draft time entry (capture) | 0.0018 | 0.0003 | 0.0003 | 0.0400 |
| Submit time entries for approval (governance) | 0.0026 | 0.0005 | 0.0006 | 0.0052 |
| Approve submitted time entry (governance) | 0.0031 | 0.0007 | 0.0007 | 0.0074 |
| Reject submitted time entry (governance) | 0.0029 | 0.0007 | 0.0007 | 0.0149 |
| Correct rejected time entry (governance) | 0.0036 | 0.0009 | 0.0010 | 0.0499 |
| Correct approved time entry / locking add-correction (governance) | 0.0036 | 0.0010 | 0.0010 | 0.0175 |
| Submit timesheet period (governance) | 0.0056 | 0.0025 | 0.0035 | 0.0420 |
| Approve timesheet period (governance) | 0.0040 | 0.0012 | 0.0013 | 0.0376 |
| Reject timesheet period (governance) | 0.0039 | 0.0014 | 0.0015 | 0.0171 |
| Create tenant Activity Type (governance) | 0.0015 | 0.0001 | 0.0001 | 0.0036 |
| Create project Activity Type (governance) | 0.0015 | 0.0001 | 0.0001 | 0.0047 |

Worst-case command acknowledgement p95 across capture/governance: **0.0056 ms** (submit timesheet period).

### NFR10 comparison and verdict

- In-process composed command-decision path vs NFR10 `500 ms p95`: worst-case measured p95 is **0.0056 ms**, roughly five orders of magnitude inside the target. **Verdict: pass** for the in-process command-acknowledgement surface (capture + governance). Per-scenario results are all **pass**.
- EventStore-backed end-to-end command acknowledgement (persistence + Dapr wire path): **Verdict: waived (deferred)**. This path is the more realistic NFR10 target but needs representative persisted performance fixtures not supplied by the local magic-link correctness journey, so it remains reserved (see below). This story owns it and defers it; Epic 5 aggregates this verdict rather than re-measuring.

### Scope and honesty constraint

This lane measures the **in-process composed command-decision + authorization + result** path, not the full EventStore-backed persistence/Dapr wire path. "Warmed local service" here means a warmed in-process command pipeline with warm-up iterations discarded before measurement — a legitimate, reproducible NFR10 lower bound for the command-decision path, and the part Story 1.1 reserved as runnable now. The in-process number does **not** prove the EventStore-backed wire path; that path's verdict is recorded above as waived/deferred.

## NFR11 — Report, export, and dashboard query latency evidence

Story 4.10 makes NFR11 a measured launch-readiness lane so Epic 5 aggregates this evidence instead of creating the first report/export/dashboard measurement path. The measured lane drives the **real in-process composed read path** over seeded in-memory projection readers with an allow-all access guard: Project and Work actual-time reports, Approved-Time Ledger, approved-time export generation, side-effect-free export preview, and the Timesheets dashboard overview. Each measured iteration asserts the real disclosed result and row/readiness counts so a degenerate or no-op path cannot register as "fast".

### Measured run

- Test: `ReportExportDashboardQueryPerformanceLaneTests.Report_export_and_dashboard_query_latency_records_nfr11_p95_evidence` (`tests/Hexalith.Timesheets.IntegrationTests`).
- Opt-in: `TIMESHEETS_PERF=1` (the lane is skipped by default; see "How to run the performance lane").
- Iterations: 100 warm-up (discarded) + 500 measured per scenario; p95 via sorted nearest-rank.
- Data volume: 60 approved current ledger rows over project/work targets and monthly tenant-local periods; export and preview use page size 25, forcing multi-page ledger traversal.
- Machine / runtime: local Linux x64 runner (`DESKTOP-VIOG240`), .NET runtime 10.0.9, Debug build, single run on 2026-06-22.

| Query scenario (path) | p95 (ms) | min (ms) | median (ms) | max (ms) | Verdict |
|---|---:|---:|---:|---:|---|
| Project actuals, tenant filter (report) | 4.7079 | 1.4205 | 1.5273 | 6.3151 | pass |
| Project actuals, tenant + project filter (report) | 1.5967 | 1.4111 | 1.4768 | 2.5172 | pass |
| Project actuals, tenant + period filter (report) | 1.7347 | 1.4321 | 1.5012 | 2.4860 | pass |
| Project actuals, tenant + project + period filter (report) | 1.5867 | 1.3946 | 1.4762 | 2.1019 | pass |
| Work actuals with supplied Works planned effort (report) | 1.7857 | 1.4028 | 1.4770 | 2.2315 | pass |
| Approved-Time Ledger, multi-page source (ledger) | 0.8209 | 0.6871 | 0.7377 | 1.4867 | pass |
| Approved-time CSV generation, full cursor (export) | 2.8227 | 2.2140 | 2.3350 | 3.5376 | pass |
| Approved-time export readiness, full cursor (preview) | 2.6900 | 2.1190 | 2.2189 | 3.4025 | pass |
| Dashboard overview composed read fan-out (dashboard) | 6.0908 | 5.2249 | 5.4186 | 13.8189 | pass |

Worst-case report/export/dashboard query p95 across measured scenarios: **6.0908 ms** (dashboard overview composed read fan-out).

### NFR11 comparison and verdict

- In-process report/export/dashboard read path vs NFR11 `2s p95`: worst-case measured p95 is **6.0908 ms**, comfortably inside the target. **Verdict: pass** for the measured in-process Project report, Work report with supplied Works planned effort, Approved-Time Ledger, export generation, export preview, and dashboard overview paths.
- Functional correctness: every warm-up and measured iteration asserts disclosure/readiness plus expected row counts. Report scenarios assert disclosed row counts, ledger asserts fresh export-ready page data, export and preview assert full 60-row scope, and dashboard asserts composed section counts.
- Infrastructure availability: measured path is **in-process** only. Seeded projection readers and the static supplied Works planned-effort provider exercise the service composition that is runnable without an EventStore/Dapr/Aspire runtime or representative persisted performance fixtures.
- EventStore-backed wire path: **Verdict: waived (deferred)**. Owner: Story 4.10 evidence, aggregated by Epic 5. Risk: the in-process p95 does not prove EventStore-backed persistence, Dapr transport, projection-host topology, or state-store latency. Revisit condition: run a runtime EventStore-backed report/export/dashboard lane when realistic persisted tenant, project, work, contributor, period, ledger, export, and dashboard fixtures exist.

### Scope and honesty constraint

This lane measures the warmed **in-process composed query/report/export/dashboard path**, not the full EventStore-backed wire path. It records timing aggregates and scenario names only; it does not emit report rows, ledger rows, CSV content, comments, contributor or target identifiers, tokens, payloads, or personal data. Skipped or unavailable infrastructure-dependent coverage remains visible through the `waived (deferred)` verdict above rather than being hidden in release notes.

## Reserved measurement still pending

The performance lane keeps an explicit statically-skipped placeholder
(`PerformanceEvidenceLaneTests.Performance_lane_is_reserved_for_launch_latency_evidence`) for the full
EventStore-backed wire/persistence measurement until realistic EventStore-backed tenant, project, work,
contributor, period, ledger, and actual-time report fixtures exist without slowing the fast
architecture/unit baseline.

Evidence should be collected in the integration/performance lane and should distinguish:

- Command acknowledgement latency through the EventStore-backed write path.
- Projection rebuild and checkpoint behavior.
- Common Project and Work actual-time report query latency over rebuildable read models.
- Common operational Time Entry query latency over bounded tenant/project/period filters with stable ordering and opaque cursor paging, rather than unbounded read-model scans.
- Infrastructure-dependent setup cost, which must not be counted as fast unit baseline time.

## How to run the performance lanes

Use the .NET SDK selected by [global.json](../global.json). The lanes are skipped by default. Set `TIMESHEETS_PERF=1` on the executable invocation to opt in.

```bash
# Restore and build in the same source-reference mode as the README.
run-with-temp dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false
run-with-temp dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false

# NFR10 capture/governance lane.
TIMESHEETS_PERF=1 run-with-temp \
  tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests \
  -class "Hexalith.Timesheets.IntegrationTests.CaptureAndGovernanceCommandPerformanceLaneTests" \
  -showLiveOutput

# NFR11 report/export/dashboard lane.
TIMESHEETS_PERF=1 run-with-temp \
  tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests \
  -class "Hexalith.Timesheets.IntegrationTests.ReportExportDashboardQueryPerformanceLaneTests" \
  -showLiveOutput
```

The NFR10 and NFR11 lanes emit per-scenario p95, minimum, median, and maximum timings through `ITestOutputHelper`. `-showLiveOutput` displays those timing aggregates and scenario names in the console.
