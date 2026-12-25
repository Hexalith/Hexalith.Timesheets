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

## Verification

Use the matching Debug/source solution and check the AppHost configuration and five catalog test methods in `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs`. Repeat the disposable split-owner preparation check first so the prepared catalog reflects Story 6.11's updated `QueryApprovedTimeLedger` declaration (`QueryKind=projection`, `ProjectionType=approved-time-ledger`), then run the isolated checks serially with independent persistent log directories.

- `python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --log-directory "$logs/security-smoke"`
- `python3 scripts/run_isolated_magic_link_dapr.py --route-catalog --log-directory "$logs/route-catalog"`

Inspect the admission and cleanup records, shared preservation, SDK binding, both receiver readbacks and gateway replacement when reached. If a check refuses, retain the exact reason and identify which claims remain unverified. Keep static results separate from live admission.
