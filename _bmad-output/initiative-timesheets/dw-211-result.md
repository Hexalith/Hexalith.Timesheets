---
title: "Preserve the gateway HTTP status on submission failures"
ticket: ""
source: "_bmad-output/initiative-timesheets/deferred-work.md#dw-211-preserve-authoritative-http-status-on-eventstore-submit-exceptions"
status: built
interactive: false
review: medium
baseline_revision: "fcd1ae6771a53a8b0476115c8fb625645567e70b"
---

# DW-211 verification

On 2027-01-01, all seven EventStore source references and all seven published packages matched [8.2.2](https://github.com/Hexalith/Hexalith.EventStore/releases/tag/v8.2.2) at `8661a6bb00d325b47e5790bdee3bf254c1a3d1ea`. The [standalone version](../../Directory.Packages.props#L6) covers the gap while Builds selects 8.2.0. MSBuild preserved an explicit version and a supplied catalog. Remove the standalone override when the shared catalog supplies the fix.

## Verification & AC Proof

| Check | Implementation | Executed test | Observed result |
| --- | --- | --- | --- |
| HTTP 503 with body 403 | [Deadline test](../../tests/Hexalith.Timesheets.Server.Tests/MagicLinkDurableSubmissionServiceTests.cs#L484) | `AmbiguousSubmitFaultExpiresAtOriginalDeadline` | Issue, confirm and adjust each submitted once and observed status until the original 40 ms simulated deadline. All three stopped early on the old client. |
| HTTP 403 with body 503 | [HTTP test](../../tests/Hexalith.Timesheets.IntegrationTests/MagicLinkPersistedSubmissionTests.cs#L45) | `DefinitiveSubmitRefusalReturnsOpaqueForbiddenWithoutPollingOrDisclosure` | All three returned opaque 403 with only the preflight probe, unchanged events and no sensitive diagnostics. The old client reported 503 in all three cases. |
| Retry guidance and body handling | [HTTP fixture](../../tests/Shared/GatewaySubmitFailure.cs) | Both theories and a disposable loopback probe against the published SDK | All 14 focused Timesheets cases passed in each build. Each of the ordinary, workload and bound workload routes passed 14 loopback cases covering conflicts, matching statuses, missing and malformed bodies, and retry hints. |

Both [build modes](../../docs/ci-cd.md#dependency-and-test-modes) passed with warnings as errors. Each ran six test executables with 4,188 passes, eight skips and zero failures. The AppHost configuration checks passed in Debug (67) and Release (67). All six [package archives and symbols](../../docs/ci-cd.md#package-contract) and seven isolated consumers passed validation.

## Review

Independent medium two-pass review found no defects. Performance, live Dapr and deployed acceptance remain unverified. Keep the Platform staging hold and launch **FAIL**.
