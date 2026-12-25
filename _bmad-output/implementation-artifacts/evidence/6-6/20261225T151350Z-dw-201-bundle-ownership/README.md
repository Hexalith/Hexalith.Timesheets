# DW-201 CLI bundle ownership on 2026-12-25

**The offline ownership check now passes. Live admission remains blocked.** Both [guarded commands](verification.json) exited 1 with `An AppHost is already running; no AppHost started`. The security smoke's finalizer completed before the catalog command began.

| Mode | UTC interval | Dapr applications | Other AppHosts | Receipts |
| --- | --- | ---: | ---: | --- |
| Security smoke | 15:13:50–15:13:54 | 0 | 1 | [Admission](security-smoke/admission.json) · [Cleanup](security-smoke/cleanup.json) |
| Route catalog | 15:14:00–15:14:04 | 0 | 1 | [Admission](route-catalog/admission.json) · [Cleanup](route-catalog/cleanup.json) |

The private and machine inventories agreed before both commands and after cleanup. Neither command started resources, stopped a host or reached live ownership verification. Both finalizers reported zero containers removed. Default executable hashes remained unchanged.

## What changed

The [previous check](../20261225T132223Z-dw-201-pinned-transport/ownership.json) required two NuGet packages absent from the [CLI bundle configuration](https://learn.microsoft.com/dotnet/aspire/fundamentals/dotnet-aspire-sdk). The [runner](../../../../../scripts/run_isolated_magic_link_dapr.py) now queries the Debug AppHost's evaluated orchestration and dashboard paths. It binds them to the selected CLI, version-specific binary hashes and restored assets before launch. The initial and post-journey checks use that same selection. The separate NuGet path still requires both restored packages.

The [ownership results](ownership.json) cover nine focused tests. Two additional probes used the restored AppHost SDK 17.0.2 and separate Linux x64 Aspire CLI 17.0.1 and 17.0.2 installations. With a simulated process tree, each accepted its own real DCP and dashboard files and refused the other dashboard. These checks do not prove live process or socket ownership.

## Verification

The [inputs](inputs.json) identify the base commit, 14 direct revisions and exact modified runner and test files. The [Debug/source build and offline results](offline.json) cover zero build warnings or errors, 67 AppHost checks, 17 catalog cases and 277 runner tests without skips. The [SDK preparation](prepared-owner.json) matched all 12 command IDs, the approved-time ledger query, five projections, all receiver methods, both local assembly hashes and the prior 18 operation digests.

Use the [previous isolation procedure](../20261225T132223Z-dw-201-pinned-transport/README.md#reproduce-the-pinned-run) with the recorded runner and test files. The live commands used private Aspire CLI 17.0.1, Dapr CLI 1.18.2 and runtime 1.18.7. For the offline bundle checks, install each CLI separately with `dotnet tool install Aspire.Cli --tool-path "$TMPDIR/tools-$version" --version "$version"`. Put that tool directory first on the job's path and run `aspire setup --non-interactive` in the disposable job. Compare the selected CLI, `dcp/dcp` and `dashboard/Aspire.Dashboard` against the [recorded hashes](ownership.json) before updating any pins.

```bash
python3 -m unittest discover -s scripts -p test_isolated_magic_link_dapr.py -v
python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --log-directory "$logs/security-smoke"
python3 scripts/run_isolated_magic_link_dapr.py --route-catalog --log-directory "$logs/route-catalog"
```

Run `sha256sum --check SHA256SUMS` here to check the [nine JSON files](SHA256SUMS). [DW-201](../../../../initiative-timesheets/deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) still requires live SDK binding, both serving readbacks, gateway replacement with unchanged root, generation and positive epoch, the persisted journey, shared preservation and owned cleanup. Platform 4.14 staging and deployment remain on hold. [Launch stays FAIL](../../../../../docs/launch-readiness.md).
