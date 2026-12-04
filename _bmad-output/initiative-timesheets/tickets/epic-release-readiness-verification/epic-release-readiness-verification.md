---
type: "epic"
title: "Release Readiness Verification"
parent: "initiative-timesheets"
covers: ["R21", "R22", "R23"]
status: "in-progress"
sources: ["_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md", "_bmad-output/initiative-timesheets/archive-v6/epics.md"]
companions: ["_bmad-output/initiative-timesheets/architecture/architecture.md", "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md"]
---

# Release Readiness Verification

## Description

The release owner verifies launch evidence, waivers, documentation consistency, and final gate status after feature-completion work has been implemented in the owning epics.

## Outcome

Publish source-backed launch classifications, named remediation owners, and explicit waivers without conflating story and launch acceptance.

## Requirements

- R1 (parent R21): Timesheets persists all Time Entry, Timesheet Period, Activity Type, approval, rejection, and correction state changes through Hexalith.EventStore, with replayable aggregates/projections and domain rejections represented through Hexalith-compatible rejection patterns.
- R2 (parent R22): Timesheets exposes REST/SDK command and query contracts plus FrontComposer-compatible metadata for internal UI, API clients, automation, and downstream consumers; contracts must not accept server-controlled tenant/user/authorization context or expose EventStore internals. Rendering and browser/accessibility evidence belong to a consuming FrontComposer host; no Timesheets UI project is permitted.
- R3 (parent R23): Timesheets keeps sibling responsibilities outside its boundary by storing only Project IDs, Work IDs, Party IDs, tenant scope, and approval/correction facts, while excluding project planning, work lifecycle, identity/profile, tenant membership, invoicing, payroll, and rate-card ownership.

## Constraints

- Use local source and packed consumer evidence at their own scope. Do not initialize nested submodules or treat package verification as deployed approval.

## Done when

- Publish source-backed launch classifications, named remediation owners, and explicit waivers without conflating story and launch acceptance.
- Document package currency and keep the Works dependency bound to its owning checkout.
- Require recorded release-owner evidence for any change from the currently failed release gate.

## Boundaries

- Keep the initiative-wide authority and persistence limits. The approved PRD and launch classifications govern scope.

## References

- parent — [Timesheets initiative](../../initiative-timesheets.md#requirements)
- prd — [Feature requirements](../../prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md#5-features)
- architecture — [Timesheets architecture](../../architecture/architecture.md)
- tracking — [Historical v6 story requirements](../../archive-v6/epics.md)

## Notes

- Retrospective: [combined v6 retrospective](epic-release-readiness-verification-retrospective.md). Original dated records are retained.
- The tracker retains this epic as in progress. Its three stories are done, and they did not close the product launch gate.
