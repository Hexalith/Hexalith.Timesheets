---
type: "epic"
title: "Submission, Approval, Period Review & Corrections"
parent: "initiative-timesheets"
covers: ["R3", "R4", "R5", "R6", "R7", "R8", "R9"]
status: "done"
sources: ["_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md", "_bmad-output/initiative-timesheets/archive-v6/epics.md"]
companions: ["_bmad-output/initiative-timesheets/architecture/architecture.md", "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md"]
---

# Submission, Approval, Period Review & Corrections

## Description

Contributors can submit entries and periods; approvers can approve or reject entries and periods; approved entries are locked from direct edit; corrections preserve evidence and lineage.

## Outcome

Submit entries individually or in a tenant-bound period, and enforce fail-closed approval authority.

## Requirements

- R1 (parent R3): Timesheets preserves Time Entry history and correction lineage by emitting events for changes to entry facts or approval state, retaining original/correcting links, and preventing silent overwrite of approved entries.
- R2 (parent R4): A Contributor can submit Draft Time Entries for approval individually or in a Timesheet Period; submission records submitter, timestamp, scope, validates required fields/reference/activity/comment policy, and supports correction/resubmission of rejected entries without losing rejection history.
- R3 (parent R5): An Approver can approve or reject submitted Time Entries with policy-governed reasons; approval makes entries eligible for the Approved-Time Ledger, rejection records approver metadata and reason, and self-approval is denied by default unless policy allows it.
- R4 (parent R6): Approved Time Entries are locked from direct mutation; direct edits are rejected, and changes must be expressed through additive corrections that preserve original approval evidence and can be included or excluded from reporting through query options.
- R5 (parent R7): A Contributor can submit a weekly or monthly Timesheet Period scoped to one Contributor, one Tenant, and one period; an Approver can approve or reject that period while preserving the included Time Entry IDs and grouped review evidence.
- R6 (parent R8): Timesheets distinguishes entry Approval State from period Approval State so mixed entry states remain visible, period approval does not flatten entry history, and rejected entries can be corrected/resubmitted without rebuilding the whole period.
- R7 (parent R9): Timesheets resolves approver authority through fail-closed tenant and Project/Work context, using Tenants membership/roles and Project/Work approver projections with exact role precedence left to architecture/policy.

## Constraints

- Preserve tenant isolation, append-only correction provenance, and explicit weekly/monthly time-zone policy.

## Done when

- Submit entries individually or in a tenant-bound period, and enforce fail-closed approval authority.
- Preserve rejection, correction, and resubmission evidence. Approved entries cannot be edited directly.
- Keep period and entry decisions separate, retaining the members and per-entry review evidence.

## Boundaries

- Keep the initiative-wide authority and persistence limits. The approved PRD and launch classifications govern scope.

## References

- parent — [Timesheets initiative](../../initiative-timesheets.md#requirements)
- prd — [Feature requirements](../../prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md#5-features)
- architecture — [Timesheets architecture](../../architecture/architecture.md)
- tracking — [Historical v6 story requirements](../../archive-v6/epics.md)

## Notes

- Retrospective: [combined v6 retrospective](epic-submission-approval-period-review-and-corrections-retrospective.md). Original dated records are retained.
