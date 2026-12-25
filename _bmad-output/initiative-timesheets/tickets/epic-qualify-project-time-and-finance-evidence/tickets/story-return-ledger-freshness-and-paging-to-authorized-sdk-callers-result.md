---
title: 'Return ledger freshness and paging to authorized SDK callers'
type: feature
ticket: 11
created: '2026-12-25'
status: done
baseline_revision: '27f98e81ce304cf264c2257ebe09482f211a6a72'
route: full
route_source: auto
risk: high
review: quick
review_source: pinned
lenses_ran: [quick]
review_loop_iteration: 0
context: [_bmad-output/initiative-timesheets/deferred-work.md, _bmad-output/initiative-timesheets/architecture/architecture.md, docs/project-capture-to-ledger.md, docs/ci-cd.md]
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces:** R11, R14

**Problem** The private SDK drops the Project ledger's projection and paging evidence. Access and comment permissions can change while its snapshot stays fixed.

**Approach** Declare the projection and return EventStore metadata alongside the authorized page on each read.

## Boundaries & Constraints

**Always** Preserve all 18 internal route identities, workload and delegated caller checks, human response, SDK payload, cursor scope and finance snapshot rules.

**Never** Expose the storage ETag, count withheld rows, infer health from success, open public ingress or change host topology. Live admission and deployed Project qualification (6.8) remain separate.

## I/O & Edge-Case Matrix

| ID | Scenario | Input / State | Expected behavior | Failure |
|---|---|---|---|---|
| R14 | Discovery | Both owners together or host alone | The sole delegated domain query shall declare `QueryKind=projection`, `ProjectionType=approved-time-ledger` alongside 12 commands and five projections. | Refuse mismatched projection. |
| R11 | Current read | Approved entry and additive correction, superseded included | Each page shall identify `approved-time-ledger`, `ProjectionBacked` and `Current`. | Withhold missing, stale, pending or degraded snapshots. |
| R14 | Size | Omitted, payload above 500, envelope override | Paging shall report 50, 500 or the admitted override through 200 respectively. | Refuse invalid envelope sizes and conflicting inputs. |
| R14 | Continuation | Size one, cursor in envelope, payload or matching pair | Metadata shall mirror the exact next cursor even on a filtered empty page. | Final page has no continuation. |
| R11, R14 | Repeat | Same snapshot, approver then contributor, changed policy then withdrawal | Each read shall apply current scope and per-value permissions to current, original and corrected values. | Withdrawn access discloses nothing. |
| R11, R14 | Refusal | Missing delegation, changed tenant, actor, filters or snapshot on continuation | Failures shall retain opaque refusals without payload, paging or projection evidence. | A new authorized first page works after recovery. |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets/Runtime/ProjectWorkflow/ProjectWorkflowLedgerReader.cs` gates Project and contributor scope. Keep its catalog check.
- `src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ApprovedTimeLedgerQueryService.cs` authorizes lineage and applies publication policy after paging. A disclosed page may contain zero rows.
- `src/Hexalith.Timesheets.ReadModels/ApprovedTimeLedger/ApprovedTimeLedgerEpoch.cs` owns `ProjectionName`. EventStore's `DaprDomainQueryInvoker` checks the handler result against the declaration.

## Tasks & Acceptance

**Execution**
- [x] `src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs` — bind `ApprovedLedgerQuery` to the canonical projection, retaining the exact receiver and internal schema.
- [x] `src/Hexalith.Timesheets.Server/ApprovedTimeLedger/{ProjectionBackedApprovedTimeLedgerReader,ApprovedTimeLedgerQueryHandler}.cs` — share size calculation, validate explicit envelope sizes against `QueryPolicyLimits`, and attach `QueryResponseMetadata` and `QueryPagingMetadata` only for disclosed fresh pages with snapshot evidence.
- [x] `tests/Hexalith.Timesheets.Server.Tests/CommandRouteCatalogDiscoveryTests.cs`, `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs` and `tools/package-consumers/{Server,Composed}.cs` — verify query kind, name, delegation and inventory in each supported discovery mode.
- [x] `tests/Hexalith.Timesheets.IntegrationTests/ProjectWorkflowHostTests.cs` — extend signed queries and refusal assertions across the matrix. Combine reassignment with another approved entry for an empty first page. Reuse the store across hosts to test distinct populated comments before and after policy withdrawal for the same actor.
- [x] `docs/project-capture-to-ledger.md` — document SDK evidence, paging and reauthorization.

**Acceptance criteria**
- R11 — WHEN the same authorized filters are read, SDK rows, correction lineage and freshness shall match the human ledger.
- R14 — WHEN a page is disclosed, `HasMore` shall be true exactly when `NextCursor` exists.
- R14 — WHEN a prior validator is presented, an authorized read shall return the page without an HTTP ETag or 304.

## Implementation Notes

The reader and SDK handler share page-size limits while preserving the original cursor scope. The delegated route and successful results use the same projection name. Only a disclosed fresh page with a snapshot ID carries metadata. The host checks access and publication for each request. The [SDK guide](../../../../../docs/project-capture-to-ledger.md#read-the-ledger-through-the-private-sdk) explains how to follow a filtered empty page.

Debug/source and Release/package builds passed with zero warnings and errors. The six Debug suites passed 4,179 tests with eight existing infrastructure and performance skips. All 67 configuration cases, six package validations and seven consumers passed.

The Release verification passed four Server catalog and 55 integration cases. The composed catalog test verified both discovery modes. The signed Project workflow covered human parity, correction paging, scope changes, pending delivery, recovery and cursor invalidation. The size, freshness, reassignment, comment-policy and refusal tests covered the remaining matrix cases. The independent EventStore controller and catalog checks passed all nine cases, including a prior validator and a mismatched projection. This is local evidence only. Keep live admission and deployed qualification open.

After the review fix, the signed oversized-cursor regression passed. The full verification above passed again on the final files. No findings remain deferred.

## Plan Change Log

## Review Triage Log

Quick review found one medium issue, zero high, zero low, zero false and zero uncertain findings.

| Verdict | Route | Evidence and action |
|---|---|---|
| Medium | Patch | The ledger trims the period for matching but includes its full value in the cursor scope. EventStore encodes the scope without a length limit and rejects cursors above 4,096 characters on decode. Withhold an SDK page with an oversized continuation and exercise the real signed query with a padded matching period. |

## Design Notes

Compute the effective size once by the reader's rule without changing the request used for cursor scope. Use the existing opaque `ExportSnapshotId` for `ProjectionVersion`. Keep totals and validators unset.

## Verification

Use `run-with-temp` for disposable jobs. Follow `docs/ci-cd.md` for matching Debug/source restore and build, all six test executables individually, configuration probes and isolated package checks for all seven consumers. Require passing active tests and record existing skips.

Separately build `references/Hexalith.EventStore/tests/Hexalith.EventStore.Server.Tests` in Debug and run its executable twice using `-method Hexalith.EventStore.Server.Tests.Controllers.QueriesControllerTests.Submit_UntaggedReadWhileProjectionAdvances_DoesNotAttachLaterValidator` and `-class Hexalith.EventStore.Server.Tests.Routing.CatalogQueryResponseBoundaryTests`. Verify conditional rereads and mismatched projection refusal independently of public ingress.

## Code Review

### 2026-12-25

> **Code review complete.** 0 `decision-needed`, 2 `patch`, 0 `defer`, 0 rejected.

- [x] [Review][Patch] Enforce `QueryPolicyLimits.MaxCursorLength` in shared `ProjectionBackedApprovedTimeLedgerReader` to restore human/SDK parity, avoid misleading `Accepted` logs, and test human refusal parity [src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ProjectionBackedApprovedTimeLedgerReader.cs:134]
- [x] [Review][Patch] Document sort order (`SortBy` and `SortDirection`) as invariant across continuation reads in step 3 of the SDK guide [docs/project-capture-to-ledger.md:114]

**Rejected:** None.

### Local acceptance decision

Story 6.11 and [DW-205](../../../deferred-work.md#dw-205-carry-approved-ledger-lifecycle-and-paging-through-the-sdk-gateway) passed local verification and standalone code review on 2026-12-25 (PR #6, merged as `78b5ef7`, with review patches landed on `main` in `f7ad804` and zero deferred findings). `QueryApprovedTimeLedger` is declared as a projection query for `approved-time-ledger` on the existing delegated route, preserving all 18 route identities and keeping public ingress closed. Shared reader and handler checks enforce page-size and `QueryPolicyLimits.MaxCursorLength` bounds, return projection and paging metadata only for disclosed fresh pages with snapshot evidence, omit HTTP cache validators, re-evaluate caller scope and comment publication on every read, and retain opaque refusals on failure.

This is local acceptance only. Repeat [DW-201](../../../deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) split-owner preparation after the updated `QueryApprovedTimeLedger` catalog declaration. Preserve the Platform 4.14 staging hold, keep Stories 3.6, 3.7 and 6.8 blocked in progress, keep Epic 5 in progress, and keep the launch verdict at **FAIL** in [launch readiness](../../../../../docs/launch-readiness.md).
