---
type: migration
title: "Timesheets BMad Method v6 to v7 migration"
status: done
created: 2026-12-04
---

# Timesheets BMad Method v6 to v7 migration

Approved by Jerome on 2026-12-04T20:55+01:00. This migration affects BMad records only. The launch verdict remains **FAIL**.

## Decisions and inventory

| Decision | Recorded answer and reason |
| --- | --- |
| Source folders | Use `_bmad-output/planning-artifacts/` (31 files) and `_bmad-output/implementation-artifacts/` (6,755 files). No additional source was named. `_bmad-output/story-automator/` (13 files) was also inventoried. |
| Repository and grouping | Keep the local store at `_bmad-output/` in this repository. All six epics and planning runs concern one Timesheets initiative. No separate history, workspace move, external tracker, or store configuration. |
| Dates and versions | Preserve all dated or numbered documents. Keep the dated architecture validation run distinct from the authoritative spine, with a router in the run folder. |
| Active work | Carry Stories 3.6, 3.7, and 6.8 forward as `in-progress` and Story 6.9 as `in-review`. Do not wait for deployed acceptance, treat a completed build increment as whole-story completion, or promote a review to done. |
| Unstarted work | Fold unstarted records into ticket entries and archive the originals. Story 6.10 already has no numbered record, so it remains entry-only without an invented plan. |
| Standalone work | Keep unnumbered standalone specs as direct build inputs at current paths. Do not create backlog stories or epics for them. |
| Sealed evidence | Preserve all 6,480 files under `implementation-artifacts/evidence/` at their exact paths and bytes. Git attributes, packet manifests, and repository docs depend on that location. |

Detection matched both v6 tracking files, dated PRD, brief and UX folders, and numbered v6 build specs. There is no existing active initiative, v7 preview tree, `stories.yaml` spec bundle, or pre-release `spec-*/.memlog.md` pair. Only Method migration 1 applies. The installer config and scoped overrides resolve the sources above.

The ignored backup at `.v6-v7-migration-backup-20261204-2003/` contains all 94 `_bmad/` files and all 6,799 `_bmad-output/` files. Every file was verified byte for byte. It will never be staged, moved, or edited. Git baseline `a40dde014ec083084358e6751a7729d0e5b5beb7` is clean in migration scope. The pre-existing edits in `AGENTS.md`, `CLAUDE.md`, `.github/copilot-instructions.md`, and `docs/ci-cd.md` are excluded from migration edits, staging, and commits.

## Target layout and moves

Paths in this section are relative to `_bmad-output/` unless described otherwise.

```text
initiative-timesheets/
  initiative-timesheets.md
  prd-timesheets-2026-06-18/
  brief-timesheets-2026-06-18/
  architecture/
  architecture-timesheets-2026-11-21/
  ux-timesheets-2026-06-18/
  tickets/tickets.toml
  tickets/<epic-slug>/<epic-slug>.md
  tickets/<epic-slug>/tickets/tickets.toml
  tickets/<epic-slug>/tickets/story-<slug>-plan.md
  archive-v6/
backlog/.gitkeep
archive/.gitkeep
migration-v6-v7/migration-v6-v7.md
implementation-artifacts/evidence/  # unchanged in place
```

| Source under the legacy planning or implementation folder | Destination under `initiative-timesheets/` |
| --- | --- |
| `epics.md`, `sprint-status.yaml`, `epic-(3, 5, 6)-context.md` | `archive-v6/`, original basenames and bytes. |
| `prds/prd-timesheets-2026-06-18/` | Move all files as a unit to `prd-timesheets-2026-06-18/`. Rename `prd.md` to `prd-timesheets-2026-06-18.md` and fill only missing required metadata. |
| `briefs/brief-timesheets-2026-06-18/` | Move all files as a unit to `brief-timesheets-2026-06-18/`. Rename `brief.md` to `brief-timesheets-2026-06-18.md` and fill only missing required metadata. |
| `architecture.md` | `architecture/architecture.md`, the authoritative spine. Preserve decisions and anchors. |
| `architecture/architecture-timesheets-2026-11-21/` | Move the HTML report, Markdown report, and memlog as a unit to `architecture-timesheets-2026-11-21/`. Add the same-named Markdown router pointing to reports, memlog, and spine. |
| `ux-designs/ux-timesheets-2026-06-18/` | Move all files as a unit to `ux-timesheets-2026-06-18/`. Keep `DESIGN.md`, `EXPERIENCE.md`, and `.decision-log.md`. Add the same-named Markdown router. |
| `implementation-readiness-report-*.md`, `sprint-change-proposal-*.md` | Keep each dated document in a folder named for its stem with the original filename. Do not discard or combine versions. |
| `phase-2-continuation-2026-06-20.md`, `phase-3-continuation-2026-06-20.md` | Initiative root, preserving both and rebasing only live paths as needed. |
| Seven `epic-<N>-retro-*.md` reports | One live `<epic-slug>-retrospective.md` in each of Epics 1–5, retaining dated contributions and evidenced verdicts. Keep all seven originals under `archive-v6/`. Epic 6 has no report and stays optional. |
| `deferred-work.md` | Initiative root. Preserve the ledger and rebase live paths where needed. Keep `deferred-work-archive.md` in place. |
| Seven `tests/<N>-<M>-test-summary.md` files | `tickets/<epic-slug>/tests/` based on the story number, preserving claims and rebasing only live links. |
| `tests/test-summary.md` | Initiative `tests/test-summary.md` as the project-wide summary. |
| Numbered build records | Use the story map below. Move secondary records to `archive-v6/` with their original basenames and bytes. |

Use `git mv` for tracked source moves. Preserve sidecars, dates, and headings. New envelopes and routers use current BMad conventions. Do not write epic story leaf files.

## Epic completion criteria

The initiative carries the 23 numbered FRs from the PRD in order as `R1` through `R23`. Use the epics' FR coverage map and explicit acceptance trace to assign the local epic `R` lines. Keep cross-cutting NFR, UX, authorization, privacy, tenancy, persistence, runtime, and rollout obligations in constraints, done checks, references, or relevant story criteria. Preserve source ownership and waivers. Write only sourced dependencies, including 6.8 on 6.7. Do not infer prerequisites from ordering or treat every historical reference as a gate.

These completion checks restate existing obligations. Approval confirms the mapping and wording. It does not imply any new acceptance.

| Epic | v6 state retained | Proposed completion checks |
| --- | --- | --- |
| 1 · `epic-trusted-time-capture-and-activity-governance` | `done` | Tenant-scoped capture and governance validate targets and contributors, preserve history through EventStore, expose contract and composer metadata, and keep measured evidence and any wire-path waiver explicit. |
| 2 · `epic-submission-approval-period-review-and-corrections` | `done` | Individual and period submission and review enforce authority, preserve rejection and correction lineage, keep entry and period state independent, and block direct approved-entry edits. |
| 3 · `epic-external-contributor-confirmation` | `in-progress` | Authorized API and scoped magic links confirm or adjust the intended entry, invalid requests disclose nothing, and deployed authority, continuity, shared rebuild, and ingress privacy are qualified where still open. |
| 4 · `epic-approved-time-ledger-reporting-and-finance-export` | `done` | Queries and reports are scoped and freshness-aware, the ledger is rebuildable, corrections reconcile, AI metrics retain their units, and finance output adheres to the authorized evidence contract. |
| 5 · `epic-release-readiness-verification` | `in-progress` | Publish launch classification and owner decisions, reconcile package currency, and use the owning Works checkout. The three closed stories do not make this epic done. |
| 6 · `epic-qualify-project-time-and-finance-evidence` | `in-progress` | Qualify finance disclosure, audit and snapshot behavior, workload confirmation, package discovery, and the deployed Project workflow. Keep separate ledger-fold and period-recovery acceptance checks. |

## Story entry and plan mapping

Each row becomes one entry in the corresponding epic's `tickets/tickets.toml`. Retain the numeric story ID and exact v6 tracker key as `v6_key`. Restate intent in `description`, extract `verify` from the acceptance criteria, trace `covers` through epic local requirements, and retain sourced risk and human involvement. Preserve the original criteria, history, and findings in its primary plan. Archive secondary originals after retaining their distinct criteria and history in `Prior builds` with provenance. The primary is the highest numbered build revision, or the latest relevant Git commit if none is numbered. Prefer the canonical story slug for a timestamp tie.

A live plan receives `ticket`, a supported build `type`, mapped `status`, and trustworthy `baseline_revision` if available. A recorded, verifiable `baseline_commit` can supply the equivalent. Never substitute today's HEAD. The whole-story status comes from the sprint tracker. The completed increments in 3.6, 6.8 and 6.9 do not close their remaining deployed, qualification, or review obligations. Story 6.1 gets a minimal `done` plan that explicitly notes the missing numbered build record. Story 6.10 retains its complete criteria in the entry without a plan.

| Epic.entry | Entry title | Exact v6 key | v7 status | v7 plan basename | Primary v6 build record |
| --- | --- | --- | --- | --- | --- |
| 1.1 | Set Up Initial Timesheets Project from Hexalith Module Scaffold | `1-1-set-up-initial-timesheets-project-from-hexalith-module-scaff` | `done` | `story-set-up-initial-timesheets-project-from-hexalith-module-scaffold-plan.md` | `1-1-set-up-initial-timesheets-project-from-hexalith-module-scaffold.md` |
| 1.2 | Enforce Tenant and Resource Authorization Gates | `1-2-enforce-tenant-and-resource-authorization-gates` | `done` | `story-enforce-tenant-and-resource-authorization-gates-plan.md` | `1-2-enforce-tenant-and-resource-authorization-gates.md` |
| 1.3 | Publish Time Capture API Contracts and FrontComposer Metadata | `1-3-publish-time-capture-api-contracts-and-frontcomposer-metadat` | `done` | `story-publish-time-capture-api-contracts-and-frontcomposer-metadata-plan.md` | `1-3-publish-time-capture-api-contracts-and-frontcomposer-metadata.md` |
| 1.4 | Establish Evidence Retention and Comment Sensitivity Policy | `1-4-establish-evidence-retention-and-comment-sensitivity-policy` | `done` | `story-establish-evidence-retention-and-comment-sensitivity-policy-plan.md` | `1-4-establish-evidence-retention-and-comment-sensitivity-policy.md` |
| 1.5 | Configure Tenant Activity Types | `1-5-configure-tenant-activity-types` | `done` | `story-configure-tenant-activity-types-plan.md` | `1-5-configure-tenant-activity-types.md` |
| 1.6 | Configure Project Activity Types | `1-6-configure-project-activity-types` | `done` | `story-configure-project-activity-types-plan.md` | `1-6-configure-project-activity-types.md` |
| 1.7 | Record Draft Time Entry Against Project or Work | `1-7-record-draft-time-entry-against-project-or-work` | `done` | `story-record-draft-time-entry-against-project-or-work-plan.md` | `1-7-record-draft-time-entry-against-project-or-work.md` |
| 1.8 | Display Time Entry Evidence from Read Models | `1-8-display-time-entry-evidence-from-read-models` | `done` | `story-display-time-entry-evidence-from-read-models-plan.md` | `1-8-display-time-entry-evidence-from-read-models.md` |
| 1.9 | Project AI-Assisted Time Capture Metrics | `1-9-project-ai-assisted-time-capture-metrics` | `done` | `story-project-ai-assisted-time-capture-metrics-plan.md` | `1-9-project-ai-assisted-time-capture-metrics.md` |
| 1.10 | Implement Work Reference Validation Adapter | `1-10-implement-work-reference-validation-adapter` | `done` | `story-implement-work-reference-validation-adapter-plan.md` | `1-10-implement-work-reference-validation-adapter.md` |
| 1.11 | Add Command Performance Evidence for Capture and Governance Paths | `1-11-add-command-performance-evidence-for-capture-and-governance` | `done` | `story-add-command-performance-evidence-for-capture-and-governance-paths-plan.md` | `1-11-add-command-performance-evidence-for-capture-and-governance-paths.md` |
| 2.1 | Submit Draft Time Entries for Approval | `2-1-submit-draft-time-entries-for-approval` | `done` | `story-submit-draft-time-entries-for-approval-plan.md` | `2-1-submit-draft-time-entries-for-approval.md` |
| 2.2 | Enforce Timesheet Approval Authority Policy | `2-2-enforce-timesheet-approval-authority-policy` | `done` | `story-enforce-timesheet-approval-authority-policy-plan.md` | `2-2-enforce-timesheet-approval-authority-policy.md` |
| 2.3 | Approve or Reject Submitted Time Entries | `2-3-approve-or-reject-submitted-time-entries` | `done` | `story-approve-or-reject-submitted-time-entries-plan.md` | `2-3-approve-or-reject-submitted-time-entries.md` |
| 2.4 | Correct Rejected Entries for Resubmission | `2-4-correct-rejected-entries-for-resubmission` | `done` | `story-correct-rejected-entries-for-resubmission-plan.md` | `2-4-correct-rejected-entries-for-resubmission.md` |
| 2.5 | Enforce Approved Entry Locking | `2-5-enforce-approved-entry-locking` | `done` | `story-enforce-approved-entry-locking-plan.md` | `2-5-enforce-approved-entry-locking.md` |
| 2.6 | Add Approved Entry Corrections | `2-6-add-approved-entry-corrections` | `done` | `story-add-approved-entry-corrections-plan.md` | `2-6-add-approved-entry-corrections.md` |
| 2.7 | Submit Timesheet Periods | `2-7-submit-timesheet-periods` | `done` | `story-submit-timesheet-periods-plan.md` | `2-7-submit-timesheet-periods.md` |
| 2.8 | Approve or Reject Timesheet Periods | `2-8-approve-or-reject-timesheet-periods` | `done` | `story-approve-or-reject-timesheet-periods-plan.md` | `2-8-approve-or-reject-timesheet-periods.md` |
| 3.1 | Expose External Contributor Confirmation API | `3-1-expose-external-contributor-confirmation-api` | `done` | `story-expose-external-contributor-confirmation-api-plan.md` | `3-1-expose-external-contributor-confirmation-api.md` |
| 3.2 | Issue Scoped Magic-Link Confirmation Capabilities | `3-2-issue-scoped-magic-link-confirmation-capabilities` | `done` | `story-issue-scoped-magic-link-confirmation-capabilities-plan.md` | `3-2-issue-scoped-magic-link-confirmation-capabilities.md` |
| 3.3 | Confirm Time Through Magic Link | `3-3-confirm-time-through-magic-link` | `done` | `story-confirm-time-through-magic-link-plan.md` | `3-3-confirm-time-through-magic-link.md` |
| 3.4 | Adjust Time Through Magic Link | `3-4-adjust-time-through-magic-link` | `done` | `story-adjust-time-through-magic-link-plan.md` | `3-4-adjust-time-through-magic-link.md` |
| 3.5 | Reject Invalid Confirmation Links Without Resource Disclosure | `3-5-reject-invalid-confirmation-links-without-resource-disclosur` | `done` | `story-reject-invalid-confirmation-links-without-resource-disclosure-plan.md` | `3-5-reject-invalid-confirmation-links-without-resource-disclosure.md` |
| 3.6 | Implement EventStore-Backed Magic-Link State Loading | `3-6-implement-eventstore-backed-magic-link-state-loading` | `in-progress` | `story-implement-eventstore-backed-magic-link-state-loading-plan.md` | `spec-3-6-implement-eventstore-backed-magic-link-state-loading-23.md` |
| 3.7 | Prove Magic-Link No-Disclosure at the HTTP Boundary | `3-7-prove-magic-link-no-disclosure-at-the-http-boundary` | `in-progress` | `story-prove-magic-link-no-disclosure-at-the-http-boundary-plan.md` | `3-7-prove-magic-link-no-disclosure-at-the-http-boundary.md` |
| 4.1 | Query Time Entries from Rebuildable Read Models | `4-1-query-time-entries-from-rebuildable-read-models` | `done` | `story-query-time-entries-from-rebuildable-read-models-plan.md` | `4-1-query-time-entries-from-rebuildable-read-models.md` |
| 4.2 | Project Approved Time Ledger from Domain Events | `4-2-project-approved-time-ledger-from-domain-events` | `done` | `story-project-approved-time-ledger-from-domain-events-plan.md` | `4-2-project-approved-time-ledger-from-domain-events.md` |
| 4.3 | Produce Project and Work Actual-Time Reports | `4-3-produce-project-and-work-actual-time-reports` | `done` | `story-produce-project-and-work-actual-time-reports-plan.md` | `4-3-produce-project-and-work-actual-time-reports.md` |
| 4.4 | Surface AI Effort Reporting | `4-4-surface-ai-effort-reporting` | `done` | `story-surface-ai-effort-reporting-plan.md` | `4-4-surface-ai-effort-reporting.md` |
| 4.5 | Generate Finance Export from Approved Ledger | `4-5-generate-finance-export-from-approved-ledger` | `done` | `story-generate-finance-export-from-approved-ledger-plan.md` | `4-5-generate-finance-export-from-approved-ledger.md` |
| 4.6 | Verify Finance Export Evidence and Audit Trail | `4-6-verify-finance-export-evidence-and-audit-trail` | `done` | `story-verify-finance-export-evidence-and-audit-trail-plan.md` | `4-6-verify-finance-export-evidence-and-audit-trail.md` |
| 4.7 | Surface Timesheets Dashboard Overview | `4-7-surface-timesheets-dashboard-overview` | `done` | `story-surface-timesheets-dashboard-overview-plan.md` | `4-7-surface-timesheets-dashboard-overview.md` |
| 4.8 | Implement Works Planned-Effort Reporting Adapter | `4-8-implement-works-planned-effort-reporting-adapter` | `done` | `story-implement-works-planned-effort-reporting-adapter-plan.md` | `4-8-implement-works-planned-effort-reporting-adapter.md` |
| 4.9 | Resolve and Implement Approved Export Preview Behavior | `4-9-resolve-and-implement-approved-export-preview-behavior` | `done` | `story-resolve-and-implement-approved-export-preview-behavior-plan.md` | `4-9-resolve-and-implement-approved-export-preview-behavior.md` |
| 4.10 | Add Report, Export, and Dashboard Performance Evidence | `4-10-add-report-export-and-dashboard-performance-evidence` | `done` | `story-add-report-export-and-dashboard-performance-evidence-plan.md` | `4-10-add-report-export-and-dashboard-performance-evidence.md` |
| 5.1 | Final Launch-Readiness Gate and Documentation Sync | `5-1-final-launch-readiness-gate-and-documentation-sync` | `done` | `story-final-launch-readiness-gate-and-documentation-sync-plan.md` | `5-1-final-launch-readiness-gate-and-documentation-sync.md` |
| 5.2 | Reconcile Package Currency and Platform Dependency Versions | `5-2-reconcile-package-currency-and-platform-dependency-versions` | `done` | `story-reconcile-package-currency-and-platform-dependency-versions-plan.md` | `spec-5-2-reconcile-package-currency-and-platform-dependency-versions-2.md` |
| 5.3 | Consume the Umbrella-Owned Hexalith.Works Checkout | `5-3-consume-the-umbrella-owned-hexalith-works-checkout` | `done` | `story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md` | `spec-5-3-consume-umbrella-owned-hexalith-works-checkout.md` |
| 6.1 | Enforce export comment policy on every representation | `6-1-enforce-export-comment-policy-on-every-representation` | `done` | `story-enforce-export-comment-policy-on-every-representation-plan.md` | No numbered record |
| 6.2 | Require a durable audit before delivering finance output | `6-2-require-a-durable-audit-before-delivering-finance-output` | `done` | `story-require-a-durable-audit-before-delivering-finance-output-plan.md` | `spec-6-2-durable-finance-export-receipt.md` |
| 6.3 | Read one complete ledger snapshot per export | `6-3-read-one-complete-ledger-snapshot-per-export` | `done` | `story-read-one-complete-ledger-snapshot-per-export-plan.md` | `spec-6-3-complete-ledger-snapshot.md` |
| 6.4 | Persist workload-authenticated external confirmation | `6-4-persist-workload-authenticated-external-confirmation` | `done` | `story-persist-workload-authenticated-external-confirmation-plan.md` | `spec-6-4-persist-workload-authenticated-external-confirmation.md` |
| 6.5 | Bound external recording readback and report uncertainty | `6-5-bound-external-recording-readback-and-report-uncertainty` | `done` | `story-bound-external-recording-readback-and-report-uncertainty-plan.md` | `spec-6-5-bound-external-recording-readback-and-report-uncertainty.md` |
| 6.6 | Support independent and composed route discovery | `6-6-support-independent-and-composed-route-discovery` | `done` | `story-support-independent-and-composed-route-discovery-plan.md` | `spec-6-6-support-independent-and-composed-route-discovery.md` |
| 6.7 | Wire one Project capture-to-ledger workflow | `6-7-wire-one-project-capture-to-ledger-workflow` | `done` | `story-wire-one-project-capture-to-ledger-workflow-plan.md` | `spec-6-7-wire-one-project-capture-to-ledger-workflow.md` |
| 6.8 | Qualify the deployed Project workflow | `6-8-qualify-the-deployed-project-workflow` | `in-progress` | `story-qualify-the-deployed-project-workflow-plan.md` | `spec-6-8-qualify-the-deployed-project-workflow-2.md` |
| 6.9 | Reduce repeated ledger folds while preserving evidence | `6-9-reduce-repeated-ledger-folds-while-preserving-evidence` | `in-review` | `story-reduce-repeated-ledger-folds-while-preserving-evidence-plan.md` | `spec-6-9-reduce-repeated-ledger-folds-while-preserving-evidence.md` |
| 6.10 | Recover interrupted period submissions and reviews | `6-10-recover-interrupted-period-submissions-and-reviews` | `backlog` | Entry only | No numbered record |

Expected totals are **44 done, 3 in progress, 1 in review, and 1 entry-only backlog**. Expect 48 live plans and 57 archived secondary numbered records.

<details>
<summary>Exact secondary build records to archive</summary>

**Story 1.10**

- `1-10-works-reference-validation-adapter-behavior.md`

**Story 3.6**

- `3-6-implement-eventstore-backed-magic-link-state-loading.md`
- `3-6-resume-checkpoint.md`
- `spec-3-6-aspire-route-catalog-live-qualification.md`
- `spec-3-6-close-current-review-patches.md`
- `spec-3-6-close-remaining-acceptance-gaps.md`
- `spec-3-6-complete-live-magic-link-acceptance.md`
- `spec-3-6-deployment-authority-runtime-continuation.md`
- `spec-3-6-durable-magic-link-submission.md`
- `spec-3-6-eventstore-route-catalog-composition.md`
- `spec-3-6-fixture-process-exit.md`
- `spec-3-6-fresh-40-offline-recovery-packet.md`
- `spec-3-6-harden-live-dapr-fixture-startup.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-10.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-11.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-12.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-13.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-14.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-15.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-16.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-17.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-18.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-19.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-2.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-20.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-21.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-22.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-3.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-4.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-5.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-7.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-8.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading-9.md`
- `spec-3-6-implement-eventstore-backed-magic-link-state-loading.md`
- `spec-3-6-isolate-live-dapr-fixture-storage.md`
- `spec-3-6-live-host-catalog-freshness.md`
- `spec-3-6-loader-fold-integrity.md`
- `spec-3-6-local-aspire-dapr-topology.md`
- `spec-3-6-materialize-magic-link-read-models.md`
- `spec-3-6-migrate-v1-magic-link-index-to-v7.md`
- `spec-3-6-native-enrollment-execution-bindings.md`
- `spec-3-6-native-measurement-adapter.md`
- `spec-3-6-obtain-current-source-isolated-live-magic-link-proof.md`
- `spec-3-6-projection-write-and-fold-correctness.md`
- `spec-3-6-repair-nu1506-msbuild-package-versions.md`
- `spec-3-6-restore-current-apphost-graph.md`
- `spec-3-6-restore-public-capability-routes.md`
- `spec-3-6-resume-private-route-catalog-qualification.md`
- `spec-3-6-review-hardening.md`
- `spec-3-6-unblock-isolated-peer-transport.md`

**Story 4.8**

- `4-8-works-planned-effort-reporting-adapter-behavior.md`

**Story 4.9**

- `4-9-approved-export-preview-behavior.md`

**Story 5.1**

- `spec-5-1-final-launch-readiness-gate-and-documentation-sync.md`

**Story 5.2**

- `5-2-reconcile-package-currency-and-platform-dependency-versions.md`
- `spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`

**Story 6.8**

- `spec-6-8-qualify-the-deployed-project-workflow.md`

</details>

## Files left in place

- `implementation-artifacts/evidence/**` remains untouched, including manifest inputs, sealed bytes, and generated binaries. The backup enumerates every file.
- `implementation-artifacts/tests/**` other than the eight named test summaries remains intact. These diagnostic packets, checksums, and companion reports work as sets and are referenced by repository docs and historical build records.
- Other implementation files not named by the move table or numbered build map stay in place. This includes standalone build specs, the historical deferred-work archive, raw review notes, and investigation or handoff documents.
- `story-automator/**` remains in place as historical automation records. No TEA migration, BMad setup, deployment, or product changes are in scope.

## Paths, configuration, and local history

1. With approval, keep the current commit as the clean migration-scope baseline and checkpoint the approved plan locally. Make Conventional Commits after nonempty migration stages with the repository's commit validation and exact migration paths. Do not stage the backup, private settings, unrelated existing edits, or submodule gitlinks. Do not push. Record no-change stages as such.
2. Move the planning material and create the initiative envelope, ticket tree, live plans, and retrospectives. Archive the tracking originals and prior records unchanged. Neither spec-folder conversion applies. Move the deferred-work ledger and named test summaries.
3. Rewrite live paths within the moved material, including relative links, anchors, `sources`, `inputDocuments`, and companions. Preserve the targets, including explicit historical destinations. Keep archive originals and files left in place unchanged. Report pre-existing dead links separately and do not accept new dead links within migrated live material.
4. Add `active_initiative = "initiative-timesheets"` under `[core]` in `_bmad/custom/config.user.toml`, preserving personal overrides. Output does not change and no configured module-owned output folder moves with planning. Leave the installer-owned files and the v6 source answers alone. The read-only cleanup report found no retired PO customization keys. Raw `--clean` would delete tracked legacy configuration and rewrite the source keys, beyond this migration's narrower scope, so do not run it.
5. Do not edit documents outside the store. Record references to moved paths as a follow-up for the repository owner. Links to the evidence and retained implementation files still resolve. URLs to explicit Git revisions remain historical.

<details>
<summary>Outside-store legacy path references by file and line</summary>

Matches can be unchanged evidence paths, paths to moved records, historical links, or generic examples. Inspect against the move table and final target map, without doing a bulk prefix replacement.

- `.agents/skills/bmad-loop-resolve/SKILL.md` — 36, 225
- `.agents/skills/bmad-spec/SKILL.md` — 158
- `.agents/skills/bmad-tea-test-design/steps-c/step-01-detect-mode.md` — 75
- `.agents/skills/bmad-workflow-builder/assets/sample-customize-product-brief.toml` — 27
- `.claude/skills/bmad-spec/SKILL.md` — 158
- `.claude/skills/bmad-workflow-builder/assets/sample-customize-product-brief.toml` — 27
- `.gitattributes` — 2, 3, 4
- `.github/copilot-instructions.md` — 72
- `AGENTS.md` — 72
- `CLAUDE.md` — 72
- `README.md` — 42, 130, 132
- `docs/ci-cd.md` — 27, 28, 364
- `docs/deployed-magic-link-2026-10-17.md` — 10, 134, 163
- `docs/deployed-magic-link-acceptance.md` — 64, 65, 110
- `docs/deployed-magic-link-platform-candidate-recheck.md` — 5, 17, 36, 71, 93, 126, 141, 181, 248, 249, 294, 352, 425, 475, 569, 582, 597, 678, 691
- `docs/deployed-magic-link-qualification-handoff.md` — 23, 44, 90
- `docs/launch-readiness.md` — 16, 23, 37, 41, 47, 49, 53, 55, 57, 59, 61, 63, 67, 69, 71, 75, 76, 77, 78, 79, 80, 81, 82, 84, 86, 88, 92, 98, 100, 104, 108, 116, 117, 118, 119, 121, 122, 123, 127, 128, 129, 130, 133, 138, 139, 140, 141, 145, 151, 168, 170, 172, 175, 177, 183, 185, 293, 308, 329, 345, 526, 545, 581, 598, 609, 623, 635, 650, 667, 684, 689, 969, 971, 989, 993, 994, 1017, 1048, 1056, 1065, 1076, 1087, 1098, 1109, 1120, 1131, 1142, 1153, 1155, 1157, 1158, 1161, 1163, 1172, 1174, 1176, 1178, 1179, 1182, 1184, 1191, 1198, 1207, 1214, 1221, 1228, 1235, 1244, 1253, 1260, 1262
- `docs/local-magic-link-dapr-proof.md` — 38, 88, 300, 312, 1125
- `docs/performance-evidence.md` — 14

</details>

## Verification record

Completed on 2026-12-04T20:56+01:00. Commits are local only. Launch and deployed acceptance were not run and remain unchanged.

| Check | Expected proof | Result |
| --- | --- | --- |
| Source accounting | Compare the recursive snapshot to the final disposition map. Every file is present as a live item, archived original, or explicitly unchanged path. Hash archive and sealed evidence against the backup. | Pass. Checked all 6,893 snapshot files. Moved 155 tracked files, wrote 24 new artifacts, and retained 6,480 sealed evidence files at their original paths and SHA-256 digests. |
| Document shape | Verify run folders kept sidecars and dates, named main files or routers exist, and initiative, backlog, and archive roots exist with `.gitkeep` wherever otherwise empty. | Pass. All original run sidecars are accounted for. Main documents, routers, initiative, backlog, and archive roots exist. |
| Version retention | Verify each dated proposal, readiness report, and source run is still independently accessible. | Pass. Each dated proposal, readiness report, and run was preserved separately. |
| Ticket parser and parity | Run `uv run _bmad/method/scripts/tickets.py --project-root "$PWD" status _bmad-output/initiative-timesheets`. Confirm six epics and 49 entries, with mapped status totals and no separate backlog leaves. | Pass. Six epics and 49 entries: 44 done, 3 in progress, 1 in review, and 1 planned. No standalone backlog leaves. |
| Entry and plan lookup | Run `tickets.py` `find` for all 49 IDs. Verify 48 joined plans, entry-only 6.10, 57 archived secondary records, and no epic story leaves. | Pass. All 49 individual lookups succeeded. There are 48 joined plans, entry-only 6.10, and 57 archived secondary records. |
| Status, baselines, retrospectives | Verify supported types, unchanged scope and acceptance status, canonical retrospectives and evidence-backed verdicts. Record every missing trusted baseline. | Pass with historical baseline gaps listed below. Five combined retrospectives preserve all seven originals. None claims a new verdict. |
| Requirement trace | Run `tickets.py` `trace` and check every `covers` against the parent. Confirm all 23 FRs have traced entries. Verify explicit prerequisites resolve. | Pass. The installed trace reports clean across six epics and all 23 initiative FRs. The Story 6.8 prerequisite resolves to Story 6.7. |
| Pre-release specs | Recheck for the `spec-<slug>.md` plus `.memlog.md` folder shape. No fold is expected. If one is found, record companion and scoped CAP mappings according to the Method migration. | Not applicable. No conversion or pre-release fold shape exists, so there is no CAP mapping from a folded spec to check. |
| Path integrity | Check live internal and repository-relative references, preserving targets and anchors. Separate pre-existing dead links and inventory the external updates by file and line. | Pass for the migration. Checked 839 resolvable rendered paths and 64 retained anchors. Pre-existing issues and outside-store follow-up are recorded below. |
| Initiative and output selection | Resolve config with installed scripts. Confirm the personal active initiative and unchanged repo-local output folder. | Pass. The installed status command without an explicit initiative resolves the personal selection and reports the repository store. |
| Nested module config paths | Verify no configured module-owned output moved with the planning folder. | Pass. No module-owned output folder moved and installer-owned configuration is unchanged. |
| Git scope | Confirm a single repository owns the store, unrelated edits and submodule gitlinks are untouched, and staging/commits contain neither the backup nor personal setting. | Pass. One repository owns the store. User edits, gitlinks, backup, and private settings remain outside the migration commits. |
| Backup | Retain verified snapshot path and current ignore status. Confirm no commit includes it. | Pass. Snapshot intact and ignored at .v6-v7-migration-backup-20261204-2003. |
| Decisions and reporting | Record choices, status conflicts, unresolved references, baseline gaps, and all check results here before marking done. Recheck later Method migration detection and report next steps. | Pass. Approved scope, tracker choices, known gaps, and verification are recorded. The follow-on preview migration does not match the final layout. |

## Final notes

- No trustworthy primary baseline was found for 1.11, 2.3, 3.1, 3.3, 3.4, 3.6, 5.2, 6.1, 6.8. These plans have no inferred baseline. The archived records retain their original metadata.
- Backed-up and archived sources remain the historical record. The ignored backup can be removed by Jerome once satisfied.
- Method migration 2 for the v7 preview layout does not apply. Both initiative and epic indexes are already under their own tickets directories.
- Use Sofia (bmad-agent-po) to maintain the initiative and ticket tree. The next eligible story can be passed directly to bmad-build without pulling a leaf file. Use bmad-code-review for a historical plan, bmad-retrospective for an epic, and bmad-project-context for later repo instruction updates if desired.

### Pre-existing path and anchor observations

- Unresolved v6 path in _bmad-output/implementation-artifacts/3-6-implement-eventstore-backed-magic-link-state-loading.md — /home/administrator/hexalith-retirement-investigation-evidence/20261015t140709z-s427-expired-recovery-preparation/TIMESHEETS-REVIEWED-PACKET.md
- Unresolved v6 path in _bmad-output/implementation-artifacts/3-6-implement-eventstore-backed-magic-link-state-loading.md — …
- Unresolved v6 path in _bmad-output/implementation-artifacts/3-6-resume-checkpoint.md — /home/administrator/hexalith-retirement-investigation-evidence/20261015t140709z-s427-expired-recovery-preparation/TIMESHEETS-REVIEWED-PACKET.md
- Unresolved v6 path in _bmad-output/implementation-artifacts/spec-3-6-deployment-authority-runtime-continuation.md — ../../references/Hexalith.EventStore/_bmad-output/implementation-artifacts/evidence/6-4-historical-retirement-20261018/authority-overlay.json
- Anchor not found in the v6 target for _bmad-output/implementation-artifacts/3-6-implement-eventstore-backed-magic-link-state-loading.md — deferred-work.md#deferred-from-code-review-of-3-6-implement-eventstore-backed-magic-link-state-loading-2026-09-14
- Anchor not found in the v6 target for _bmad-output/implementation-artifacts/3-6-implement-eventstore-backed-magic-link-state-loading.md — deferred-work.md#deferred-from-code-review-of-spec-3-6-implement-eventstore-backed-magic-link-state-loading-8md-2026-10-04
- Anchor not found in the v6 target for _bmad-output/implementation-artifacts/3-6-implement-eventstore-backed-magic-link-state-loading.md — deferred-work.md#deferred-from-story-36-spec-15-verification-and-review-2026-10-08

### Outside-store files with references to relocated records

These files were not edited by the migration. Update current links separately as needed. Scope excludes pinned historical URLs and paths to preserved evidence.

- .github/copilot-instructions.md — lines 72
- AGENTS.md — lines 72
- CLAUDE.md — lines 72
- docs/deployed-magic-link-acceptance.md — lines 110
- docs/deployed-magic-link-platform-candidate-recheck.md — lines 582, 678
- docs/deployed-magic-link-qualification-handoff.md — lines 90
- docs/launch-readiness.md — lines 16, 37, 41, 71, 75, 76, 77, 78, 79, 80, 81, 82, 98, 116, 117, 118, 119, 122, 123, 127, 128, 129, 130, 133, 139, 140, 141, 145, 151, 172, 185, 526, 545, 581, 598, 609, 623, 635, 650, 667, 684, 689, 969, 971, 989, 993, 1017, 1056
- docs/local-magic-link-dapr-proof.md — lines 38, 88, 300, 312, 1125
- docs/performance-evidence.md — lines 14

### Local migration commits before the verification record

- b337573 — docs(bmad): checkpoint the approved Method v7 migration plan
- 6852de1 — docs(bmad): move planning artifacts into the Timesheets initiative
- 1e26763 — docs(bmad): move v6 tracking and build records into their v7 locations
- baa076b — docs(bmad): write the Timesheets v7 tickets and build plans
- b8e29b6 — docs(bmad): relocate the deferred work ledger and test summaries
- 1aa6ee3 — docs(bmad): rebase live references after the Method migration
