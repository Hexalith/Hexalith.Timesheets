---
ticket: 1
status: "done"
type: "bugfix"
title: "Enforce export comment policy on every representation"
v6_key: "6-1-enforce-export-comment-policy-on-every-representation"
---

# Story 6.1 — Enforce export comment policy on every representation

The v6 sprint tracker records this story as done. No numbered v6 build record was found. This migrated plan preserves tracking and acceptance criteria, not new implementation evidence.

## Migrated story contract

- v7 acceptance status — done
- Verify — Check tenant and row policy across CSV, returned rows, and original and corrected values. Missing required policy withholds delivery.
- Epic requirements — R12
- Tracking — [unchanged v6 sprint tracker](../../../archive-v6/sprint-status.yaml)

As a tenant policy owner, I want sensitive comments disclosed only when the tenant and the individual row both allow finance export.

**Acceptance criteria**

- Resolve the tenant’s export policy from a trusted source. For a tenant permitting internal display but denying export, preview reports exclusion and generation omits text from CSV, serialized rows and nested original/corrected values. Preserve IDs and correction lineage.
- Exercise all four tenant/row allow and deny combinations, a missing policy and a mixed-policy result. A synthetic marker appears only in explicitly permitted values. Block the action when a required trust-bearing policy is unavailable. Preview produces no file or audit event.
- Compare direct and rebuilt ledger results for current, original and corrected comments with opposite permissions. Exercise host publication on and off and supported, missing and unknown server publication versions. Retain IDs and lineage. Export permission cannot restore withheld text.
- On a ready scope, report `Allowed` only if at least one published comment exists and every published value permits export. For mixed permissions report `Excluded` with “Comments are permitted for some values only.” The export stays ready. Check an empty set of comments and universal exclusion separately. Verify a missing required policy yields `PolicyRequired` for an authorized preview and an access denial yields no preview. [AD-7](../../../architecture/architecture.md#ad-7--release-finance-output-only-after-snapshot-and-receipt-verification-adopted)
