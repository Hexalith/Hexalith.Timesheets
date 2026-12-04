---
type: "epic"
title: "External Contributor Confirmation"
parent: "initiative-timesheets"
covers: ["R12", "R13", "R14", "R21", "R22"]
status: "in-progress"
sources: ["_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md", "_bmad-output/initiative-timesheets/archive-v6/epics.md"]
companions: ["_bmad-output/initiative-timesheets/architecture/architecture.md", "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md"]
---

# External Contributor Confirmation

## Description

External contributors can submit or confirm scoped time without becoming full internal users, using API-only submission and no-disclosure Magic-Link Confirmation.

## Outcome

Use tenant-bound authorized recording and scoped, expiring, single-use magic links for confirmation and adjustment.

## Requirements

- R1 (parent R12): Every Time Entry is attributed to a Contributor Party ID and can distinguish internal, external, and AI-agent contribution without storing Party personal data; display data is hydrated at read time.
- R2 (parent R13): External contributors can submit or confirm Time Entries through an API surface without becoming full internal users, while still using tenant-scoped authorization, valid Party references, and the normal approval/correction/reference-validation/audit workflow.
- R3 (parent R14): External contributors can confirm or adjust a specific Time Entry through single-use, scoped, expiring Magic-Link Confirmation; invalid, expired, or already-used links reveal no tenant, Project, Work, Party, or Time Entry details.
- R4 (parent R21): Timesheets persists all Time Entry, Timesheet Period, Activity Type, approval, rejection, and correction state changes through Hexalith.EventStore, with replayable aggregates/projections and domain rejections represented through Hexalith-compatible rejection patterns.
- R5 (parent R22): Timesheets exposes REST/SDK command and query contracts plus FrontComposer-compatible metadata for internal UI, API clients, automation, and downstream consumers; contracts must not accept server-controlled tenant/user/authorization context or expose EventStore internals. Rendering and browser/accessibility evidence belong to a consuming FrontComposer host; no Timesheets UI project is permitted.

## Constraints

- Treat tokens and caller assertions as evidence, enforce server-side authority, and separate local runs from deployed acceptance.

## Done when

- Use tenant-bound authorized recording and scoped, expiring, single-use magic links for confirmation and adjustment.
- Keep invalid, expired, used, unauthorized, or otherwise unavailable outcomes indistinguishable to callers.
- Qualify deployed authority, continuity, shared rebuild, and ingress privacy without treating historical local proof as deployed acceptance.

## Boundaries

- Keep the initiative-wide authority and persistence limits. The approved PRD and launch classifications govern scope.

## References

- parent — [Timesheets initiative](../../initiative-timesheets.md#requirements)
- prd — [Feature requirements](../../prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md#5-features)
- architecture — [Timesheets architecture](../../architecture/architecture.md)
- tracking — [Historical v6 story requirements](../../archive-v6/epics.md)

## Notes

- Retrospective: [combined v6 retrospective](epic-external-contributor-confirmation-retrospective.md). Original dated records are retained.
