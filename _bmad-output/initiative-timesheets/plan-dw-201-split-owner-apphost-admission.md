---
title: 'DW-201 · Verify split-owner AppHost admission'
type: chore
ticket: ''
created: '2026-12-25'
status: built
baseline_revision: '800320014f073f76c8eaf97cb5a0f99be36fc2cf'
route: oneshot
route_source: auto
risk: medium
review: quick
review_source: pinned
lenses_ran: [quick]
review_loop_iteration: 0
context:
  - _bmad-output/initiative-timesheets/deferred-work.md
  - _bmad-output/initiative-timesheets/architecture/architecture.md
  - docs/launch-readiness.md
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

[DW-201](deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) needs live evidence for the current compiled owner inventory. Run the existing security smoke and private catalog fixture separately. Diagnose any failures and retain sanitized evidence in the register.

Success requires both EventStore and Timesheets to serve one verified catalog generation covering exactly 12 command policies, one query and five projections. Distinguish initial admission, restart continuity and the full journey. Leave existing hosts and safety checks intact. Preserve the Platform 4.14 hold and launch FAIL.

</frozen-after-approval>

## Implementation Notes

The existing isolated runner and focused integration tests already define the inventory and receiver checks. This work concerns verification and the register. A mistaken pass could misstate local runtime readiness.

At the original plan baseline, the default Aspire CLI was 17.0.2. A private installation of 17.0.1 in that disposable job matched the then-current AppHost SDK. The clean copy used all 14 recorded direct revisions, including EventStore 7.6.0. Both CLI versions saw a running AppHost during setup.

The earlier Story 6.6 preparation check covered ten routes. Repeat the SDK's split-assembly preparation on the current Timesheets project model in the disposable job, without starting resources. Compare its output with the isolated runner's expected route IDs. Only the guarded live run can establish admission.

The [verification record](../implementation-artifacts/evidence/6-6/20261225-dw-201-split-owner-admission/README.md) covers the clean build, 67 AppHost checks, 17 catalog cases, seven fixture tests and the prepared inventory. Both isolated modes exited 1 at the existing AppHost check. No fixture started and no host was stopped. The [register](deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) remains open pending both checks on idle infrastructure.

## Plan Change Log

2026-12-25 at 13:22 UTC. The [pinned transport retry](../implementation-artifacts/evidence/6-6/20261225T132223Z-dw-201-pinned-transport/README.md) used the current checkout with AppHost SDK 17.0.2 and isolated Aspire CLI 17.0.1. The original Dapr 1.18.7 runtime and 1.18.2 CLI checks passed. All 18 routes matched offline. Both commands refused at the unrelated AppHost guard before starting resources. The separate offline ownership check found no restored DCP or dashboard packages for the security guard. Keep DW-201 open.

2026-12-25 at 15:13 UTC. The [ownership fix and guarded retry](../implementation-artifacts/evidence/6-6/20261225T151350Z-dw-201-bundle-ownership/README.md) cover CLI bundle selection and binary checks for 17.0.1 and 17.0.2. The security smoke and catalog run used 17.0.1 and stopped at idle admission. The SDK setup instructions now follow global.json. Live verification remains open.

2026-12-25 (post-Story 6.11). Story 6.11 (PR #6, merged as `78b5ef7`, with review patches in `f7ad804`) updated `QueryApprovedTimeLedger` to declare `QueryKind=projection` and `ProjectionType=approved-time-ledger`. Repeat split-owner offline preparation alongside both idle-infrastructure live runs so the prepared catalog reflects the updated declaration.

2026-12-26 at 14:24 UTC. The [idle-infrastructure admission run](../implementation-artifacts/evidence/6-6/20261226T142433Z-dw-201-idle-admission/README.md) repeated Debug/source build (0 warnings/errors), 67 AppHost guards, 17 focused `RouteCatalog` cases, 277 runner tests, and disposable split-owner preparation confirming Story 6.11's `QueryApprovedTimeLedger` declaration (`QueryKind=projection`, `ProjectionType=approved-time-ledger`). During the initial idle `--route-catalog` attempt (`run-3zee4o1w`), live split-owner admission passed at generation 1 / epoch 1, then `bootstrap_fixture_protocol` failed with HTTP 403 (`authorization_refused`) because EventStore 7.6.0 requires native boolean `"global_admin": true` instead of `"role": "GlobalAdministrator"`. Updated `activate_fixture_writer_protocol` in `scripts/run_isolated_magic_link_dapr.py` and its unit test in `scripts/test_isolated_magic_link_dapr.py` without touching production hosts or safety checks, then ran both modes serially on idle infrastructure with Aspire CLI 17.0.2 (and pinned Dapr 1.18.2 / 1.18.7 plus `TMPDIR=/var/tmp` outside `/tmp/.git` for `--route-catalog`). `--security-smoke` (`run-ou0rtog6`) passed idle preflight and refused safely before build/startup on oversized shared `dapr_redis` DB0 (96,297 keys, 145,531,128 bytes vs 1,024 / 33,554,432 limits; `cleanup.complete=true`). `--route-catalog` (`run-7bd3n3bd`) proved live split-owner admission, SDK binding (`sdk_binding_verified: true`), both EventStore (12 admission policies, 36 technical actions) and Timesheets (18 declarations/targets/operations) serving at schema v3 / generation 1 / epoch 1 (`root_digest` `8f956791...`), owned Dapr 1.18.7 mTLS transport, HTTP 200 writer protocol activation, gateway readiness, identical `source-before`/`source-after`, and complete owned cleanup (`containers_removed: 1`, 18 recorded processes gone, transport trust removed). Its live journey failed 1/1 at `POST /admin/operational-index-metadata` (opaque HTTP 503 empty body; static inspection of `DomainRouteCatalogGuard` and `scripts/local_aspire_magic_link_journey.py` confirms missing schema v3 `eventstore:surface == "service"` and `X-Hexalith-Route-Catalog-*` peer-binding headers), stopping before persisted effects and `aspire resource eventstore restart` (`identity_replaced: false`). Keep DW-201 open.

2026-12-26 at 15:47 UTC. The [isolated `--route-catalog` pass](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/README.md) confirmed EventStore 7.6.0 (`da3f8ac97`) already supports `"eventstore:surface": "service"` and `X-Hexalith-Route-Catalog-{Root,Epoch,Binding}` peer binding without an upstream SDK change or production host/guard changes. Wired `committed_catalog_peer_headers()` and `"eventstore:surface": "service"` into `scripts/local_aspire_magic_link_journey.py` (with 4 new unit tests in `scripts/test_isolated_magic_link_dapr.py`), which cleared `POST /admin/operational-index-metadata` (200), both tenant catalog projections/rebuilds, and non-fixture denial in `run-moldnxvh` and uncovered a Dapr 1.18 two-segment status-grant mismatch (`api/v1/commands/status/workload/*` rejected by `RouteCatalogDaprGrant.Allows` for `/{tenant}/{messageId}`). With explicit human approval, updated the closed Development-only `--route-catalog` fixture grant to `api/v1/commands/status/workload/**` in `src/Hexalith.Timesheets.AppHost/Program.cs` (`ValidatePrivateCatalogInput`), `scripts/run_isolated_magic_link_dapr.py`, and `scripts/CatalogBindingVerifier.cs` (plus a single-wildcard refusal test in `scripts/test_isolated_magic_link_dapr.py`), and added a bounded 10s sidecar-drain retry in Debug/source-only `src/Hexalith.Timesheets.AppHost/IsolatedCatalogTransport.cs` after `run-3to44cy9` and `run-c5htqrf4` passed `MagicLinkLiveDaprTests` 1/1 and gateway replacement but hit EventStore's `DevelopmentRouteCatalogTransport.DisposeAsync()` 107–137ms asynchronous `daprd` shutdown race. Rebuilt Debug/source (0 warnings/errors) and passed 67/67 AppHost guards, 95/95 `ArchitectureTests`, 17/17 focused `RouteCatalog` cases, and 281/281 runner tests. On idle infrastructure, `--route-catalog` (`run-dindwddu`) exited **0**, passing live split-owner admission, SDK binding (`sdk_binding_verified: true`, digest `5948f169...`), owned Dapr 1.18.7 mTLS transport, writer activation, `MagicLinkLiveDaprTests` 1/1 (`46.210s`), gateway replacement (`aspire resource eventstore restart` -> `identity_replaced: true`, `same_dcp_parent: true`, `old_identity_exited: true`), matching pre/post-restart serving readbacks at schema v3 / generation 1 / epoch 1, identical `source-before`/`source-after`, and complete owned cleanup (`containers_removed: 1`, all 19 recorded processes gone, transport trust removed). Paired `--security-smoke` (`run-wrnxibzv`, exit 1) admitted idle and refused safely before startup on oversized shared `dapr_redis` DB0 (97,426 keys, 147,406,536 bytes; DB13=0, DB14=0; `cleanup.complete=true`). Keep DW-201 open pending `--security-smoke` only.

## Review Triage Log

Quick review identified two evidence issues and confirmed the existing runtime blocker.

- Low, corrected. The guard command printed 64 results. Its three additional mandatory security opt-in cases ran before the construction checks. The summary now includes all 67.
- Medium, corrected. Added the [focused test commands and disposable SDK probe](../implementation-artifacts/evidence/6-6/20261225-dw-201-split-owner-admission/offline-checks.md) so the preparation evidence can be reproduced without runtime startup.
- Medium, still blocked under DW-201. Both admission receipts show no startup attempt. The evidence update is built. Runtime acceptance still requires idle infrastructure and the two serving readbacks.

Quick review of the 13:22 UTC retry on 2026-12-25

- Medium, carried. Both guards again refused before startup. The 18 prepared routes give no serving, restart or persistence evidence. DW-201 stays open.
- False for the requested reproduction. The user explicitly selected CLI 17.0.1. The evidence distinguishes that run from the [standard CLI and SDK pairing](../../README.md#build-and-test) at 17.0.2.
- Medium, deferred. The restored CLI-bundle assets contain neither package required by the existing security ownership guard. The [offline refusal](../implementation-artifacts/evidence/6-6/20261225T132223Z-dw-201-pinned-transport/ownership.json) precedes process enumeration.
- Low, deferred. The pre-existing CI and performance instructions still specify .NET SDK 11.0.100. The checkout requires at least 11.0.101 within that feature band.

Independent medium two-pass review of the 14:24 UTC idle-infrastructure run on 2026-12-26 (verdict: PASS, 0 Critical/High/Medium, 2 Low; host `research` subagent on session model)

- Low, corrected. Separated the opaque wire HTTP 503 empty-body refusal + static `DomainRouteCatalogGuard`/`local_aspire_magic_link_journey.py` inspection from the unattributed `--tail 100` `timesheets` 403 log scan categories (`workload_credential_denied`, `workload_operation_not_granted`) in `README.md`, `verification.json`, `deferred-work.md`, and this plan.
- Low, corrected. Fixed two line citations in the Verification & AC Proof table (`TimesheetsRouteCatalogDeclarations.cs:47` and `run_isolated_magic_link_dapr.py:1722`).

Independent medium two-pass review of the 15:47 UTC isolated `--route-catalog` pass on 2026-12-26 (verdict: PASS, 0 Critical/High/Medium, 1 Low; host `research` subagent on session model)

- Low, corrected. Clarified the disposable split-owner preparation row in the Verification & AC Proof table to note that owner **sources** were unchanged since `20261226T142433Z` while the rebuilt `990658b` assembly digests (updated by SourceLink/commit metadata) were verified live in `run-dindwddu` at identical `root_digest` `8f956791...`.
- Coverage notes (non-blocking): `IsolatedCatalogTransport.DisposeAsync()` retry/timeout branches and the module-level post-restart EventStore process check in `local_aspire_magic_link_journey.py` were exercised live in `run-dindwddu` rather than standalone unit tests; Release/package build & guards were not re-run in this Debug/source local verification pass; `--security-smoke` remains blocked externally by oversized shared `dapr_redis` DB0.

## Verification

Use the matching Debug/source solution and check the AppHost configuration and five catalog test methods in `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs`. Repeat the disposable split-owner preparation check first so the prepared catalog reflects Story 6.11's updated `QueryApprovedTimeLedger` declaration (`QueryKind=projection`, `ProjectionType=approved-time-ledger`), then run the isolated checks serially with independent persistent log directories.

- `python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --log-directory "$logs/security-smoke"`
- `python3 scripts/run_isolated_magic_link_dapr.py --route-catalog --log-directory "$logs/route-catalog"`

Inspect the admission and cleanup records, shared preservation, SDK binding, both receiver readbacks and gateway replacement when reached. If a check refuses, retain the exact reason and identify which claims remain unverified. Keep static results separate from live admission.

## Verification & AC Proof (2026-12-26)

| Requirement | Implementation (file:line) | Executed Test / Command | Observed Result |
| --- | --- | --- | --- |
| Clean Debug/source build, AppHost guards, and architecture checks | `src/Hexalith.Timesheets.AppHost/Program.cs:379`; `src/Hexalith.Timesheets.AppHost/IsolatedCatalogTransport.cs:41` | `dotnet restore` + `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`; `python3 scripts/check_magic_link_apphost_guards.py --configuration-only`; `Hexalith.Timesheets.ArchitectureTests` | Passed (0 warnings, 0 errors; 67/67 AppHost guards; 95/95 `ArchitectureTests`, 0 skips). |
| Focused catalog and isolated runner suites | `scripts/local_aspire_magic_link_journey.py:36`; `scripts/run_isolated_magic_link_dapr.py:54`; `scripts/CatalogBindingVerifier.cs:54`; `scripts/test_isolated_magic_link_dapr.py:7833` | 5 `RouteCatalog` xUnit methods; `python3 -m unittest discover -s scripts -p test_isolated_magic_link_dapr.py -v` | Passed (17/17 xUnit cases, 281/281 runner tests, 0 skips). |
| Disposable split-owner catalog preparation (post-Story 6.11) | `src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs:47` | Disposable `PrepareEventStoreDevelopmentOwnerAsync("Hexalith.Timesheets.dll", "Hexalith.Timesheets.Server.dll", ...)` probe (owner sources unchanged since `20261226T142433Z`; rebuilt `990658b` assembly digests verified live in `run-dindwddu` at identical `root_digest` `8f956791...`) | Passed ([`prepared-owner.json`](../implementation-artifacts/evidence/6-6/20261226T142433Z-dw-201-idle-admission/prepared-owner.json)): 12 command IDs, 18 route IDs, 18 receiver methods, `QueryApprovedTimeLedger` (`query_kind=projection`, `projection_type=approved-time-ledger`). |
| Live split-owner admission, SDK binding, full persisted journey, gateway replacement, and matching pre/post-restart serving readbacks | `src/Hexalith.Timesheets.AppHost/Program.cs:256`, `:379`; `scripts/local_aspire_magic_link_journey.py:36`, `:234`, `:251`, `:960`; `scripts/run_isolated_magic_link_dapr.py:2848` | `python3 scripts/run_isolated_magic_link_dapr.py --route-catalog --log-directory "$logs/route-catalog-final"` (`run-dindwddu`, pinned Dapr 1.18.2/1.18.7, Aspire 17.0.2 with aligned `AspireCliBundlePath`, `TMPDIR=/var/tmp`) | **PASSED (exit 0)** ([`route-catalog-before.json`](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/route-catalog/route-catalog-before.json), [`route-catalog-after.json`](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/route-catalog/route-catalog-after.json), [`gateway-process-replacement.json`](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/route-catalog/gateway-process-replacement.json)): schema v3, generation 1, epoch 1 pre/post-restart, root `8f956791...`, `sdk_binding_verified: true` (`5948f169...`), 12 EventStore policies, 18 Timesheets declarations/targets/operations, 36 technical actions, Dapr 1.18.7 mTLS transport, HTTP 200 writer activation, `MagicLinkLiveDaprTests` 1/1 (`46.210s`), `identity_replaced: true`, `same_dcp_parent: true`, `old_identity_exited: true`, `source-before == source-after`. |
| Live owned runtime cleanup | `src/Hexalith.Timesheets.AppHost/IsolatedCatalogTransport.cs:41`; `scripts/run_isolated_magic_link_dapr.py:3061` | Both serial isolated runs (`run-dindwddu`, `run-wrnxibzv`) | Passed ([`cleanup.json`](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/route-catalog/cleanup.json), [`route-transport-cleanup.json`](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/route-catalog/route-transport-cleanup.json), [`recorded-process-exit.json`](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/route-catalog/recorded-process-exit.json)): `complete: true`, 1 Redis container removed, all 19 recorded processes gone, zero remaining bound resources, owned transport processes exited and temporary trust removed; machine default binary checksums unchanged. |
| Security smoke, CLI-bundle ownership, and shared preservation | `scripts/run_isolated_magic_link_dapr.py:1722`, `:2257` | `python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --log-directory "$logs/security-smoke-final2"` (`run-wrnxibzv`) | **NOT VERIFIED** — Admitted idle (`admitted: true`), refused safely before startup at `redis_database` DB0 observation because shared `dapr_redis` DB0 held 97,426 keys / 147,406,536 bytes (> 1,024 / 33,554,432 bounds; DB13=0, DB14=0); `cleanup.complete: true`. |
