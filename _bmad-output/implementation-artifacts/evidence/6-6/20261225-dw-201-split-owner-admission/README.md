# DW-201 split-owner admission on 2026-12-25

**Blocked before startup.** Both checks exited 1 with `An AppHost is already running; no AppHost started`. The [run summary](verification.json) records the source revisions, tool versions, inventory counts, times, tests and receipt hashes. The two attempts produced identical admission and cleanup files in separate runs.

| Check | Dapr applications | Aspire AppHosts | Receipts |
| --- | ---: | ---: | --- |
| Security smoke | 0 | 1 | [Admission](security-smoke/admission.json) · [Cleanup](security-smoke/cleanup.json) |
| Route catalog | 0 | 1 | [Admission](route-catalog/admission.json) · [Cleanup](route-catalog/cleanup.json) |

Both CLI inventory commands succeeded. [Idle preflight](../../../../../scripts/run_isolated_magic_link_dapr.py#L2319) requires the entire AppHost list to be empty. Samples immediately before and after the pair each showed one running AppHost outside the fixture. The job issued no stop command and created no runtime resources. Cleanup completed with zero containers to remove. These samples do not establish continuous host identity or qualify cleanup of a running fixture.

The refusal preceded port checks and the security smoke's shared Redis and scheduler observations. The private catalog run never created its authority or observed either receiver. No conclusion follows about security readiness, shared state, metadata delivery, persistence or restart.

## What passed locally

The disposable checkout matched all 14 direct gitlinks. The Debug/source build passed with zero warnings and errors. The AppHost guard command exited 0 after 67 checks. It printed 59 configuration, three endpoint model and two construction results. The [three security opt-in checks](../../../../../scripts/check_magic_link_apphost_guards.py#L291) must also pass before construction and emit no individual console lines.

All 17 [catalog cases](../../../../../tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs) passed without skips, including rejection of missing owners, changed schemas and unbound projections. Seven [runner tests](../../../../../scripts/test_isolated_magic_link_dapr.py) passed.

A separate disposable .NET probe read the selected project path and the referenced `AddProject` overload from the compiled AppHost. Its first build had rejected a direct call to that obsolete overload with CS0618. The revised inspection built with warnings as errors. It used the Development project model and the [AppHost's two assembly names](../../../../../src/Hexalith.Timesheets.AppHost/Program.cs#L259) with [PrepareEventStoreDevelopmentOwnerAsync](../../../../../references/Hexalith.EventStore/src/Hexalith.EventStore.Aspire/DevelopmentRouteCatalogOwnerPreparationExtensions.cs#L29). It disposed the prepared owner without starting an application.

The [prepared inventory](prepared-owner.json) matched the [runner's exact IDs](../../../../../scripts/run_isolated_magic_link_dapr.py#L2713), 18 operations and 18 receiver methods. The SDK matched all 12 command declarations to Server adapters. The declaration and adapter assembly hashes matched the built files.

| Kind | Method | Count | Coverage |
| --- | --- | ---: | --- |
| Command | `process` | 12 | Three magic-link operations, recording, confirmation, finance export, four Project operations and both period commands |
| Query | `query` | 1 | Approved-time ledger |
| Projection | `project/v2` | 5 | Token-hash index, confirmation capabilities, tenant activity catalog, time-entry evidence and approved-time ledger |

## Reproduce the checks

Use a private `run-with-temp` workspace with the recorded direct revisions, .NET SDK 11.0.101 and Aspire CLI 17.0.1. Set `logs` to a new private location outside the disposable tree. See the [focused commands and disposable SDK probe](offline-checks.md) for the offline evidence. The fixture uses the default public port. Run each mode separately on idle infrastructure.

```bash
dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false
dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false
python3 scripts/check_magic_link_apphost_guards.py --configuration-only
python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --log-directory "$logs/security-smoke"
python3 scripts/run_isolated_magic_link_dapr.py --route-catalog --log-directory "$logs/route-catalog"
```

For live admission, retain the SDK binding and serving readbacks at one positive epoch and generation. Check all 12 EventStore policies and all 18 Timesheets declarations, operations and targets. Compare the post-restart receipts separately and verify owned cleanup. Keep shared-service preservation enabled. Platform 4.14 staging and deployment remain on hold. [Launch stays FAIL](../../../../../docs/launch-readiness.md).
