# DW-201 split-owner admission on 2026-12-25 at 13:22 UTC

**Blocked before startup.** Both commands exited 1 with `An AppHost is already running; no AppHost started`. The [runner](../../../../../scripts/run_isolated_magic_link_dapr.py#L2319) requires the global AppHost list to be empty. Neither invocation issued a start or stop command.

| Mode | UTC interval | Dapr applications | AppHosts | Receipts |
| --- | --- | ---: | ---: | --- |
| Security smoke | 13:22:23–13:22:28 | 0 | 1 | [Admission](security-smoke/admission.json) · [Cleanup](security-smoke/cleanup.json) |
| Route catalog | 13:22:36–13:22:41 | 0 | 1 | [Admission](route-catalog/admission.json) · [Cleanup](route-catalog/cleanup.json) |

The [inventory samples and run results](verification.json) omit foreign host identities. The first sample found one unrelated AppHost. Sidecar counts changed between the 13:22:02 and 13:22:05 samples, so the job repeated the inventory before invoking the runner. The machine and private inventories then agreed before each command, after the pair and at the 13:27 review. Each showed one running AppHost outside the fixture, zero Dapr applications and zero sidecars. Independent port checks passed. The runner itself stopped before checking ports.

Both finalizers completed with no components created and zero containers removed. The security smoke never captured a shared Redis or scheduler baseline. Neither lane established security readiness, live SDK activation, a serving catalog, gateway replacement, a persisted journey or cleanup of a running fixture.

## What passed offline

The [input record](inputs.json) identifies the clean Timesheets revision and all 14 direct dependencies. The checkout uses AppHost SDK **17.0.2** with the CLI bundle. The disposable job selected Aspire CLI **17.0.1**, Dapr CLI **1.18.2** and runtime **1.18.7**. Both invocations reported these versions. The two Dapr hashes matched the [original profile](../../../../../references/Hexalith.EventStore/deploy/dapr/qualification/runtime-lock.json). The compiled SDK's [prerequisite validator](../../../../../references/Hexalith.EventStore/src/Hexalith.EventStore.Aspire/DevelopmentRouteCatalogTransport.cs#L396) accepted the private runtime and Python interpreter. All three default executable hashes were unchanged afterward.

The [offline results](offline.json) cover Debug/source restore and build with zero warnings and errors, 67 AppHost checks, 17 catalog cases and 273 runner tests including the seven focused cases. All passed without skips.

The [prepared owner](prepared-owner.json) matched the [runner's exact inventory](../../../../../scripts/run_isolated_magic_link_dapr.py#L2713). The SDK matched the 12 command adapters. Both assembly hashes matched the local build. The 18 operation digests matched the [previous preparation](../20261225T024354Z-dw-201-idle-preflight/prepared-owner.json).

| Kind | Receiver method | Prepared | Live |
| --- | --- | ---: | --- |
| Commands, including both period operations | `process` | 12 | Unobserved |
| Approved-time ledger query | `query` | 1 | Unobserved |
| Named projections | `project/v2` | 5 | Unobserved |

## Separate security smoke prerequisite

An [offline check](ownership.json) reproduced a second obstacle. The [ownership guard](../../../../../scripts/run_isolated_magic_link_dapr.py#L599) requires exactly one restored orchestration package and one dashboard package. The [AppHost](../../../../../src/Hexalith.Timesheets.AppHost/Hexalith.Timesheets.AppHost.csproj) uses `AspireUseCliBundle=true`. Its restored `obj/project.assets.json` contained zero entries for both required prefixes. Calling `runtime_host_identity` with that file and an iterator that raises on enumeration returned the recorded refusal before inspecting processes. Neither live invocation reached this check. Preserve process identity, executable provenance and listener ownership requirements when qualifying the CLI bundle.

## Reproduce the pinned run

The requested CLI 17.0.1 pin applies to this reproduction. For standard qualification of this checkout, the [repository instructions](../../../../../README.md#build-and-test) pair CLI 17.0.2 with AppHost SDK 17.0.2. This run grants no qualification for either pairing.

Use the [recorded inputs](inputs.json) in a fresh `run-with-temp` job. Keep a job-local home with the pinned native executable at `$HOME/.dapr/bin/daprd` and the private CLI directories first on `PATH`. Keep the machine's Aspire backchannels visible. Compare the global and private inventories before each mode. Do not stop other hosts. Use the [Debug build commands](../20261225-dw-201-split-owner-admission/README.md#reproduce-the-checks) and [focused tests and SDK probe](../20261225-dw-201-split-owner-admission/offline-checks.md). Use separate log directories and verify the first finalizer before the second command.

```bash
python3 scripts/check_magic_link_apphost_guards.py --configuration-only --log-directory "$logs/guards"
python3 -m unittest discover -s scripts -p test_isolated_magic_link_dapr.py -v
python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --log-directory "$logs/security-smoke"
python3 scripts/run_isolated_magic_link_dapr.py --route-catalog --log-directory "$logs/route-catalog"
```

Run `sha256sum --check SHA256SUMS` here to check the [nine JSON files](SHA256SUMS).

## Remaining acceptance checks

[DW-201](../../../../initiative-timesheets/deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) still requires both receivers serving the same verified root, generation and positive epoch, the SDK binding, 12 EventStore policies and all 18 Timesheets declarations, operations and targets. Recheck after verified gateway replacement. Require the persisted journey, shared preservation and owned cleanup. Platform 4.14 staging and deployment remain on hold. [Launch stays FAIL](../../../../../docs/launch-readiness.md).
