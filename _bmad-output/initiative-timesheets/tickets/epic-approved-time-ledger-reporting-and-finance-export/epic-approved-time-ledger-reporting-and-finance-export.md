---
type: "epic"
title: "Approved Time Ledger, Reporting & Finance Export"
parent: "initiative-timesheets"
covers: ["R15", "R16", "R17", "R18", "R19", "R20", "R22", "R23"]
status: "done"
sources: ["_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md", "_bmad-output/initiative-timesheets/archive-v6/epics.md"]
companions: ["_bmad-output/initiative-timesheets/architecture/architecture.md", "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md"]
---

# Approved Time Ledger, Reporting & Finance Export

## Description

Authorized users can query time entries, report actual time by Project and Work, inspect AI effort separately from human/external effort, use a rebuildable Approved-Time Ledger, and export approved billable evidence with stable IDs and correction lineage.

## Outcome

Expose authorized operational queries with freshness, correction, and non-current state behavior.

## Requirements

- R1 (parent R15): AI-agent Contributors can attach AI Effort Metrics to Time Entries, including wall-clock execution time, model/tool runtime, billable effort, and provider-reported token consumption; missing provider metrics are represented as unavailable/unknown, not zero.
- R2 (parent R16): Authorized users can query Time Entries by Contributor, Project Reference, Work Reference, period, Activity Type, Billable Flag, Approval State, and source type, with tenant isolation, result-level authorization, inclusion/exclusion of non-current states, and projection freshness metadata.
- R3 (parent R17): Timesheets produces actual-time reports by Project and Work item, including planned-vs-actual comparison when Works supplies planned/estimated effort, without copying Project hierarchy or Work lifecycle state.
- R4 (parent R18): Timesheets maintains a rebuildable Approved-Time Ledger. Authorized rows expose time and approval facts and correction lineage. A direct read exposes comments only when the row projection policy explicitly permits them.
- R5 (parent R19): Authorized finance consumers export approved billable evidence at a single complete ledger version. Comments require both trusted tenant and row policy. Release no CSV bytes or rows without a verified matching durable receipt. Export excludes rates, invoice totals, payroll, taxes, and revenue recognition.
- R6 (parent R20): Reports show AI-agent effort separately from human/external effort while allowing combined views where meaningful; AI reports include wall-clock time, model/tool runtime, billable effort, token metrics, AI Party filters, and Work Reference filters without implying units are interchangeable.
- R7 (parent R22): Timesheets exposes REST/SDK command and query contracts plus FrontComposer-compatible metadata for internal UI, API clients, automation, and downstream consumers; contracts must not accept server-controlled tenant/user/authorization context or expose EventStore internals. Rendering and browser/accessibility evidence belong to a consuming FrontComposer host; no Timesheets UI project is permitted.
- R8 (parent R23): Timesheets keeps sibling responsibilities outside its boundary by storing only Project IDs, Work IDs, Party IDs, tenant scope, and approval/correction facts, while excluding project planning, work lifecycle, identity/profile, tenant membership, invoicing, payroll, and rate-card ownership.

## Constraints

- Keep projections rebuildable and privacy-scoped. The consuming FrontComposer host owns rendered UI and WCAG evidence.

## Done when

- Expose authorized operational queries with freshness, correction, and non-current state behavior.
- Rebuild the ledger and reconcile current and superseded rows. Keep report and AI effort units distinct.
- For authorized exports, honor disclosure, completeness, and audit boundaries. Record measured query performance and any remaining wire-path waiver.

## Boundaries

- Keep the initiative-wide authority and persistence limits. The approved PRD and launch classifications govern scope.

## References

- parent — [Timesheets initiative](../../initiative-timesheets.md#requirements)
- prd — [Feature requirements](../../prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md#5-features)
- architecture — [Timesheets architecture](../../architecture/architecture.md)
- tracking — [Historical v6 story requirements](../../archive-v6/epics.md)

## Notes

- Retrospective: [combined v6 retrospective](epic-approved-time-ledger-reporting-and-finance-export-retrospective.md). Original dated records are retained.
