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
- Decision: 2026-12-17. Keep deployed acceptance for Story 3.6 (EventStore-backed magic links) and Story 3.7 (HTTP no-disclosure) in progress. The Platform Release owner must bind the enrolled source to an observed running image digest on an approved staging target and confirm the authorized FR14 ingress and test scope before read-only inventory. Platform Story 4.14 staging foundation is held. Launch remains **FAIL** pending recorded deployed evidence. [Magic-link qualification handoff](../../../../docs/deployed-magic-link-qualification-handoff.md#bind-the-acceptance-run) · [Platform staging sequence](https://github.com/Hexalith/Hexalith.Platform/blob/d21fac2ee9d0deb44c1b8661245dfce62f34286d/_bmad-output/initiative-platform/tickets/epic-publish-retained-releases-and-run-the-isolated-staging-environment/staging-sequence.md#story-414-archive-qualification)
- Decision: 2026-12-18. Keep Stories 3.6 (EventStore-backed magic links) and 3.7 (HTTP no-disclosure) in progress. The Administrator [rejected the proposed archive for Platform Story 4.14](https://github.com/Hexalith/Hexalith.Platform/blob/bc330998126d606a33fc94f9d2941ff2bc3a47a1/_bmad-output/initiative-platform/tickets/epic-publish-retained-releases-and-run-the-isolated-staging-environment/decision-record-s414-archive-negative-feasibility.md#conditions-for-reopening-offline-review). Stage 1 and deployment remain on hold. The Project profile excludes magic links. Require separate approval for the four FR14 routes and retain distinct evidence for automatic delivery and timing, history continuity and shared rebuild, and refusal privacy across ingress, sidecar and application.

### Local verification during the deployment hold

- Decision: 2026-12-19. Follow the [requested order](../../deferred-work.md#work-during-the-deployment-hold) for three independent bugs. First protect replay from invalid timestamps, then prevent false recording success, then stop polling on definitive magic-link refusals. The last two use separate observers in the same service. Review their changes in order and rerun both sets of controls. Neither needs the other's result.
- Run local Debug/source regression tests against the affected Server, Projections or in-process HTTP boundaries. Reproduce the failure before correction and verify the full ticket matrix afterward. If current source already passes, record the revision, commands and sanitized results in the ticket instead of changing behavior. The reproduction steps record local results from disposable probes against the existing Debug Server binaries.
- Keep server-side authorization fail-closed, public contracts opaque and durable writes in EventStore. No AppHost, ServiceDefaults, topology, package or release changes. These tickets authorize no staging access, deployment or acceptance decision. Launch remains **FAIL**.
- Platform 4.14 staging remains on hold. Preserve the separate blocked, in-progress gates for [3.6 magic-link authority and continuity](../../../../docs/deployed-magic-link-qualification-handoff.md#evidence-required-for-each-deferral), [3.7 ingress privacy](#notes) and [6.8 deployed Project qualification](../epic-qualify-project-time-and-finance-evidence/epic-qualify-project-time-and-finance-evidence.md#notes). Project approval cannot authorize the four magic-link routes. All [launch classifications](../../../../docs/launch-readiness.md#launch-scope-classification), Tenant and Legal decisions and product acceptance stay independent.

### External contribution retries and owner history

- Decision: 2026-12-20. Follow the [deferred-work priority order](../../deferred-work.md#replay-contracts-on-2026-12-20). Start with 3.11 to prevent false success. The 7.0.1 repair contract supersedes the missing-status success controls in 3.9 and 6.5 only. Preserve their original plans and all explicit failure checks.
- Decision: 2026-12-20. Keep 3.12 blocked until EventStore supplies safe readmission for retained terminal outcomes. It consumes no output from the recording tickets. Schedule 3.13 after 3.11 because retained comments need the same completion check. The separate capability reader in 3.14 can proceed independently. Keep the [local verification limits](#local-verification-during-the-deployment-hold) for all four tickets.
- On 2026-12-24 the [EventStore package and source check](../../deferred-work.md#confirmation-retry-check-on-2026-12-24) still blocked Story 3.12.
- On 2026-12-25 [Story 3.12 and DW-195 passed local verification and review](tickets/story-retry-confirmation-after-a-retained-terminal-decision-plan.md#local-acceptance-decision) with EventStore 7.6.0 and matching source. Legacy no-ops and definitive denials stay closed. All deployment holds and the **FAIL** verdict remain in force.
