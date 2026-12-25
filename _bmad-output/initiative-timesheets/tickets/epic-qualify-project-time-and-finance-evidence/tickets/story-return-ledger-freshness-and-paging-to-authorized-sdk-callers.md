---
id: 11
type: story
title: "Return ledger freshness and paging to authorized SDK callers"
parent: epic-qualify-project-time-and-finance-evidence
covers: [R11, R14]
context: [_bmad-output/initiative-timesheets/deferred-work.md, _bmad-output/initiative-timesheets/architecture/architecture.md, docs/project-capture-to-ledger.md, docs/ci-cd.md]
after: [7]
refined: true
hitl: false
risk: high
---

# Return ledger freshness and paging to authorized SDK callers

## Description

DW-205 lets an authorized caller follow the Project ledger from Story 6.7 through the private SDK query with trustworthy page and freshness information. Each read reflects the caller's current permissions.

## Requirements

- **R14 — Declaration** WHEN the host discovers `QueryApprovedTimeLedger`, the catalog shall declare a `projection` query for `approved-time-ledger` on the existing delegated domain route.
- **R11 — Evidence** WHEN the Project reader serves a verified current snapshot, the SDK result shall identify `approved-time-ledger` with `ProjectionBacked` provenance and `Current` lifecycle.
- **R11 — Unavailable evidence** IF the Project snapshot is missing, stale or degraded, THEN Timesheets shall withhold the page.
- **R14 — Paging** WHEN a page is disclosed, the SDK paging metadata shall describe its effective page size and exact continuation, including the end of the sequence.
- **R14 — Continuation** WHEN returning paging metadata, the SDK result shall set `HasMore` to true exactly when the page supplies a next cursor.
- **R11 — Disclosure** WHEN a caller repeats a read, Timesheets shall apply current access and publication policy to each current and historical value.
- **R14 — Conditional reads** WHEN returning a caller-specific page, the SDK result shall omit the HTTP cache validator.
- **R11 — Refusal** IF caller authority, scope or paging validation fails, THEN the query shall return the existing opaque refusal without page data or projection evidence.

## Invariants & Boundaries

Keep the internal workload route, delegated caller checks and all 18 route identities. Preserve the human ledger response, SDK payload, cursor scope and finance snapshot rules. Keep the storage ETag inside the snapshot calculation. Never infer projection health from a successful handler call or disclose a count of rows withheld from the caller.

## Verification

Use the composed local Project fixture with an approved entry and an additive correction. Compare the private SDK `POST /query` result with the human ledger for the same caller and filters. Check EventStore's handling of an untagged result separately. Public gateway access stays closed.

| Case | Input | Expected observation |
| --- | --- | --- |
| R11, R14 · Current evidence | Request superseded rows with page size one. Follow the cursor in the envelope, payload and matching pair. | Both pages identify the declared projection and current snapshot evidence. Rows, lineage and freshness match the human read. The first metadata cursor matches the payload exactly. The last page has no cursor and `HasMore` is false. |
| R14 · Limits | Omit the size, exceed the payload cap, then use an admitted envelope override. Include a filtered page with no disclosed rows and a valid continuation. | Metadata reflects the effective size (default 50, payload cap 500, gateway envelope limit 200). The empty page retains its cursor and `HasMore` is true. No invented totals. |
| R11, R14 · Repeat | Leave the snapshot unchanged. Switch from approver to contributor, then withdraw access. Present a prior validator during conditional response checks. | Each authorized result reflects only that caller's scope and comment permissions. No response ETag or HTTP 304. Withdrawal yields an opaque refusal. |
| R11, R14 · Refusal | Change tenant, actor or filters on a cursor, advance the snapshot, conflict on paging, omit delegation or make delivery pending or degraded. | No payload, continuation or claim of current evidence. A fresh authorized first page works after recovery. |
| R14 · Catalog | Compare discovery from both owner assemblies with discovery from the composed host alone. | Both report `QueryKind = projection` and `ProjectionType = approved-time-ledger` for the sole delegated query alongside 12 commands and five projections. A mismatched projection is refused. |

## References

- parent — [Project and finance evidence requirements](../epic-qualify-project-time-and-finance-evidence.md#requirements)
- finding — [DW-205, ledger SDK metadata and the EventStore contract](../../../deferred-work.md#dw-205-carry-approved-ledger-lifecycle-and-paging-through-the-sdk-gateway)
- architecture — [AD-2, authority](../../../architecture/architecture.md#ad-2--resolve-authority-at-the-operation-boundary-adopted), [AD-6, replay and freshness](../../../architecture/architecture.md#ad-6--rebuild-reports-from-attributable-evidence-adopted), [AD-7, disclosure](../../../architecture/architecture.md#ad-7--release-finance-output-only-after-snapshot-and-receipt-verification-adopted) and [AD-8, route ownership](../../../architecture/architecture.md#ad-8--enroll-only-receivers-installed-by-the-host-adopted)
- contract — [Project ledger entry points and paging](../../../../../docs/project-capture-to-ledger.md#entry-points) and [route discovery](../../../../../docs/ci-cd.md#single-assembly-composed-discovery-and-aspire-split-owner-hosts)

## Notes

- High risk because access can change while the ledger version stays fixed. Also compare populated comments on both sides of a correction before and after a policy change with the same actor and snapshot.
- Local acceptance covers the SDK response and catalog. Live AppHost admission and deployed Project qualification retain their own evidence requirements.
- Decision: 2026-12-25. Accepted locally after PR #6 (`78b5ef7`) and standalone code review patches (`f7ad804`) landed on `main` with zero deferred findings; see [local acceptance decision](story-return-ledger-freshness-and-paging-to-authorized-sdk-callers-result.md#local-acceptance-decision). Repeat [DW-201](../../../deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) split-owner preparation for the updated `QueryApprovedTimeLedger` catalog declaration.
