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

The default Aspire CLI was 17.0.2. A private installation of 17.0.1 in the disposable job matched the AppHost SDK. The clean copy used all 14 recorded direct revisions, including EventStore 7.6.0. Both CLI versions saw a running AppHost during setup.

The earlier Story 6.6 preparation check covered ten routes. Repeat the SDK's split-assembly preparation on the current Timesheets project model in the disposable job, without starting resources. Compare its output with the isolated runner's expected route IDs. Only the guarded live run can establish admission.

The [verification record](../implementation-artifacts/evidence/6-6/20261225-dw-201-split-owner-admission/README.md) covers the clean build, 67 AppHost checks, 17 catalog cases, seven fixture tests and the prepared inventory. Both isolated modes exited 1 at the existing AppHost check. No fixture started and no host was stopped. The [register](deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) remains open pending both checks on idle infrastructure.

## Plan Change Log

## Review Triage Log

Quick review identified two evidence issues and confirmed the existing runtime blocker.

- Low, corrected. The guard command printed 64 results. Its three additional mandatory security opt-in cases ran before the construction checks. The summary now includes all 67.
- Medium, corrected. Added the [focused test commands and disposable SDK probe](../implementation-artifacts/evidence/6-6/20261225-dw-201-split-owner-admission/offline-checks.md) so the preparation evidence can be reproduced without runtime startup.
- Medium, still blocked under DW-201. Both admission receipts show no startup attempt. The evidence update is built. Runtime acceptance still requires idle infrastructure and the two serving readbacks.

## Verification

Use the matching Debug/source solution and check the AppHost configuration and five catalog test methods in `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs`. Run serially with independent persistent log directories.

- `python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --log-directory "$logs/security-smoke"`
- `python3 scripts/run_isolated_magic_link_dapr.py --route-catalog --log-directory "$logs/route-catalog"`

Inspect the admission and cleanup records, shared preservation, SDK binding, both receiver readbacks and gateway replacement when reached. If a check refuses, retain the exact reason and identify which claims remain unverified. Keep static results separate from live admission.
