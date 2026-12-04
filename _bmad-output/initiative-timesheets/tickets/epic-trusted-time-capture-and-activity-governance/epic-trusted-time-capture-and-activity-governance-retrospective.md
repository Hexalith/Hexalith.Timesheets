---
epic: "epic-trusted-time-capture-and-activity-governance"
title: "Trusted Time Capture & Activity Governance retrospective"
created: "2026-06-19"
---

# Trusted Time Capture & Activity Governance retrospective

These are historical v6 records. Retrospective completion does not close open product or deployment gates.

## Retrospective on 2026-06-19

[Unchanged v6 source](../../archive-v6/epic-1-retro-2026-06-19.md)

### Original metadata

~~~yaml
epic: 1
title: "Trusted Time Capture & Activity Governance"
project: timesheets
date: 2026-06-19
facilitator: Amelia
mode: YOLO
status: complete
~~~


# Epic 1 Retrospective: Trusted Time Capture & Activity Governance

## Epic Summary

Epic 1 delivered the Timesheets foundation for trusted capture and activity governance:

- 9 of 9 stories completed.
- Time Entry capture works against exactly one Project or Work reference.
- Tenant and resource authorization gates fail closed before trusted work.
- Tenant and project Activity Type governance is modeled with stable IDs, active/inactive behavior, catalog restrictions, replay-safe projections, and FrontComposer metadata.
- Evidence retention and comment sensitivity policy vocabulary is in place, with fail-closed defaults for trust-bearing operations until policy is configured.
- Time Entry evidence read models expose source authority, event lineage, projection freshness, and read-time display hydration without copying sibling-owned data.
- AI-assisted Time Entry metrics preserve separate units for duration, wall-clock runtime, model/tool runtime, billable effort, source metadata, and token availability.
- Build validation passed with warnings as errors across the epic, and direct xUnit v3 test lanes were used where VSTest socket permissions blocked `dotnet test` in the sandbox.

Sprint status confirmed all Epic 1 story keys were `done` before this retrospective. No previous epic retrospective existed because this was Epic 1.

## Participants

- Amelia (Developer): Facilitator and implementation synthesis.
- Alice (Product Owner): Product readiness and Epic 2 dependency review.
- Winston (Architect): Boundary, EventStore, projection, and sibling-module alignment.
- Murat (Test Architect): Test evidence, review findings, and quality risks.
- Paige (Technical Writer): Documentation discrepancy review.
- Jerome (Project Lead): Represented by sprint status, story records, review notes, and implementation artifacts in autonomous YOLO mode.

## What Went Well

Amelia (Developer): "The epic produced a real executable foundation, not just contracts. The module now has `.slnx`, central package management, fail-closed server registration, metadata endpoints, aggregate decisions, projections, and focused test lanes."

Winston (Architect): "The architecture held. Timesheets stores stable Tenant, Party, Project, and Work references without copying sibling-owned state. EventStore remains the authority path, and projections stay rebuildable and non-authoritative."

Murat (Test Architect): "The review loop caught meaningful gaps before stories were marked done: orphaned host wiring, missing telemetry setup, dead vocabulary, incomplete File Lists, absent positive-path tests, and stale debug counts."

Alice (Product Owner): "The scope discipline was strong. Epic 1 did not drift into approval workflow, magic links, exports, reporting, or a custom UI project before the capture foundation was ready."

Paige (Technical Writer): "The stories preserved useful implementation evidence. The Dev Agent Records identify test commands, sandbox constraints, file lists, review findings, and remaining launch-readiness gaps."

## Challenges

Amelia (Developer): "Several stories initially had claims that were directionally correct but not executable enough. Reviews found orphaned paths, source-scan-only tests, and missing File List entries."

Murat (Test Architect): "The recurring quality pattern was not failed builds. It was verification depth: tests sometimes proved a shape existed but not that the real composed service used it."

Winston (Architect): "The current implementation is still adapter-seam heavy. Tenant, Project, Work, Party, EventStore, and hydration integrations are intentionally fail-closed or unavailable by default. Epic 2 must not mistake those seams for production integrations."

Alice (Product Owner): "Evidence and comment policy is deliberately fail-closed. That is correct for trust, but submission and approval stories must make policy setup explicit or positive paths will be blocked by default."

Paige (Technical Writer): "README test instructions lagged behind implementation reality. Story records consistently used direct xUnit v3 executables in this sandbox, and Story 1.9 added an executable integration workflow, but the README still described integration tests as only reserved."

## Key Learnings

1. Review must verify executable wiring, not only declared abstractions.
2. File Lists are quality evidence. They should be checked against actual source changes before story completion.
3. `dotnet test` is still the canonical CI-style command, but this workspace needs a documented direct xUnit fallback because VSTest opens blocked sockets in the current sandbox.
4. Fail-closed defaults are working as designed, but they increase the need for explicit test fixtures and configured policy/adapters in the next epic.
5. Projection behavior needs behavioral tests for replay ordering, idempotency, freshness, and disclosure, not only source scanning.
6. AI metrics must remain multi-unit evidence. The implementation correctly avoids converting token counts, runtime, or wall-clock values into human duration.
7. FrontComposer metadata is sufficient for Epic 1. A dedicated Timesheets UI project is still intentionally deferred.

## Review Pattern Synthesis

Across Epic 1, adversarial reviews repeatedly found medium-severity gaps that were fixed before approval:

- Story 1.1: host/server/service defaults were not wired; telemetry was not configured; Projections tests were initially source-scan only.
- Story 1.2: UI action authorization outcomes were declared but not produced; positive dispatch and composed fail-closed defaults needed tests.
- Story 1.3: duplicate lifecycle vocabulary was removed; metadata badge coverage was added.
- Story 1.4: dead policy evaluator code was removed; comment length bounds were added.
- Story 1.5: unused rejection vocabulary and dead state method were removed; replay ordering was made deterministic.
- Story 1.6: missing project-reference and tenant-before-project authorization paths were covered; label collision and out-of-order replay tests were added.
- Story 1.7: a misleading invalid-comment test was replaced with genuine comment-policy validation.
- Story 1.8: File List omissions and missing privacy fitness coverage were corrected.
- Story 1.9: integration test files were added to the File List, and unavailable AI metric validation was made unconditional.

The pattern is positive after correction: no critical findings remained when stories were marked `done`, and the final story reports full build/test success.

## Epic 2 Preview

Epic 2 is "Submission, Approval, Period Review & Corrections." It depends on Epic 1's Time Entry capture, Activity Type catalogs, fail-closed authorization, policy evaluation, and evidence projection.

Expected dependency points:

- Submission must validate captured Time Entries through the existing Time Entry model, Activity Type catalog freshness, target references, contributor references, and comment policy.
- Approval authority must reuse tenant/resource gates and add approver-specific policy without caller-supplied authority.
- Approved-entry locking and correction must be additive domain facts, not direct mutation of recorded evidence.
- Period review must preserve entry-level state and should not flatten mixed entry states.
- Read models and queues must expose projection freshness and non-disclosing authorization outcomes.

Readiness assessment:

- Story-level completion: complete.
- Quality evidence: build and direct xUnit lanes green in story records.
- Deployment evidence: no production deployment evidence was present in Epic 1 records.
- Stakeholder acceptance evidence: no external stakeholder acceptance artifact was present; acceptance is represented by story review approval.
- Technical health: suitable for Epic 2 foundation work, with explicit integration seams still requiring configured adapters/fixtures.
- Unresolved blocker: no blocking code defect was identified, but Epic 2 must treat policy/adapters/EventStore integration as real dependency work, not assumptions.

Significant discovery assessment:

- No implementation learning requires rewriting Epic 2's scope.
- The current Epic 2 plan is still directionally sound.
- Preparation should focus on adapter/policy fixture clarity, approval authority semantics, and correction lineage tests before positive approval workflows are considered complete.

## Action Items

| Category | Action | Owner | Completion condition |
| --- | --- | --- | --- |
| Testing | Keep direct xUnit v3 executable fallback documented beside canonical `dotnet test` commands. | Paige | README includes fallback commands and rationale. |
| Testing | Require composed-service tests when a story adds a service registration or runtime seam. | Murat | Story review checklist rejects source-scan-only proof for executable behavior. |
| Process | Compare each story File List against actual source changes before marking done. | Amelia | Future Dev Agent Records have no undocumented changed source/test files. |
| Architecture | For Epic 2, make approval authority and policy fixture expectations explicit in story Dev Notes. | Winston | Epic 2 stories name the configured adapters/policies needed for positive paths. |
| Product | Keep submission/approval scope aligned to Epic 2 and defer magic-link confirmation to Epic 3. | Alice | Epic 2 stories do not introduce external confirmation capabilities. |
| Documentation | Verify docs after retrospective against code and update only confirmed discrepancies. | Paige | README updated; boundary/performance/planning updates discarded where code still matches docs. |

## Epic 2 Preparation Tasks

| Task | Owner | Trigger |
| --- | --- | --- |
| Define approval authority fixture strategy for tests without weakening fail-closed defaults. | Winston | Before implementing approval command services. |
| Add correction lineage acceptance expectations to story Dev Notes. | Amelia | Before creating correction stories. |
| Decide how Epic 2 stories will represent configured retention/comment policy in positive submission and approval paths. | Alice | Before positive submission workflow tests. |
| Preserve direct xUnit validation lanes in story records while keeping canonical build instructions CI-friendly. | Murat | Every Epic 2 implementation story. |

## Documentation Verification

The retrospective produced the following candidate documentation updates. Each item was checked against current source before editing.

| Document | Why reviewed | Verification result | Decision |
| --- | --- | --- | --- |
| `../../../../README.md` | Story records repeatedly used direct xUnit fallback; Story 1.9 added a real integration workflow. | Current README only listed `dotnet test` and said integration tests were only reserved. Current code contains `AiAssistedTimeCaptureMetricsE2ETests.cs` plus reserved infrastructure/performance skips. | Update required. |
| `docs/boundary-decision-record.md` | Epic 1 added Activity Type, Time Entry, evidence, hydration, and AI metric contracts. | Current code still stores stable references only, defaults sibling validators/hydration to fail-closed/unavailable, and does not copy sibling-owned data. The doc still matches. | No update. |
| `docs/performance-evidence.md` | Integration test project evolved during Epic 1. | `PerformanceEvidenceLaneTests` remains skipped and states performance evidence requires realistic EventStore-backed command/report fixtures in a later data-bearing story. The doc still matches. | No update. |
| `_bmad-output/initiative-timesheets/architecture/architecture.md` | Reviews checked for architecture changes during implementation. | Implementation followed the selected Hexalith module scaffold, EventStore-first persistence, fail-closed gates, FrontComposer metadata, and no dedicated UI project. No architecture decision changed. | No update. |
| `_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md` | AI metric and Activity Type semantics were implemented. | Implementation matched PRD direction: separate AI units, token unavailable/null semantics, stable references, activity catalog governance, and EventStore-backed domain events. | No update. |

## Commitments

- Do not start Epic 2 implementation from unconfigured trust assumptions.
- Keep fail-closed defaults and add explicit allow fixtures only in focused tests.
- Treat story review findings as process signals, not individual fault.
- Preserve EventStore authority, additive events, projection freshness, and stable-reference boundaries.
- Keep docs honest about current test lanes and integration scope.

## Closure

Amelia (Developer): "Epic 1 is complete from a story and foundation perspective. The strongest learning is that architecture guardrails worked when reviews forced them to become executable behavior."

Winston (Architect): "Epic 2 can build on this foundation, but every approval and correction path must respect the same fail-closed and additive-event rules."

Murat (Test Architect): "The next quality bar is composed behavior plus workflow evidence, especially around policy and approval authority."

Alice (Product Owner): "The product direction remains sound. We should carry the discipline forward into submission, approval, and correction without expanding scope prematurely."


## Retrospective on 2026-06-22

[Unchanged v6 source](../../archive-v6/epic-1-retro-2026-06-22.md)

### Original metadata

~~~yaml
epic: 1
title: "Trusted Time Capture & Activity Governance"
project: timesheets
date: 2026-06-22
facilitator: Amelia
mode: YOLO
status: complete
supersedes: ../../archive-v6/epic-1-retro-2026-06-19.md
scope_note: "Post-readiness-repair retrospective covering the full 11-story Epic 1 (1.1-1.9 plus readiness-repair stories 1.10 and 1.11)."
~~~


# Epic 1 Retrospective (Re-run): Trusted Time Capture & Activity Governance

## Why This Retrospective Exists

Epic 1 already had a retrospective on 2026-06-19, when it contained nine stories (1.1-1.9). On
2026-06-20 a correct-course readiness assessment found that several epics had been declared
story-complete while real launch-readiness prerequisites were still missing or deferred into a
catch-all Epic 5. The repair added two stories **inside Epic 1** — Story 1.10 (Work Reference
Validation Adapter) and Story 1.11 (Command Performance Evidence) — and both were completed on
2026-06-22. This retrospective re-reviews the **full eleven-story Epic 1** and supersedes the
2026-06-19 record. It runs autonomously in YOLO mode; Jerome is represented by sprint status, story
records, review notes, source code, and planning artifacts.

The single most important lesson is named up front so it frames everything below:

> **Story-complete is not launch-ready.** The 2026-06-19 retro closed Epic 1 against story-level
> review approval. The readiness check the next day found that Story 1.7's Work-reference path had no
> concrete validator, and that NFR10 command-performance evidence had been pushed entirely into Epic
> 5. Both gaps were real, both were fixable inside Epic 1, and neither had been surfaced by the first
> retrospective.

## Epic Summary

Epic 1 delivers the Timesheets foundation for trusted capture and activity governance:

- **11 of 11 stories complete** (1.1-1.9 from the original build; 1.10 and 1.11 from the readiness
  repair). `epic-1-retrospective` was already `done`; this is an expanded re-run.
- Time Entry capture works against exactly one Project or Work reference, with the **Work path now
  concretely validated** (Story 1.10) rather than fail-closed-by-default-only.
- Tenant and resource authorization gates fail closed before trusted work.
- Tenant and project Activity Type governance is modeled with stable IDs, active/inactive behavior,
  catalog restrictions, replay-safe projections, and FrontComposer metadata.
- Evidence retention and comment sensitivity policy vocabulary is in place with fail-closed defaults.
- Time Entry evidence read models expose source authority, event lineage, projection freshness, and
  read-time display hydration without copying sibling-owned data.
- AI-assisted Time Entry metrics preserve separate units for duration, wall-clock runtime, model/tool
  runtime, billable effort, and token availability.
- **NFR10 command-acknowledgement evidence is now measured** for the in-process capture/governance
  command pipeline (Story 1.11), with the EventStore-backed wire path explicitly waived/deferred.
- Build passes with warnings-as-errors. `dotnet test` remains blocked by VSTest socket permissions in
  the sandbox, so direct xUnit v3 executables are the documented local lane.

## Participants

- Amelia (Developer): Facilitator and implementation synthesis.
- Alice (Product Owner): Product readiness and launch-claim integrity.
- Winston (Architect): Boundary, EventStore, projection, adapter-port, and sibling-module alignment.
- Murat (Test Architect): Test evidence, review findings, performance verdict, and quality risks.
- Paige (Technical Writer): Documentation discrepancy review.
- Jerome (Project Lead): Represented by sprint status, story records, review notes, source code, and
  implementation artifacts in autonomous YOLO mode.

## What Went Well

Amelia (Developer): "The readiness repair worked the way correct-course is supposed to. We did not
roll back completed work. We added two focused stories to the owning epic and made the launch claim
honest. Story 1.10 turned a fail-closed placeholder into a real Works-consumer validator; Story 1.11
turned 'performance evidence reserved for later' into a measured, opt-in lane with a real verdict."

Winston (Architect): "The adapter seam held its shape under real integration. Story 1.10 needed the
EventStore domain-query channel, but referencing the EventStore web host directly dragged a transitive
conflict closure (ASP.NET, Dapr, Redis, JWT) that broke `-warnaserror`. The fix was the right one — a
thin Timesheets-owned `IWorksQueryChannel` port that depends only on `Hexalith.EventStore.Contracts`,
with the host binding it to `IDomainQueryInvoker`. The adapter library stays light and reusable, and
the boundary stays clean."

Murat (Test Architect): "The verification-depth lesson from the first retro was actually applied. Story
1.10 added a composed-service test proving `TimesheetsAccessGuard` invokes the concrete adapter when
registered — not just that the type exists. Story 1.11 asserts the real acknowledgement result on every
measured iteration, so a no-op path cannot register as 'fast.' The NFR10 in-process verdict rests on
that, plus extracted percentile math with its own unit tests in the fast baseline."

Alice (Product Owner): "Scope discipline stayed strong even under repair pressure. Story 1.10 validates
Work references without copying a single Works-owned field — no status, names, effort, or parent leak
into Timesheets. Story 1.11 measured the command surface that already exists and explicitly deferred
the wire path it cannot honestly measure yet. Nobody padded the launch claim."

Paige (Technical Writer): "The story records carried honest, dated evidence: exact test counts, sandbox
constraints, the stale architecture note that Story 1.10 caught, and the waived/deferred verdict for
the EventStore wire path. That made post-retro documentation verification fast and concrete."

## Challenges

Amelia (Developer): "The hardest truth is that the first retrospective missed the launch-readiness
gaps entirely. It validated story-level task completion and review approval, but it did not cross-check
whether the epic's user-value claims depended on work that had been deferred elsewhere. Story 1.7
explicitly said the Work path was 'gated on a future decision,' and we still closed Epic 1."

Murat (Test Architect): "The same review finding kept recurring, even in the repair stories:
**File-List honesty.** Story 1.10 omitted an edge-case test file and reported '25 passed' when the
real count was 39. Story 1.11 omitted two helper files and reported stale test counts (55→66
integration, 24→26 architecture). These are not subjective — they are facts the review had to correct
every single time. The first retro made this an action item; it has not been internalized."

Winston (Architect): "A planning artifact was stale and it blocked design. `architecture.md` stated
`Hexalith.Works` exposes no consumer-facing read/validate query. That was false — `GetWorkItemQueryHandler`
(`get-work-item`, domain `work`) and `WorkItemView`/`WorkItemStatus` ship in `Hexalith.Works.Contracts`
today. Story 1.10 had to verify the module's real surface before it could trust its own design. Stale
architecture notes cost real time."

Alice (Product Owner): "We carry honest but real deferrals forward. The EventStore-backed end-to-end
command-acknowledgement path is waived/deferred, not measured. Works projection staleness cannot be
detected from `WorkItemView` alone, so the adapter cannot fail-closed on stale Works state without a
Works-side view extension or a Timesheets-owned EventStore projection. These are documented, not
hidden — but they are still open."

## Key Learnings

1. **Story-complete is not launch-ready.** A retrospective must cross-check epic-level user-value
   delivery, not only story-level review approval. If a story says a path is "gated on a future
   decision" or evidence is "reserved for later," that is a launch-readiness flag, not a footnote.
2. **Deferred prerequisites belong in the owning epic, not a downstream hardening bucket.** Epic 5 was
   absorbing work (Works adapter, NFR evidence, magic-link loader, export preview) that earlier epics
   needed to honestly claim their value. The repair rehomed it: 1.10/1.11 in Epic 1, 3.6/3.7 in Epic
   3, 4.8/4.9/4.10 in Epic 4. Epic 5 is now verification-only.
3. **When a direct dependency drags a conflicting transitive closure, introduce a light port.**
   `IWorksQueryChannel` mirrors `IDomainQueryInvoker` but depends only on EventStore *Contracts*; the
   host binds the real invoker. This is now the reference pattern for cross-host integration (reusable
   by Story 4.8).
4. **Verify the running infrastructure claim before you design on it.** The "Works has no consumer
   query" note was stale. Critical infrastructure assertions in planning docs must be verified against
   the actual submodule at dev time.
5. **Measure the real composed path and assert the real result.** The NFR10 lane drives the in-process
   command services and asserts the acknowledgement outcome each iteration. Percentile math is testable
   infrastructure and lives in the fast baseline; the lane itself stays opt-in (`TIMESHEETS_PERF=1`,
   `Assert.Skip`) with a fitness test guarding the gate.
6. **Record deferred verdicts honestly.** The EventStore wire-path NFR10 measurement is *waived/
   deferred* with a rationale, so Epic 5 aggregates rather than re-measures — and nobody mistakes the
   in-process number for wire-path proof.
7. **File-List honesty is a hard control, and it has not stuck.** Two repair stories still shipped with
   omitted files and stale counts that review had to fix. This needs an enforcement mechanism, not
   another good intention.

## Continuity From the 2026-06-19 Retrospective

The first Epic 1 retrospective committed to six action items. Status after the repair:

| Prior action item (2026-06-19) | Owner | Status | Evidence |
| --- | --- | --- | --- |
| Keep direct xUnit v3 fallback documented beside `dotnet test`. | Paige | ✅ Done | README documents both the canonical `dotnet test` lane and the direct-executable fallback, plus the `TIMESHEETS_PERF=1` opt-in. |
| Require composed-service tests for new service/runtime seams. | Murat | ✅ Done | Story 1.10 added a composed-service test (`TimesheetsAccessGuard` invokes the concrete adapter when registered); Story 1.11 asserts real acknowledgement results. |
| Compare each story File List against actual source before done. | Amelia | ❌ Recurring | Story 1.10 and Story 1.11 *both* shipped with omitted files and stale test counts that review had to auto-fix. The intent did not become a control. |
| Make Epic 2 approval-authority/policy fixtures explicit in Dev Notes. | Winston | ✅ Done | Epic 2 is complete; this is now historical. |
| Keep submission/approval scope in Epic 2; defer magic links to Epic 3. | Alice | ✅ Done | Scope held across Epics 2 and 3. |
| Verify docs after retro; update only confirmed discrepancies. | Paige | ✅ Done (this run) | See the Documentation Verification section below. |

The continuity signal is clear: technical-quality actions stuck; the File-List-honesty process action
did not. That is the strongest candidate for a structural fix this round.

## Review Pattern Synthesis (Full Epic)

Across all eleven stories, adversarial review repeatedly found medium-severity gaps that were fixed
before approval. No critical findings remained at `done` for any story.

Stories 1.1-1.9 (confirmed; detailed in the 2026-06-19 record): orphaned vocabulary/dead code,
unregistered fail-closed seams, projection replay-ordering not tested, misleading test names, and
File-List omissions.

Stories 1.10-1.11 (this run):

- **Story 1.10:** three MEDIUM findings — File-List omission (`WorksQueryWorkReferenceValidatorEdgeCaseTests.cs`),
  stale test count (25→39), and a doc reference to a non-existent host type — plus a LOW note mapping
  "stale/unauthorized" Works states to observable fail-closed manifestations. All auto-fixed. The
  boundary test was *extended* (not weakened) to permit the first concrete adapter to consume the
  Server-owned `IWorkReferenceValidator` seam.
- **Story 1.11:** three MEDIUM findings — File-List omissions (`PerformanceStatistics.cs`,
  `PerformanceStatisticsTests.cs`), stale test counts, and an undercounted fitness-test extension (1
  fact reported vs 3 actual). All auto-fixed. Review independently ran the opt-in lane and confirmed
  the p95 numbers are genuine.

**The dominant recurring theme remains File-List honesty and count accuracy** — present in the
earliest scaffold story and still present in the final repair story.

## Quality & Performance Evidence

- Final story test runs (built xUnit v3 executables, sandbox): Works.Tests 39, ArchitectureTests 26,
  Server.Tests 379, Contracts.Tests 86, Projections.Tests 77, IntegrationTests 66 (3 isolated skips:
  the perf lane plus two reserved placeholders). Full solution build: 0 warnings, 0 errors under
  `-warnaserror`.
- **NFR10 (capture/governance command acknowledgement, target 500 ms p95):** measured in-process,
  worst-case p95 ≈ **0.0056 ms** (submit timesheet period) across 11 scenarios — roughly five orders of
  magnitude inside target. **Verdict: pass** for the in-process command-decision path.
- **NFR10 EventStore-backed wire path:** **waived/deferred** — needs runtime fixtures (EventStore,
  Dapr, Aspire, persisted state) that do not exist yet. Reserved lane retained; Epic 5 aggregates.

## Forward Look (Next Work Is Not the Next Number)

By numbering, the "next" epic is Epic 2, but **Epic 2 is already complete** (Submission, Approval,
Period Review & Corrections — all 8 stories `done`). The real forward-looking concern is the
cross-epic launch-readiness backlog that the readiness repair created, and how Epic 1's new evidence
feeds it:

- **Epic 3 backlog:** `3-6` EventStore-backed magic-link state loading; `3-7` prove magic-link
  no-disclosure at the HTTP boundary. The default `IMagicLinkConfirmationCapabilityStateLoader` is
  still the fail-closed `Unavailable` implementation — live confirmation is not launch-ready until 3.6
  lands.
- **Epic 4 backlog:** `4-8` Works planned-effort reporting adapter (will reuse Story 1.10's
  `IWorksQueryChannel` port and the now-confirmed `get-work-item` query); `4-9` resolve/implement
  approved-export preview behavior; `4-10` report/export/dashboard performance evidence (the NFR10/
  NFR11 counterpart to Story 1.11).
- **Epic 5 (`5-1`):** Release Readiness Verification — now correctly scoped to *aggregate* the evidence
  and waivers produced by the owning epics (including Story 1.11's NFR10 verdict and Story 1.10's Works
  adapter behavior) rather than to implement them for the first time.

Dependencies Epic 1 now satisfies for that downstream work: a concrete, fail-closed Works reference
validator (1.10) reusable by 4.8; a measured NFR10 command-evidence lane and reusable percentile math
(1.11); stable reference-only capture, Activity Type catalogs, evidence projections, and authorization
gates.

## Significant Discoveries

| Discovery | Impact | Disposition |
| --- | --- | --- |
| `architecture.md` claimed `Hexalith.Works` exposes no consumer query; the real module ships `get-work-item` / `WorkItemView` / `WorkItemStatus`. | Blocked Story 1.10 design until verified; would mislead Story 4.8. | **Doc fix applied** (see Documentation Verification). |
| Original 2026-06-19 retro declared Epic 1 done despite an unimplemented Work-reference path and deferred NFR10 evidence. | Process gap: retros validated story completion, not epic-level launch readiness. | Captured as Action Item P1 (retro checklist). |
| Works projection staleness is not observable from `WorkItemView` (only `LatestAcceptedSourceSequence`). | Adapter cannot fail-closed on stale Works state without a Works-side view extension or a Timesheets EventStore projection. | Documented limitation (Q3); no Epic-2 plan change. None of Epics 2-5 depend on a change here. |

**No discovery requires rewriting a downstream epic's scope.** Epics 2-4 are story-complete; the
remaining backlog is the explicitly rehomed readiness work, not a re-plan.

## Action Items

| Category | Action | Owner | Completion condition |
| --- | --- | --- | --- |
| Process (priority) | Make File-List honesty an enforced control, not an intention — generate/diff the File List from actual `git` changes at review time and reject mismatches and stale test counts automatically. | Murat | A story cannot reach `done` with an undocumented changed file or an unverified test count; recurrence drops to zero across the next epic's stories. |
| Process | Add an epic-level launch-readiness gate to the retrospective checklist: every "gated on a future decision" / "reserved for later" note in a story must resolve to an owned, scheduled story before the epic is called done. | Amelia | Future retros explicitly list and dispose of every deferred-dependency note found in the epic's stories. |
| Architecture | Keep the `IWorksQueryChannel` light-port pattern as the reference for cross-host integration; reuse it (do not re-invent) in Story 4.8. | Winston | Story 4.8 consumes the existing `Hexalith.Timesheets.Works` port rather than adding a parallel client. |
| Testing | Preserve the opt-in performance lane discipline (`TIMESHEETS_PERF=1`, `Assert.Skip`, fitness-guarded gate, fast-baseline percentile math) when Story 4.10 adds report/export/dashboard evidence. | Murat | Story 4.10 reuses the lane/gate pattern and records pass/concern/fail/waived verdicts. |
| Documentation | Verify planning docs against the real submodule surfaces before designing trust-bearing integration; correct stale claims when found. | Paige | Architecture/boundary docs match the consumer queries and adapters that actually ship. |
| Product | Treat waived/deferred verdicts (EventStore wire-path NFR10, Works staleness) as explicit Epic 5 verification inputs, not silent assumptions. | Alice | Epic 5 verification enumerates each waiver with its rationale and owning story. |

## Readiness Assessment

- **Story-level completion:** complete (11/11), retrospective re-run done.
- **Quality evidence:** build green under `-warnaserror`; all test lanes green via direct xUnit v3
  executables; NFR10 in-process verdict pass.
- **Deployment evidence:** none present in story records (consistent with prior epics).
- **Stakeholder acceptance:** represented by story review approval; no external acceptance artifact.
- **Technical health:** suitable foundation. Explicit, documented deferrals remain (EventStore
  wire-path performance, Works staleness detection) and are owned for Epic 5 verification.
- **Unresolved blockers:** none blocking Epic 1. The Work path is now launch-ready (Story 1.10);
  downstream launch claims depend on the rehomed Epic 3/4/5 backlog, which is tracked.

## Documentation Verification

Each candidate was checked against current source/submodule code before any edit. Updates were applied
only where a discrepancy was verified; candidates where code already matches the doc were discarded.

| Document | Why reviewed | Verification result | Decision |
| --- | --- | --- | --- |
| `_bmad-output/initiative-timesheets/architecture/architecture.md` (Reference-validation adapter maturity note) | Story 1.10 reported the "Works has no consumer query" claim was stale. | Confirmed against the `Hexalith.Works` submodule: `GetWorkItemQueryHandler` (`get-work-item`, domain `work`) and `WorkItemView`/`WorkItemStatus` ship in `Hexalith.Works.Contracts`. The doc claim is false. | **Update required (applied).** |
| `_bmad-output/initiative-timesheets/architecture/architecture.md` (readiness-repair notes for 1.10 / 1.11) | Stories 1.10 and 1.11 are now complete; notes were written in pending tense. | The ownership statements remain accurate; only currency was outdated. | **Update applied** (dated completion annotations; original record preserved). |
| `docs/boundary-decision-record.md` (Current Scaffold Note) | Note said Projects/Works contract surfaces "must still be verified by the stories that perform trust-bearing integration." | Story 1.10 verified and integrated the Works surface (concrete `WorksQueryWorkReferenceValidator` over `get-work-item`); Projects validation ships via `GetProjectAsync`. The note is stale for Works. | **Update required (applied).** |
| `../../../../README.md` | Story 1.11 changed the test/performance instructions. | Already updated on 2026-06-22: documents `dotnet test`, the direct xUnit v3 fallback, the `TIMESHEETS_PERF=1` perf lane, and the Works boundary reference. Matches code. | No update. |
| `docs/performance-evidence.md` | Story 1.11 produced measured NFR10 evidence. | Already updated on 2026-06-22 with the measured per-scenario p95 table, NFR10 pass verdict, EventStore wire-path waived verdict, and run instructions. Matches the test lane and code. | No update. |
| `src/Hexalith.Timesheets.Contracts/openapi/timesheets-capture-contracts.v1.json` | Reviews check for contract drift. | Stories 1.10 (adapter library + tests) and 1.11 (tests + docs) added no contract types. `git show --stat` confirms no Contracts changes. The artifact still matches. | No update. |
| `_bmad-output/initiative-timesheets/archive-v6/epics.md` (Epic 5 FR coverage) | Readiness repair changed Epic 5 from feature-owning to verification-only. | Already corrected: Epic 5 now states it "verifies evidence for FR/NFR coverage already delivered by Epics 1-4." Matches the repair. | No update. |
| `../../../../AGENTS.md` / `../../../../CLAUDE.md` | Configuration/agent guidance. | Cover submodule and LLM-instruction policy only; unaffected by 1.10/1.11. | No update. |
| PRD (`prds/prd-timesheets-2026-06-18/prd.md`) | NFR10 and Work-reference semantics were implemented. | Implementation matches PRD direction (FR2/FR23, NFR1/NFR3/NFR8, NFR10 measured-evidence intent). | No update. |

## Commitments

- Enforce File-List honesty mechanically; stop relying on intention.
- Close every "gated on a future decision" note before calling an epic done.
- Preserve EventStore authority, additive events, projection freshness, fail-closed reference
  validation, and stable-reference boundaries.
- Reuse the `IWorksQueryChannel` light-port pattern and the opt-in performance-lane pattern.
- Keep waived/deferred verdicts explicit so Epic 5 aggregates rather than re-discovers.

## Closure

Amelia (Developer): "Epic 1 is now genuinely complete — eleven stories, with the Work path concretely
validated and NFR10 command evidence measured. The readiness repair is the proof that catching
story-complete-but-not-launch-ready early is cheaper than discovering it in Epic 5."

Winston (Architect): "The port pattern and the fail-closed reference validator are the durable wins.
Reuse them, do not re-invent them."

Murat (Test Architect): "Verification depth improved. File-List honesty did not. That is the one
process control we have to enforce mechanically before the next epic."

Alice (Product Owner): "The launch claim is honest now, including its waivers. That is the standard
Epic 5 will verify against."
