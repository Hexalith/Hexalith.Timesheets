# DW-201 idle-infrastructure split-owner admission on 2026-12-26

**Live initial split-owner AppHost admission, SDK binding, serving readbacks, owned Dapr 1.18.7 mTLS transport, writer protocol activation, and complete owned cleanup passed on idle infrastructure. DW-201 remains open** because `--security-smoke` refused before startup on oversized shared `dapr_redis` DB0, and `--route-catalog`'s live journey failed 1/1 at `POST /admin/operational-index-metadata` (HTTP 503 empty body) before reaching persisted effects or gateway replacement (`aspire resource eventstore restart`).

| Mode | UTC interval | Admitted | Resources started | Exit | Receipts |
| --- | --- | --- | --- | ---: | --- |
| Security smoke (`run-ou0rtog6`) | 14:24:33–14:24:35 | `true` | `false` | 1 | [Admission](security-smoke/admission.json) · [Shared failure](security-smoke/shared-observation-failure.json) · [Cleanup](security-smoke/cleanup.json) |
| Route catalog (`run-7bd3n3bd`) | 14:24:37–14:27:36 | `true` | `true` | 1 | [Admission](route-catalog/admission.json) · [Catalog before](route-catalog/route-catalog-before.json) · [Catalog after](route-catalog/route-catalog-after.json) · [Transport](route-catalog/route-transport-before.json) · [Bootstrap](route-catalog/projection-writer-bootstrap.json) · [Readiness](route-catalog/runtime-readiness.json) · [Diagnostics](route-catalog/catalog-failure-diagnostics.json) · [Cleanup](route-catalog/cleanup.json) |

Global and private inventories both reported zero Dapr applications, zero sidecars, and zero running AppHosts before `--security-smoke`, between the two runs after `--security-smoke`'s cleanup completed, and after `--route-catalog`'s cleanup completed. Default machine executable checksums (`.dapr/bin/daprd` 1.19.3, `/usr/local/bin/dapr` 1.19.1, `.aspire/bin/aspire` 17.0.2, DCP, and Dashboard) were unchanged afterward.

## Offline preparation and Story 6.11 declaration

The [inputs](inputs.json) record the Timesheets base commit (`ab1084fba048d85f576640e7f3d3dea467a18f20`), all 14 direct submodule revisions (including EventStore `da3f8ac975d63163b68ec90eb1a037c28b29cadc`), .NET SDK `11.0.101`, AppHost SDK `17.0.2`, Aspire CLI `17.0.2`, and the exact runner and test script SHA-256 hashes. The [offline results](offline.json) confirm:

- Debug/source restore and `-warnaserror` build passed with 0 warnings and 0 errors.
- `python3 scripts/check_magic_link_apphost_guards.py --configuration-only` passed all 67 checks (59 configuration, 3 endpoint model, 3 security opt-in, 2 construction).
- All 17 focused `RouteCatalog` integration cases and all 277 `test_isolated_magic_link_dapr.py` tests passed with 0 skips.
- Disposable SDK split-owner preparation ([`prepared-owner.json`](prepared-owner.json)) bound `Hexalith.Timesheets.dll` and `Hexalith.Timesheets.Server.dll` (both hashes matched the local Debug build), matched all 12 command IDs, 18 route IDs, 18 receiver methods, and all 18 prior operation digests, and confirmed Story 6.11's updated `QueryApprovedTimeLedger` declaration (`query_kind: "projection"`, `projection_type: "approved-time-ledger"`, `requires_delegated_context: true`, declaration digest `cbe1debbfbb0fafa7cfd5ddad69ff365ce9ff52e29d0d3134da61ac32b988f8b`).

## Runner diagnosis and fix

During the first idle-infrastructure `--route-catalog` startup (`run-3zee4o1w`), initial live split-owner admission passed at generation 1 / epoch 1, then `bootstrap_fixture_protocol` returned HTTP 403 (`authorization_refused`). EventStore 7.6.0's `GlobalAdministratorHelper` / `HumanClaimsNormalization` requires the native JSON boolean claim `"global_admin": true` and no longer accepts `"role": "GlobalAdministrator"` aliases.

[The isolated runner](../../../../../scripts/run_isolated_magic_link_dapr.py#L3512) and [its unit test](../../../../../scripts/test_isolated_magic_link_dapr.py#L5081) now emit `"global_admin": true` (without a role alias) for the fresh private fixture's cutover bearer token. No production host or safety check was altered.

Environment notes observed during reproduction: `/tmp/.git` exists on this host, so `DevelopmentRouteCatalogTransport` required `TMPDIR=/var/tmp` outside any Git tree; Aspire CLI 17.0.2 rejects symlinks on `$HOME/.aspire/cli/bch`, requiring a real job-local `.aspire/cli/bch` directory; and aligning `AspireCliBundlePath` with the resolved 17.0.2 bundle target plus restoring in the same job-local `HOME` kept `source-before.json` and `source-after.json` byte-for-byte identical.

## Live results and remaining blockers

- **Verified live in `--route-catalog` (`run-7bd3n3bd`):**
  - Initial and post-journey serving readbacks ([before](route-catalog/route-catalog-before.json), [after](route-catalog/route-catalog-after.json)) matched identically (except `phase`) at schema v3, generation 1, epoch 1, root digest `8f95679147611df3eda9abcac45820fff85571fb923340c0c98809180bc6cf96`, and verified SDK binding digest `572900cf4c705a6087190f8a088628af12ac99b800de878464d196c8d63ca079` (`sdk_binding_verified: true`).
  - EventStore served 12 command admission policies, 18 declarations, 18 operations, 4 workload invocations, and 36 technical actions; Timesheets served 18 declarations, 18 targets, 18 operations, 7 domain-service invocations, and exact Debug/source executable owner assembly digests.
  - Owned Dapr 1.18.7 mTLS transport ([`route-transport-before.json`](route-catalog/route-transport-before.json)) matched both native sidecars and TLS Sentry/Placement/Scheduler controls; writer protocol activation ([`projection-writer-bootstrap.json`](route-catalog/projection-writer-bootstrap.json)) returned HTTP 200 on attempt 1; gateway readiness ([`runtime-readiness.json`](route-catalog/runtime-readiness.json)) returned HTTP 200 with all four Dapr checks healthy and `aggregate_actor_registered: true`.
  - Pre-run and post-run source/asset snapshots matched identically (`source_before_equals_source_after: true`), and owned cleanup completed ([`cleanup.json`](route-catalog/cleanup.json), [`route-transport-cleanup.json`](route-catalog/route-transport-cleanup.json)): 1 disposable Redis container removed, 18 recorded processes gone, zero remaining bound resources, owned transport processes exited, and temporary trust removed.
- **Unverified / blocked in `--security-smoke` (`run-ou0rtog6`):**
  - Passed idle preflight (`admitted: true`), then refused before build or resource startup during shared Redis DB0 observation (`phase: "redis_database"`, `database: 0`) because shared `dapr_redis` DB0 held **96,297 keys** and **145,531,128 bytes** (~138.79 MiB), exceeding the runner's local preservation safety bounds (`1,024` keys / `33,554,432` bytes). Live Aspire 17.0.2 CLI-bundle ownership, generated Keycloak credential handoff, and shared Redis/scheduler preservation remain **NOT VERIFIED**.
- **Unverified / failed in `--route-catalog` live journey (`run-7bd3n3bd`):**
  - `MagicLinkLiveDaprTests` failed 1/1 at its first request (`POST /admin/operational-index-metadata` -> HTTP 503, empty body, `boundary=receiver-http`; [diagnostics](route-catalog/catalog-failure-diagnostics.json) recorded `timesheets` SDK categories `workload_credential_denied` and `workload_operation_not_granted`) because `DomainRouteCatalogGuard` enforces schema v3 `eventstore:surface == "service"` and peer-binding headers (`X-Hexalith-Route-Catalog-*`), which `scripts/local_aspire_magic_link_journey.py` does not synthesize on direct Dapr invocations.
  - Because the journey exited before `aspire resource eventstore restart`, gateway replacement was not exercised ([`gateway-process-proof-failure.json`](route-catalog/gateway-process-proof-failure.json); [summary](verification.json): `identity_replaced: false`, `old_identity_exited: false`). Post-restart catalog continuity and the persisted magic-link journey remain **NOT VERIFIED**.

Run `sha256sum --check SHA256SUMS` here to verify all [19 JSON files](SHA256SUMS). [DW-201](../../../../initiative-timesheets/deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) remains **open**. Platform 4.14 staging and deployment remain on hold, Stories 3.6, 3.7, and 6.8 remain blocked and in progress, and [launch stays FAIL](../../../../../docs/launch-readiness.md).
