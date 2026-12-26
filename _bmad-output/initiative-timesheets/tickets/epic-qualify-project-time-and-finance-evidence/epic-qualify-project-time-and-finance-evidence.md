---
type: "epic"
title: "Qualify Project Time and Finance Evidence"
parent: "initiative-timesheets"
covers: ["R1", "R2", "R4", "R5", "R6", "R7", "R8", "R9", "R12", "R13", "R18", "R19", "R21", "R22", "R23"]
status: "in-progress"
sources: ["_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md", "_bmad-output/initiative-timesheets/archive-v6/epics.md"]
companions: ["_bmad-output/initiative-timesheets/architecture/architecture.md", "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md"]
---

# Qualify Project Time and Finance Evidence

## Description

Follow-up to the v2.1.1 audit. Stories 6.1–6.9 need new evidence from their stated boundaries. Story 6.10 covers the period recovery decision adopted on November 21. [November 21 correction](../../sprint-change-proposal-2026-11-21/sprint-change-proposal-2026-11-21.md)

The [November 20 change proposal](../../sprint-change-proposal-2026-11-20/sprint-change-proposal-2026-11-20.md) records priority, dependencies and owners.

## Outcome

Verify trusted comment disclosure, one complete ledger version, and a matching durable receipt before finance delivery.

## Requirements

- R1 (parent R1): A Contributor can create a Time Entry with date, positive duration, exactly one Project or Work Target Reference, Activity Type, comment, Billable Flag, Contributor Party ID, and initial Approval State; creation emits a durable event and queryable projection, with human/external durations recorded in whole minutes.
- R2 (parent R2): Timesheets verifies the Project or Work reference before recording a Draft and again at submission and approval. A protected write, including Draft capture, requires fresh evidence that the target is valid and authorized for this tenant. Store stable IDs and minimal correlation metadata only.
- R3 (parent R4): A Contributor can submit Draft Time Entries for approval individually or in a Timesheet Period; submission records submitter, timestamp, scope, validates required fields/reference/activity/comment policy, and supports correction/resubmission of rejected entries without losing rejection history.
- R4 (parent R5): An Approver can approve or reject submitted Time Entries with policy-governed reasons; approval makes entries eligible for the Approved-Time Ledger, rejection records approver metadata and reason, and self-approval is denied by default unless policy allows it.
- R5 (parent R6): Approved Time Entries are locked from direct mutation; direct edits are rejected, and changes must be expressed through additive corrections that preserve original approval evidence and can be included or excluded from reporting through query options.
- R6 (parent R7): A Contributor can submit a weekly or monthly Timesheet Period scoped to one Contributor, one Tenant, and one period; an Approver can approve or reject that period while preserving the included Time Entry IDs and grouped review evidence.
- R7 (parent R8): Timesheets distinguishes entry Approval State from period Approval State so mixed entry states remain visible, period approval does not flatten entry history, and rejected entries can be corrected/resubmitted without rebuilding the whole period.
- R8 (parent R9): Timesheets resolves approver authority through fail-closed tenant and Project/Work context, using Tenants membership/roles and Project/Work approver projections with exact role precedence left to architecture/policy.
- R9 (parent R12): Every Time Entry is attributed to a Contributor Party ID and can distinguish internal, external, and AI-agent contribution without storing Party personal data; display data is hydrated at read time.
- R10 (parent R13): External contributors can submit or confirm Time Entries through an API surface without becoming full internal users, while still using tenant-scoped authorization, valid Party references, and the normal approval/correction/reference-validation/audit workflow.
- R11 (parent R18): Timesheets maintains a rebuildable Approved-Time Ledger. Authorized rows expose time and approval facts and correction lineage. A direct read exposes comments only when the row projection policy explicitly permits them.
- R12 (parent R19): Authorized finance consumers export approved billable evidence at a single complete ledger version. Comments require both trusted tenant and row policy. Release no CSV bytes or rows without a verified matching durable receipt. Export excludes rates, invoice totals, payroll, taxes, and revenue recognition.
- R13 (parent R21): Timesheets persists all Time Entry, Timesheet Period, Activity Type, approval, rejection, and correction state changes through Hexalith.EventStore, with replayable aggregates/projections and domain rejections represented through Hexalith-compatible rejection patterns.
- R14 (parent R22): Timesheets exposes REST/SDK command and query contracts plus FrontComposer-compatible metadata for internal UI, API clients, automation, and downstream consumers; contracts must not accept server-controlled tenant/user/authorization context or expose EventStore internals. Rendering and browser/accessibility evidence belong to a consuming FrontComposer host; no Timesheets UI project is permitted.
- R15 (parent R23): Timesheets keeps sibling responsibilities outside its boundary by storing only Project IDs, Work IDs, Party IDs, tenant scope, and approval/correction facts, while excluding project planning, work lifecycle, identity/profile, tenant membership, invoicing, payroll, and rate-card ownership.

## Constraints

- Keep unavailable defaults fail-closed, finance output evidence-only, and deployment ownership with the release composition. No new topology or standalone Timesheets UI.

## Done when

- Verify trusted comment disclosure, one complete ledger version, and a matching durable receipt before finance delivery.
- Verify workload-authenticated confirmation, bounded readback, and supported independent and composed package discovery.
- Qualify the deployed Project workflow after restart and rebuild, including cross-tenant negatives.
- Prove ledger-fold parity and measure cost. Prove period completion is withheld until durable owner effects are complete.

## Boundaries

- Keep the initiative-wide authority and persistence limits. The approved PRD and launch classifications govern scope.

## References

- parent — [Timesheets initiative](../../initiative-timesheets.md#requirements)
- prd — [Feature requirements](../../prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md#5-features)
- architecture — [Timesheets architecture](../../architecture/architecture.md)
- tracking — [Historical v6 story requirements](../../archive-v6/epics.md)

## Notes

- Retrospective: optional in v6. No report was recorded.
- Qualification sequence and owners are recorded in the [November 20 change proposal](../../sprint-change-proposal-2026-11-20/sprint-change-proposal-2026-11-20.md).
- Decision: 2026-12-17. Keep Story 6.8 (deployed Project capture-to-ledger) in progress. The Platform Release owner must provide the installed, digest-verified release and approved `project-staging` target. The Tenant owner must authorize the enrolled tenant and Project and the distinct second-tenant existing-state fixture, with Legal sign-off on evidence policy. Platform Story 4.14 staging foundation is held. Launch remains **FAIL** pending recorded deployed evidence. [Platform operator handoff](../../../../references/Hexalith.Platform/eng/timesheets-deployment/story-6-8-operator-handoff.md#owner-inputs-pending) · [Platform staging sequence](https://github.com/Hexalith/Hexalith.Platform/blob/d21fac2ee9d0deb44c1b8661245dfce62f34286d/_bmad-output/initiative-platform/tickets/epic-publish-retained-releases-and-run-the-isolated-staging-environment/staging-sequence.md#story-414-archive-qualification)
- Decision: 2026-12-18. Keep Story 6.8 (deployed Project capture-to-ledger) in progress. [Platform Story 4.14 remains on hold](https://github.com/Hexalith/Hexalith.Platform/blob/bc330998126d606a33fc94f9d2941ff2bc3a47a1/_bmad-output/initiative-platform/tickets/epic-publish-retained-releases-and-run-the-isolated-staging-environment/decision-record-s414-archive-negative-feasibility.md#conditions-for-reopening-offline-review) pending evidence that privileged changes cannot bypass controls and that recovery preserves independent audit history. Application authority remains withheld. Keep Project ingress closed pending target-bound catalog, opening and withdrawal evidence and explicit approval. Require separately authorized restart and rebuild, ledger parity, populated-comment suppression and unchanged second-tenant state at each checkpoint. [Operator evidence requirements](../../../../references/Hexalith.Platform/eng/timesheets-deployment/story-6-8-operator-handoff.md#authorized-qualification-and-evidence)
- Decision: 2026-12-19. Accept [Story 6.2 durable finance receipts](tickets/story-require-a-durable-audit-before-delivering-finance-output-plan.md#acceptance-decision) locally, including redacted-row validation. Stories 6.1–6.3 now cover disclosure, receipt and snapshot checks locally. [Installed finance delivery](../../../../docs/launch-readiness.md#launch-scope-classification) remains unfinished. Story 6.8 still requires separate deployed Project evidence.
- Decision: 2026-12-25. Draft [6.11 · SDK ledger freshness and paging](tickets/story-return-ledger-freshness-and-paging-to-authorized-sdk-callers.md) after the completed Project query in 6.7. [DW-205](../../deferred-work.md#dw-205-carry-approved-ledger-lifecycle-and-paging-through-the-sdk-gateway) can use the existing EventStore contract without a shared validator. Local verification needs neither live AppHost admission nor deployed Project qualification. Keep 6.8 blocked in progress and retain its separate provenance and latency checks.
- Decision: 2026-12-25. Accept [6.11 · SDK ledger freshness and paging](tickets/story-return-ledger-freshness-and-paging-to-authorized-sdk-callers-result.md#local-acceptance-decision) and [DW-205](../../deferred-work.md#dw-205-carry-approved-ledger-lifecycle-and-paging-through-the-sdk-gateway) locally after PR #6 (`78b5ef7`) and standalone code review patches (`f7ad804`) landed with zero deferred findings. Repeat [DW-201](../../deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) split-owner preparation for the updated `QueryApprovedTimeLedger` catalog declaration. Keep Epic 6 and Story 6.8 blocked in progress under the Platform 4.14 staging hold, retain 6.8's separate provenance and latency checks, and keep launch **FAIL**.
- Decision: 2026-12-26. Reconcile local closure of [DW-201 · split-owner AppHost admission](../../deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) after PR #7 (`1f56900`: `run-dindwddu` and `run-6qrl6zij`, both exit 0), completing the post-6.11 `QueryApprovedTimeLedger` split-owner check. No unblocked Epic 6 stories remain. Park Epic 6 on hold with Story 6.8 blocked in progress under the Platform 4.14 staging hold, retain 6.8's separate provenance (DW-203) and latency (DW-204) checks, and keep launch **FAIL**.
