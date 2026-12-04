---
type: "epic"
title: "Trusted Time Capture & Activity Governance"
parent: "initiative-timesheets"
covers: ["R1", "R2", "R3", "R10", "R11", "R12", "R15", "R21", "R22", "R23"]
status: "done"
sources: ["_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md", "_bmad-output/initiative-timesheets/archive-v6/epics.md"]
companions: ["_bmad-output/initiative-timesheets/architecture/architecture.md", "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md"]
---

# Trusted Time Capture & Activity Governance

## Description

Users can record auditable time against Project or Work references for internal, external, and AI contributors, with Activity Type catalogs, Party attribution, reference validation, EventStore persistence, and module boundary enforcement in place.

## Outcome

Create authorized tenant-bound records against exactly one independently verified Project or Work target, including internal, external, and AI attribution.

## Requirements

- R1 (parent R1): A Contributor can create a Time Entry with date, positive duration, exactly one Project or Work Target Reference, Activity Type, comment, Billable Flag, Contributor Party ID, and initial Approval State; creation emits a durable event and queryable projection, with human/external durations recorded in whole minutes.
- R2 (parent R2): Timesheets verifies the Project or Work reference before recording a Draft and again at submission and approval. A protected write, including Draft capture, requires fresh evidence that the target is valid and authorized for this tenant. Store stable IDs and minimal correlation metadata only.
- R3 (parent R3): Timesheets preserves Time Entry history and correction lineage by emitting events for changes to entry facts or approval state, retaining original/correcting links, and preventing silent overwrite of approved entries.
- R4 (parent R10): Authorized users can manage tenant-level Activity Types with stable IDs, display labels, active/inactive state, optional billable-default metadata, historical reportability, and no historical fact rewrite when renamed.
- R5 (parent R11): Authorized users can manage project-level Activity Types scoped to a Project Reference and tenant; tenant-level types remain available unless the project explicitly restricts the catalog, and reports group by stable IDs rather than display labels.
- R6 (parent R12): Every Time Entry is attributed to a Contributor Party ID and can distinguish internal, external, and AI-agent contribution without storing Party personal data; display data is hydrated at read time.
- R7 (parent R15): AI-agent Contributors can attach AI Effort Metrics to Time Entries, including wall-clock execution time, model/tool runtime, billable effort, and provider-reported token consumption; missing provider metrics are represented as unavailable/unknown, not zero.
- R8 (parent R21): Timesheets persists all Time Entry, Timesheet Period, Activity Type, approval, rejection, and correction state changes through Hexalith.EventStore, with replayable aggregates/projections and domain rejections represented through Hexalith-compatible rejection patterns.
- R9 (parent R22): Timesheets exposes REST/SDK command and query contracts plus FrontComposer-compatible metadata for internal UI, API clients, automation, and downstream consumers; contracts must not accept server-controlled tenant/user/authorization context or expose EventStore internals. Rendering and browser/accessibility evidence belong to a consuming FrontComposer host; no Timesheets UI project is permitted.
- R10 (parent R23): Timesheets keeps sibling responsibilities outside its boundary by storing only Project IDs, Work IDs, Party IDs, tenant scope, and approval/correction facts, while excluding project planning, work lifecycle, identity/profile, tenant membership, invoicing, payroll, and rate-card ownership.

## Constraints

- Preserve the launch retention, privacy-safe telemetry, fail-closed authorization, and command performance evidence boundaries.

## Done when

- Create authorized tenant-bound records against exactly one independently verified Project or Work target, including internal, external, and AI attribution.
- Keep the activity catalogs reportable by stable ID and retain event-sourced evidence, including record history and references only.
- Expose API and consuming FrontComposer contracts with the documented privacy, accessibility, and command performance boundaries.

## Boundaries

- Keep the initiative-wide authority and persistence limits. The approved PRD and launch classifications govern scope.

## References

- parent — [Timesheets initiative](../../initiative-timesheets.md#requirements)
- prd — [Feature requirements](../../prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md#5-features)
- architecture — [Timesheets architecture](../../architecture/architecture.md)
- tracking — [Historical v6 story requirements](../../archive-v6/epics.md)

## Notes

- Retrospective: [combined v6 retrospective](epic-trusted-time-capture-and-activity-governance-retrospective.md). Original dated records are retained.
