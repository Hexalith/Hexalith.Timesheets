---
epic: "epic-approved-time-ledger-reporting-and-finance-export"
title: "Approved Time Ledger, Reporting & Finance Export retrospective"
created: "2026-06-19"
---

# Approved Time Ledger, Reporting & Finance Export retrospective

These are historical v6 records. Retrospective completion does not close open product or deployment gates.

## Retrospective on 2026-06-19

[Unchanged v6 source](../../archive-v6/epic-4-retro-2026-06-19.md)

### Original metadata

~~~yaml
epic: 4
title: "Approved Time Ledger, Reporting & Finance Export"
project: timesheets
date: 2026-06-19
facilitator: Amelia
mode: YOLO
status: complete
~~~


# Epic 4 Retrospective: Approved Time Ledger, Reporting & Finance Export

## Epic Summary

Epic 4 delivered the read, reporting, approved-ledger, finance-export, and dashboard foundation for Timesheets.

- 7 of 7 stories completed.
- Operational users can query Time Entries by contributor, target, period/date range, Activity Type, billable state, approval state, correction state, contributor category, and source type.
- Approved-Time Ledger rows are rebuildable from domain events, preserve approval/correction lineage, expose projection freshness, and block export readiness when freshness or disclosure is insufficient.
- Project and Work actual-time reports roll up effort without copying Project hierarchy, Work lifecycle/planning state, Party personal data, or sibling-owned display state.
- AI effort reporting preserves human/external duration, AI wall-clock runtime, model/tool runtime, billable effort, and provider token counts as distinct units.
- Approved billable-time export generates deterministic CSV v1 evidence from disclosed fresh ledger rows and emits safe `ApprovedTimeExported` audit evidence without rates, invoices, payroll, taxes, or revenue-recognition data.
- Dashboard overview composes current-period state, pending actions, approval workload, report shortcuts, ledger readiness, export readiness, and projection statuses over existing query services.

Sprint status showed all Epic 4 story keys as `done`. The Epic 4 aggregate row still said `in-progress` before this retrospective, so this workflow corrected it to `done` and marked `epic-4-retrospective` as `done`.

## Participants

- Amelia (Developer): Facilitator and implementation synthesis.
- Alice (Product Owner): Product scope, export boundaries, dashboard readiness.
- Winston (Architect): EventStore, projection, reporting, export, and dashboard boundary review.
- Murat (Test Architect): Quality evidence, privacy, freshness, and no-disclosure review.
- Paige (Technical Writer): Documentation discrepancy review.
- Jerome (Project Lead): Represented by sprint status, story records, review notes, planning artifacts, and implementation artifacts in autonomous YOLO mode.

## What Went Well

Amelia (Developer): "Epic 4 built a coherent read-side stack. Query, ledger, reports, export, and dashboard all reuse typed contracts and disclosure services instead of raw EventStore streams."

Winston (Architect): "The strongest architectural result is consistency. Rebuildable projections, explicit freshness, fail-closed readers, and tenant-first plus row-level authorization appear across every story."

Murat (Test Architect): "The review loop worked. Each story recorded build results, direct xUnit fallback results, senior-review findings, and auto-fixes. The defects found were real and got covered by regression tests."

Alice (Product Owner): "Finance scope stayed disciplined. We shipped evidence export, not invoicing, payroll, rates, tax, or revenue recognition."

Paige (Technical Writer): "The story files captured implementation decisions honestly, including the VSTest socket fallback, performance lane reservation, unavailable defaults, and where preview/readiness behavior actually lives."

## Challenges

Amelia (Developer): "Projection and disclosure logic became repetitive. The team reduced some duplication with `ProjectionFreshnessMetadataMapper`, but report, ledger, export, and dashboard services still need careful local reasoning."

Winston (Architect): "Several implementation choices are safer than the original planning notes, but the docs needed to catch up. The Works planned-effort path remains an adapter boundary with an unavailable fail-closed default, not a live Works integration."

Murat (Test Architect): "Performance evidence is still intentionally reserved. We have good functional and deterministic proof, but no EventStore-backed latency evidence yet."

Alice (Product Owner): "The dashboard is metadata-driven and operational, which matches scope. It does mean richer UI behavior depends on FrontComposer rather than a Timesheets UI package."

Paige (Technical Writer): "README coverage lagged behind the implementation. That is now a recurring pattern after large epics."

## Previous Retrospective Follow-Through

Epic 3 committed several items that directly affected Epic 4:

| Epic 3 commitment | Epic 4 result | Evidence |
| --- | --- | --- |
| Keep confirmation separate from approval and ledger eligibility. | Completed. | Ledger/export derive from approved evidence and approval decisions, not contributor confirmation alone. |
| Keep finance/export surfaces free of tokens, hashes, capability material, and no-disclosure internals. | Completed. | Export rows and `ApprovedTimeExported` audit evidence exclude token/capability payloads, comments when policy excludes them, display labels, and raw EventStore data. |
| Decide ledger/export treatment for external and magic-link evidence metadata. | Completed within ledger/report/export scope. | Source type/contributor category and lineage are explicit, while confirmation remains provenance rather than approval. |
| Resolve carry-existing-approved-entry behavior before ledger/export eligibility depends on period approval state. | Avoided as a blocker. | Epic 4 export eligibility is based on approved ledger rows and freshness; period-level carry-forward behavior was not made implicit export authority. |
| Keep README and architecture notes aligned. | Needs continued discipline. | README and architecture required Epic 4 updates after implementation. |
| Implement or explicitly defer EventStore-backed magic-link loader. | Still deferred. | Epic 4 did not need the live magic-link loader for reporting/export/dashboard; the fail-closed loader remains documented. |

## Review Pattern Synthesis

The senior reviews found useful issues and turned them into local fixes:

- Story 4.1 established operational query contracts, degraded freshness, list projection behavior, fail-closed list readers, result-level authorization, and metadata. Review noted freshness-mapping duplication and missing `ActivityTypeScope` on query rows for later stories.
- Story 4.2 implemented the Approved-Time Ledger and retired freshness duplication with `ProjectionFreshnessMetadataMapper`. Review fixed export-readiness detail/flag coherence after row filtering and cleaned duplicated sort logic.
- Story 4.3 implemented Project/Work actual-time reports and Works planned-effort adapter boundaries. Review fixed activity-type scope grouping and added missing Works source reference-state metadata.
- Story 4.4 extended report models with AI metrics. Review fixed order-dependent provider token-availability rollup and documented the token-vocabulary architecture guard carve-out.
- Story 4.5 generated deterministic CSV v1 export from disclosed approved ledger rows and metadata-backed export actions.
- Story 4.6 added accepted-export audit evidence, deterministic CSV verification, formula-leading value safety, and explicit documentation that `PreviewApprovedTimeExport` has no dedicated server handler yet.
- Story 4.7 added dashboard overview composition. Review fixed capture shortcut gating, pending-correction count semantics, and brittle unresolved-authority string coupling.

The pattern is healthy: defects were mostly coherence, edge-case, and documentation issues rather than architectural reversals.

## Key Learnings

1. Freshness state must be computed from final disclosed data, not from a pre-filtered projection page.
2. Dashboard write shortcuts must not inherit read-projection freshness gates when the action itself is authority-gated elsewhere.
3. AI evidence needs typed units and availability state; provider token data is not duration, approval evidence, or finance value.
4. Export readiness must combine projection freshness, disclosed row count, billable filter policy, row authorization, and comment/export policy.
5. Fail-closed unavailable readers/providers are acceptable defaults only when docs and tests make their launch-readiness impact clear.
6. Metadata-backed UI descriptors can carry the operational surface, but README and architecture notes must describe what is implemented versus what remains generated/downstream behavior.
7. Story-review findings are valuable future context when they include exact behavioral fixes, not only approval summaries.

## Next Work Preparation

No Epic 5 definition exists in the planning artifacts. Preparation therefore focuses on launch-readiness and future planning inputs rather than a numbered next epic.

Critical preparation:

| Area | Owner | Completion condition |
| --- | --- | --- |
| Performance evidence | Murat | EventStore-backed command/report/export/dashboard latency evidence is gathered through the reserved performance lane with realistic persisted fixtures. |
| Works planned-effort integration | Winston | `IWorkPlannedEffortProvider` is backed by a Works-owned query/projection adapter or explicitly remains unavailable for launch. |
| Magic-link live loader | Winston | `IMagicLinkConfirmationCapabilityStateLoader` is backed by EventStore-capability and Time Entry folds, or launch notes keep live magic-link endpoints marked unavailable. |
| API surface decision | Alice + Winston | Decide whether `PreviewApprovedTimeExport` needs a dedicated server handler or remains a contract with readiness served by ledger query/export generation. |
| Documentation discipline | Paige | Root docs stay aligned with test coverage and implementation boundaries after each reporting/export/dashboard change. |

Parallel preparation:

| Area | Owner | Completion condition |
| --- | --- | --- |
| Query-service simplification | Amelia | Repeated freshness/readiness/disclosure patterns are factored only where it reduces real duplication without hiding policy decisions. |
| Dashboard count precision | Amelia + Murat | If total-count read models become available, dashboard summary counts stop depending on bounded page slices. |
| Launch-readiness acceptance | Alice | Stakeholder-facing claims distinguish functional proof, reserved performance proof, metadata-driven UI, and unavailable integration defaults. |

## Action Items

| Category | Action | Owner | Completion condition |
| --- | --- | --- | --- |
| Documentation | Update README coverage for Epic 4 operational query, ledger, reports, export, and dashboard tests. | Paige | README lists the implemented integration lanes and keeps the VSTest fallback guidance accurate. |
| Architecture | Update architecture notes for concrete Epic 4 implementation choices: dashboard composition, export audit evidence, preview handler status, and Works planned-effort adapter state. | Winston + Paige | Architecture no longer says decisions are required before Story 4.3 without noting the implemented fail-closed adapter. |
| Performance | Keep the performance evidence lane reserved but update wording so functional coverage is not understated. | Murat + Paige | `docs/performance-evidence.md` distinguishes functional Epic 4 proof from missing latency evidence. |
| Technical | Decide whether `PreviewApprovedTimeExport` receives a dedicated server handler. | Alice + Amelia | Consumers know whether preview is a first-class endpoint/service or a metadata contract served through ledger readiness. |
| Technical | Define the Works planned-effort adapter path. | Winston | Work reports can either resolve Works effort through a concrete adapter or clearly show unavailable planned-effort state. |
| Technical | Implement EventStore-backed magic-link state loading if live external confirmation endpoints are launch scope. | Winston + Amelia | Default host no longer relies on unavailable loader for live display/confirm/adjust. |
| Testing | Add realistic performance fixtures when infrastructure is available. | Murat | Reserved performance tests become executable launch evidence without slowing the fast baseline. |

## Critical Readiness Assessment

| Area | Assessment | Notes |
| --- | --- | --- |
| Story completion | Complete | All seven Epic 4 story keys are `done`. |
| Quality evidence | Strong functional evidence | Story records report clean restore/build and passing direct xUnit lanes; local VSTest remains blocked by socket permissions. |
| Deployment evidence | Not present | No production deployment artifact was found in Epic 4 records. |
| Stakeholder acceptance evidence | Story-record acceptance only | No separate stakeholder acceptance artifact was found. |
| Technical health | Suitable for launch-readiness planning with caveats | Core architecture held; performance evidence, Works planned effort, preview handler decision, and magic-link live loader remain explicit follow-ups. |
| Unresolved blockers | No code blocker for Epic 4 completion | Remaining items are launch-readiness and future-planning gaps, not unfinished Epic 4 stories. |

## Significant Discovery Assessment

No implementation learning requires rewriting Epic 4's completed scope. The plan was directionally sound, and the implementation stayed inside its module boundaries.

Significant non-blocking discoveries:

- `PreviewApprovedTimeExport` exists as a contract, but readiness currently comes from Approved-Time Ledger query output and export generation results; there is no dedicated server preview handler.
- Works planned-effort reporting is represented through an adapter and unavailable/default state, not a concrete Works integration.
- Dashboard counts compose bounded query results; this is acceptable for current overview behavior but not a substitute for total-count read models if product claims require exact workload totals.
- Performance evidence remains intentionally skipped until realistic EventStore-backed fixtures exist.
- Root README and architecture notes require updates after Epic 4 to avoid understating implemented coverage or overstating integration maturity.

Recommended response:

- Keep Epic 4 marked complete.
- Treat performance, Works adapter maturity, preview-handler decision, and magic-link loader as launch-readiness or future planning items.
- Keep finance/export language anchored in evidence, not invoice/payroll/rate/tax/revenue ownership.
- Keep dashboard behavior read-only and composed over existing disclosure services.

## Documentation Verification

The retrospective produced the following candidate documentation updates. Each item was checked against current source before editing.

| Document | Why reviewed | Verification result | Decision |
| --- | --- | --- | --- |
| `../../../../README.md` | Epic 4 added integration lanes not listed in root test coverage guidance. | Source/tests contain `OperationalTimeEntryQueryServiceIntegrationTests`, `ApprovedTimeLedgerQueryServiceIntegrationTests`, `ActualTimeReportQueryServiceIntegrationTests`, `ApprovedTimeExportIntegrationTests`, and `TimesheetsDashboardOverviewIntegrationTests`. README listed only earlier workflows plus external/magic-link coverage. | Update required. |
| `docs/performance-evidence.md` | Performance lane wording could understate current functional coverage. | `PerformanceEvidenceLaneTests` remains skipped; Architecture tests assert performance docs and reserved lane. Integration tests now include operational query, ledger, actual-time report, export, and dashboard functional coverage. | Update required. |
| `_bmad-output/initiative-timesheets/architecture/architecture.md` | Implementation created concrete Epic 4 boundaries and left some planned decisions in a different state. | Source confirms `TimesheetsDashboardOverviewQueryService`, `ApprovedTimeExportService`, `DomainEventApprovedTimeExportAuditRecorder`, `PreviewApprovedTimeExport` contract without dedicated handler, and fail-closed `UnavailableWorkPlannedEffortProvider`. | Update required. |
| `docs/boundary-decision-record.md` | Boundary ownership may have changed with reporting/export. | Current doc already says Timesheets owns approved-time ledger projections, reporting views, finance export evidence, audit decisions, and stable references only. Code matches. | No update. |
| `_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md` | FR16-FR20 and non-goals were checked against implementation. | PRD still matches: operational query, reports, Approved-Time Ledger, export without finance calculation, AI effort as separate units, and reference-only boundaries. | No update. |
| `src/Hexalith.Timesheets.Contracts/openapi/timesheets-capture-contracts.v1.json` | API documentation could have diverged from Epic 4 contracts. | The file is scoped as capture/contracts metadata rather than a comprehensive generated API list. Epic 4 query/export/dashboard contracts are covered by typed contracts and metadata catalog tests. | No update. |
| Configuration documentation | Checked for changed package/runtime/config assumptions. | Epic 4 added server services and fail-closed defaults through DI registration, but no package, runtime, AppHost, or environment configuration documentation changed. | No update. |

## Commitments

- Keep EventStore as the only authoritative persistence boundary.
- Keep projections rebuildable, idempotent, freshness-aware, and non-authoritative for writes.
- Keep result-level authorization and display hydration ordering intact across list, ledger, report, export, and dashboard surfaces.
- Keep AI units explicit and never convert token/runtime evidence into human hours or finance values.
- Keep finance export as evidence export only.
- Keep unavailable defaults honest in docs, tests, and launch-readiness claims.

## Closure

Amelia (Developer): "Epic 4 is complete from a story perspective. The read/report/export stack is coherent, and the remaining items are launch-readiness decisions rather than incomplete story work."

Winston (Architect): "The architecture held. The main next decision is how concrete we want external dependencies to become before launch: Works planned effort, magic-link loading, and export preview routing."

Murat (Test Architect): "Functional evidence is strong. The reserved performance lane is the clearest quality gap."

Alice (Product Owner): "The product boundary stayed clean: operational evidence, approved ledger, reporting, export, and dashboard without becoming finance or sibling-module ownership."

Paige (Technical Writer): "I updated the docs where code and docs diverged, and discarded the candidates that still matched implementation."
