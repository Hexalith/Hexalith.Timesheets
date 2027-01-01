---
type: "initiative"
title: "Timesheets"
created: "2026-06-18"
status: "in-progress"
sources:
  - "_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md"
  - "_bmad-output/initiative-timesheets/sprint-change-proposal-2026-06-19/sprint-change-proposal-2026-06-19.md"
  - "_bmad-output/initiative-timesheets/sprint-change-proposal-2026-06-20/sprint-change-proposal-2026-06-20.md"
  - "_bmad-output/initiative-timesheets/sprint-change-proposal-2026-06-20-readiness-repair/sprint-change-proposal-2026-06-20-readiness-repair.md"
  - "_bmad-output/initiative-timesheets/sprint-change-proposal-2026-06-26/sprint-change-proposal-2026-06-26.md"
  - "_bmad-output/initiative-timesheets/sprint-change-proposal-2026-07-20/sprint-change-proposal-2026-07-20.md"
  - "_bmad-output/initiative-timesheets/sprint-change-proposal-2026-09-12/sprint-change-proposal-2026-09-12.md"
  - "_bmad-output/initiative-timesheets/sprint-change-proposal-2026-11-20/sprint-change-proposal-2026-11-20.md"
  - "_bmad-output/initiative-timesheets/sprint-change-proposal-2026-11-21/sprint-change-proposal-2026-11-21.md"
companions:
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md"
  - "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/DESIGN.md"
  - "_bmad-output/initiative-timesheets/implementation-readiness-report-2026-06-18/implementation-readiness-report-2026-06-18.md"
  - "_bmad-output/initiative-timesheets/implementation-readiness-report-2026-06-20/implementation-readiness-report-2026-06-20.md"
  - "_bmad-output/initiative-timesheets/architecture-timesheets-2026-11-21/architecture-timesheets-2026-11-21.md"
---

# Timesheets

## Description

Hexalith Timesheets owns tenant-scoped evidence of effort against a Project or Work item, including capture, review, confirmation, reporting, and finance export.

## Outcome

Contributors and approvers can record and reconcile trusted effort. Authorized finance consumers receive traceable approved evidence without importing sibling-domain state or accounting decisions.

## Requirements

- R1 (FR-1): A Contributor can create a Time Entry with date, positive duration, exactly one Project or Work Target Reference, Activity Type, comment, Billable Flag, Contributor Party ID, and initial Approval State; creation emits a durable event and queryable projection, with human/external durations recorded in whole minutes.
- R2 (FR-2): Timesheets verifies the Project or Work reference before recording a Draft and again at submission and approval. A protected write, including Draft capture, requires fresh evidence that the target is valid and authorized for this tenant. Store stable IDs and minimal correlation metadata only.
- R3 (FR-3): Timesheets preserves Time Entry history and correction lineage by emitting events for changes to entry facts or approval state, retaining original/correcting links, and preventing silent overwrite of approved entries.
- R4 (FR-4): A Contributor can submit Draft Time Entries for approval individually or in a Timesheet Period; submission records submitter, timestamp, scope, validates required fields/reference/activity/comment policy, and supports correction/resubmission of rejected entries without losing rejection history.
- R5 (FR-5): An Approver can approve or reject submitted Time Entries with policy-governed reasons; approval makes entries eligible for the Approved-Time Ledger, rejection records approver metadata and reason, and self-approval is denied by default unless policy allows it.
- R6 (FR-6): Approved Time Entries are locked from direct mutation; direct edits are rejected, and changes must be expressed through additive corrections that preserve original approval evidence and can be included or excluded from reporting through query options.
- R7 (FR-7): A Contributor can submit a weekly or monthly Timesheet Period scoped to one Contributor, one Tenant, and one period; an Approver can approve or reject that period while preserving the included Time Entry IDs and grouped review evidence.
- R8 (FR-8): Timesheets distinguishes entry Approval State from period Approval State so mixed entry states remain visible, period approval does not flatten entry history, and rejected entries can be corrected/resubmitted without rebuilding the whole period.
- R9 (FR-9): Timesheets resolves approver authority through fail-closed tenant and Project/Work context, using Tenants membership/roles and Project/Work approver projections with exact role precedence left to architecture/policy.
- R10 (FR-10): Authorized users can manage tenant-level Activity Types with stable IDs, display labels, active/inactive state, optional billable-default metadata, historical reportability, and no historical fact rewrite when renamed.
- R11 (FR-11): Authorized users can manage project-level Activity Types scoped to a Project Reference and tenant; tenant-level types remain available unless the project explicitly restricts the catalog, and reports group by stable IDs rather than display labels.
- R12 (FR-12): Every Time Entry is attributed to a Contributor Party ID and can distinguish internal, external, and AI-agent contribution without storing Party personal data; display data is hydrated at read time.
- R13 (FR-13): External contributors can submit or confirm Time Entries through an API surface without becoming full internal users, while still using tenant-scoped authorization, valid Party references, and the normal approval/correction/reference-validation/audit workflow.
- R14 (FR-14): External contributors can confirm or adjust a specific Time Entry through single-use, scoped, expiring Magic-Link Confirmation; invalid, expired, or already-used links reveal no tenant, Project, Work, Party, or Time Entry details.
- R15 (FR-15): AI-agent Contributors can attach AI Effort Metrics to Time Entries, including wall-clock execution time, model/tool runtime, billable effort, and provider-reported token consumption; missing provider metrics are represented as unavailable/unknown, not zero.
- R16 (FR-16): Authorized users can query Time Entries by Contributor, Project Reference, Work Reference, period, Activity Type, Billable Flag, Approval State, and source type, with tenant isolation, result-level authorization, inclusion/exclusion of non-current states, and projection freshness metadata.
- R17 (FR-17): Timesheets produces actual-time reports by Project and Work item, including planned-vs-actual comparison when Works supplies planned/estimated effort, without copying Project hierarchy or Work lifecycle state.
- R18 (FR-18): Timesheets maintains a rebuildable Approved-Time Ledger. Authorized rows expose time and approval facts and correction lineage. A direct read exposes comments only when the row projection policy explicitly permits them.
- R19 (FR-19): Authorized finance consumers export approved billable evidence at a single complete ledger version. Comments require both trusted tenant and row policy. Release no CSV bytes or rows without a verified matching durable receipt. Export excludes rates, invoice totals, payroll, taxes, and revenue recognition.
- R20 (FR-20): Reports show AI-agent effort separately from human/external effort while allowing combined views where meaningful; AI reports include wall-clock time, model/tool runtime, billable effort, token metrics, AI Party filters, and Work Reference filters without implying units are interchangeable.
- R21 (FR-21): Timesheets persists all Time Entry, Timesheet Period, Activity Type, approval, rejection, and correction state changes through Hexalith.EventStore, with replayable aggregates/projections and domain rejections represented through Hexalith-compatible rejection patterns.
- R22 (FR-22): Timesheets exposes REST/SDK command and query contracts plus FrontComposer-compatible metadata for internal UI, API clients, automation, and downstream consumers; contracts must not accept server-controlled tenant/user/authorization context or expose EventStore internals. Rendering and browser/accessibility evidence belong to a consuming FrontComposer host; no Timesheets UI project is permitted.
- R23 (FR-23): Timesheets keeps sibling responsibilities outside its boundary by storing only Project IDs, Work IDs, Party IDs, tenant scope, and approval/correction facts, while excluding project planning, work lifecycle, identity/profile, tenant membership, invoicing, payroll, and rate-card ownership.

## Constraints

- Tenant and resource authorization fails closed. Claims and supplied context are evidence, not authority.
- Use Hexalith.EventStore for durable authoritative evidence, with replayable projections and only stable sibling-domain identifiers.
- Keep privacy, retention, explanatory policy, accessibility, and distinct effort units as specified by the PRD. Render only in a consuming FrontComposer host.

## Done when

- Prove trusted capture across internal, external, and AI contributors with the source-specific evidence and authority rules.
- Verify complete approval and correction lineage, and retain separate grouped period evidence.
- Rebuild operational views and the ledger to equivalent authorized evidence and reconcile finance exports to one complete ledger version and matching durable receipts.
- Keep measured performance and launch classifications traceable. Record deployed operations, tenant policy and legal decisions, and product acceptance separately.

## Boundaries

- Projects, Works, Parties, and Tenants retain ownership of their source data. Timesheets does not own invoicing, rates, payroll, or rendered UI.
- BMad migration status records the planning migration only. The product launch verdict remains FAIL.

## References

- prd — [Timesheets PRD](prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md)
- architecture — [Timesheets architecture](architecture/architecture.md)
- design — [DESIGN](ux-timesheets-2026-06-18/DESIGN.md) and [EXPERIENCE](ux-timesheets-2026-06-18/EXPERIENCE.md)
- tracking — [v6 epic and story sources](archive-v6/epics.md) and [v6 sprint tracking](archive-v6/sprint-status.yaml)
- release — [launch readiness register](../../docs/launch-readiness.md)

### Planning decisions and review history

| Record | How it applies |
| --- | --- |
| [June 18 readiness](implementation-readiness-report-2026-06-18/implementation-readiness-report-2026-06-18.md) and [June 20 readiness](implementation-readiness-report-2026-06-20/implementation-readiness-report-2026-06-20.md) | Both assess earlier plans. The second review identified missing inputs and forward dependencies. Neither determines release readiness. |
| [June 19 policy decisions](sprint-change-proposal-2026-06-19/sprint-change-proposal-2026-06-19.md) | Use tenant-local periods and the retention baseline. Tenant and Legal still own the deployment decisions. |
| [June 20 integration plan](sprint-change-proposal-2026-06-20/sprint-change-proposal-2026-06-20.md) and [June 20 readiness repair](sprint-change-proposal-2026-06-20-readiness-repair/sprint-change-proposal-2026-06-20-readiness-repair.md) | The repair supersedes the earlier allocation. Feature teams implement integrations. Epic 5 verifies release evidence. |
| [June 26 package review](sprint-change-proposal-2026-06-26/sprint-change-proposal-2026-06-26.md) and [July 20 checkout decision](sprint-change-proposal-2026-07-20/sprint-change-proposal-2026-07-20.md) | Stories 5.2 and 5.3 cover package currency and Works checkout ownership. The October correction preserves explicit overrides, then prefers the root-declared checkout over a sibling. |
| [September 12 scope correction](sprint-change-proposal-2026-09-12/sprint-change-proposal-2026-09-12.md) | Keep server-side Activity Type governance, CSV v1 and sensitive comments. The consuming FrontComposer host owns rendering and accessibility. |
| [November 20 audit](sprint-change-proposal-2026-11-20/sprint-change-proposal-2026-11-20.md) and [November 21 acceptance criteria](sprint-change-proposal-2026-11-21/sprint-change-proposal-2026-11-21.md) | Epic 6 separates local finance, recording, Project and period recovery checks from deployed Project qualification. Stories 3.6 and 3.7 keep separate magic-link gates. |
| [November 21 architecture validation](architecture-timesheets-2026-11-21/architecture-timesheets-2026-11-21.md) | The [architecture decisions](architecture/architecture.md) incorporate all eight findings per the [review log](architecture-timesheets-2026-11-21/.memlog.md). The dated report describes the earlier revision. |

## Notes

- Decision: 2026-12-19. Retain the 23 approved requirements and existing story order. The [ticket tree](tickets/tickets.toml) tracks current work. The unfinished [June brief](brief-timesheets-2026-06-18/brief-timesheets-2026-06-18.md) and [v6 archive](archive-v6/epics.md) remain outside the active specification.
- Decision: 2026-12-19. Keep [magic-link persistence and privacy](tickets/epic-external-contributor-confirmation/epic-external-contributor-confirmation.md#notes) and [deployed Project qualification](tickets/epic-qualify-project-time-and-finance-evidence/epic-qualify-project-time-and-finance-evidence.md#notes) in progress under the staging hold. [Local follow-ups](deferred-work.md#work-during-the-deployment-hold) can proceed independently.
- Decision: 2026-12-20. Keep the approved requirements, architecture and completed plans. Add four [external contribution follow-ups](deferred-work.md#replay-contracts-on-2026-12-20) in Epic 3. EventStore 7.0.1 permits conditional recovery of successful recordings. Safe readmission of retained confirmation decisions still needs upstream support. No change to the Platform 4.14 hold, blocked in-progress Stories 3.6, 3.7 and 6.8, or the **FAIL** verdict.
- Decision: 2026-12-25. The [15 open findings](deferred-work.md#other-open-findings-on-2026-12-25) yield one draft follow-up for SDK ledger metadata in Epic 6. Keep the existing AppHost retry separate. EventStore owns submit status, and historical actor checks need certified evidence. Retain the approved requirements, completed plans, blocked Stories 3.6, 3.7 and 6.8, Platform 4.14 hold and launch **FAIL**.
- Decision: 2026-12-25. Close [6.11 · SDK ledger freshness and paging](tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-return-ledger-freshness-and-paging-to-authorized-sdk-callers-result.md#local-acceptance-decision) and [DW-205](deferred-work.md#dw-205-carry-approved-ledger-lifecycle-and-paging-through-the-sdk-gateway) locally after PR #6 (`78b5ef7`) and standalone code review patches (`f7ad804`) with zero deferred findings, leaving [14 open findings](deferred-work.md#other-open-findings-on-2026-12-25). Repeat [DW-201](deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) split-owner preparation for the updated `QueryApprovedTimeLedger` catalog declaration. Preserve the Platform 4.14 staging hold, blocked in-progress Stories 3.6, 3.7 and 6.8, in-progress Epic 5 and launch **FAIL**.
- Decision: 2026-12-26. Reconcile local closure of [DW-201 · split-owner AppHost admission](deferred-work.md#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) after PR #7 (`1f56900`: `run-dindwddu` and `run-6qrl6zij`, both exit 0, covering the updated `QueryApprovedTimeLedger` catalog declaration), leaving [13 open numbered findings](deferred-work.md#other-open-findings-on-2026-12-25) plus one upstream EventStore 7.6.0 teardown note and zero ready Timesheets stories. Re-verified Platform 4.14 staging (`HOLD`), Release/Tenant/Legal approvals, DW-199 history certification, and upstream EventStore DW-211 are unchanged. Park the Timesheets initiative on hold until an external prerequisite clears; keep approved requirements, completed plans, blocked in-progress Stories 3.6, 3.7 and 6.8, in-progress Epic 5 and launch **FAIL** unchanged.
- Decision: 2027-01-01. Close [DW-211](dw-211-result.md) after verifying EventStore 8.2.2 in both source and package builds. Twelve numbered findings remain open. Keep Stories 3.6, 3.7 and 6.8 blocked in progress under the Platform 4.14 hold. Launch remains **FAIL**.
