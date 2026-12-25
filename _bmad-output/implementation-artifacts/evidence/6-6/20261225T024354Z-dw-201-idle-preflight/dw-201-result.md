---
title: "DW-201 split-owner admission retry"
ticket: ""
source: "../../../../initiative-timesheets/plan-dw-201-split-owner-apphost-admission.md"
status: blocked
blocked_reason: "The security smoke found active Dapr applications. The catalog check found another AppHost."
interactive: true
review: "medium"
baseline_revision: "800320014f073f76c8eaf97cb5a0f99be36fc2cf"
---

# DW-201 admission retry on 2026-12-25

**DW-201 remains open.** Both [guarded runs](verification.json) exited 1 before startup. Neither run acquired a serving generation or epoch. No fixture started and no host was stopped.

| Mode and time (UTC) | Independent sample immediately before the run | Runner decision | Evidence |
| --- | --- | --- | --- |
| Security smoke, 02:43:54–02:43:56 | 8 Dapr applications, 8 sidecars, 2 other AppHosts | `A Dapr application is already running or inventory is unsafe; no AppHost started` | [Admission](security-smoke/admission.json) · [Cleanup](security-smoke/cleanup.json) |
| Route catalog, 02:44:11–02:44:14 | 0 Dapr applications, 0 sidecars, 1 other AppHost | `An AppHost is already running; no AppHost started` | [Admission](route-catalog/admission.json) · [Cleanup](route-catalog/cleanup.json) |

The [idle check](../../../../../scripts/run_isolated_magic_link_dapr.py#L2319) checks Dapr first. The security smoke stopped there, so its runner AppHost count is null. The catalog check reached the Aspire inventory. Neither reached the port checks. Both finalizers reported completion with zero containers removed. The samples establish counts at those instants only.

## Verification & AC Proof

The [plan](../../../../initiative-timesheets/plan-dw-201-split-owner-apphost-admission.md) uses Timesheets at the baseline above with all 14 recorded direct revisions, including EventStore 7.6.0. The private job used .NET 11.0.101 and Aspire CLI 17.0.1. [Offline results](offline.json) identify the exact inputs and cases.

| Requirement | Check | Result |
| --- | --- | --- |
| Clean Debug/source build | [Restore and build](../20261225-dw-201-split-owner-admission/README.md#reproduce-the-checks) | Both exited 0 with zero build warnings and errors. |
| AppHost guards | `python3 scripts/check_magic_link_apphost_guards.py --configuration-only --log-directory "$logs/guards"` | 67 passed, including three security opt-in cases. No resources started. |
| Isolated runner suite | `python3 -m unittest discover -s scripts -p test_isolated_magic_link_dapr.py -v` | All 273 tests passed without skips. This includes the seven focused tests. |
| Split owners and receiver methods | [Focused tests and SDK probe](../20261225-dw-201-split-owner-admission/offline-checks.md) | 17 catalog cases and seven runner tests passed. The [prepared inventory](prepared-owner.json) matched the [runner's IDs](../../../../../scripts/run_isolated_magic_link_dapr.py#L2713) and all 18 prior operation digests. The SDK matched the 12 command adapters. |
| Security readiness and [shared preservation](../../../../../scripts/run_isolated_magic_link_dapr.py#L2365) | Security smoke | NOT VERIFIED. No shared Redis or scheduler baseline. |
| [Initial admission](../../../../../scripts/run_isolated_magic_link_dapr.py#L2687) | Private route catalog | NOT VERIFIED. Neither host supplied a serving readback. The SDK activation binding, 12 EventStore policies and 18 Timesheets declarations, operations and targets remain unobserved. |
| [Gateway replacement](../../../../../scripts/run_isolated_magic_link_dapr.py#L2833) and [restart continuity](../../../../../scripts/run_isolated_magic_link_dapr.py#L3288) | Private route catalog | NOT VERIFIED. No post-restart root, generation or epoch. |
| Persisted journey and running fixture cleanup | Both modes | NOT VERIFIED. Neither reached a live test. |

The SDK prepared 12 `process` commands, one `query` for the approved-time ledger and five `project/v2` projections. The command set includes admission and effect commitment for timesheet periods. The declarations and adapter hashes matched this job's own binaries. Run `sha256sum --check SHA256SUMS` here to check the [eight JSON files](SHA256SUMS).

## Transport prerequisite

A separate [offline comparison](transport.json) called the compiled SDK's [prerequisite validator](../../../../../references/Hexalith.EventStore/src/Hexalith.EventStore.Aspire/DevelopmentRouteCatalogTransport.cs#L399) without launching transport. The [Timesheets AppHost](../../../../../src/Hexalith.Timesheets.AppHost/IsolatedCatalogTransport.cs#L20) uses the [original profile](../../../../../references/Hexalith.EventStore/src/Hexalith.EventStore.Aspire/DevelopmentRouteCatalogTransportOptions.cs#L15). It requires Dapr 1.18.7. The [runner-selected binary](../../../../../scripts/run_isolated_magic_link_dapr.py#L3177) was 1.19.3 and failed the original checksum check. A separate local 1.18.7 binary passed, and its CLI matched the 1.18.2 pin. Neither attempt got this far. The profile, binaries and machine defaults remain unchanged.

## Review

The independent two-pass review at medium depth found no issues in the retry evidence or register update. It checked the eight JSON hashes, execution order, refusals, prepared inventory and transport selection against the source. Live verification remains blocked.

## Resume

Use idle infrastructure where the runner resolves the pinned transport. Keep the existing global inventory, admission lock, ownership checks and shared-service checks. Use separate private log directories. Wait for the first command and its cleanup to finish before the second.

```bash
python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --log-directory "$logs/security-smoke"
python3 scripts/run_isolated_magic_link_dapr.py --route-catalog --log-directory "$logs/route-catalog"
```

Require both serving readbacks to match the verified catalog root and generation at the same positive epoch. Verify the SDK binding, all policy and target IDs, restart continuity, persisted journey, preservation and owned cleanup. Keep Platform 4.14 staging and deployment on hold, Stories 3.6, 3.7 and 6.8 blocked and in progress, and [launch FAIL](../../../../../docs/launch-readiness.md).
