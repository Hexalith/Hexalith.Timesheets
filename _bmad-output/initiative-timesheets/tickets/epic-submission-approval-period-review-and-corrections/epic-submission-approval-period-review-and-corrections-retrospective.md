---
epic: "epic-submission-approval-period-review-and-corrections"
title: "Submission, Approval, Period Review & Corrections retrospective"
created: "2026-06-19"
---

# Submission, Approval, Period Review & Corrections retrospective

These are historical v6 records. Retrospective completion does not close open product or deployment gates.

## Retrospective on 2026-06-19

[Unchanged v6 source](../../archive-v6/epic-2-retro-2026-06-19.md)

### Original metadata

~~~yaml
epic: 2
title: "Submission, Approval, Period Review & Corrections"
project: timesheets
date: 2026-06-19
facilitator: Amelia
mode: YOLO
status: complete
~~~


# Epic 2 Retrospective: Submission, Approval, Period Review & Corrections

## Epic Summary

Epic 2 delivered the internal trust workflow that turns captured time into reviewable, approved, rejected, corrected, and period-scoped evidence.

- 8 of 8 stories completed.
- Draft Time Entries can be submitted with EventStore-backed `TimeEntrySubmitted` evidence.
- Approval authority is resolved through a fail-closed policy resolver with source attribution, precedence, same-precedence ambiguity handling, and default self-approval denial.
- Submitted Time Entries can be approved or rejected with durable approver, decision, authority, scope, and reason evidence.
- Rejected entries can be corrected and resubmitted through additive events while preserving rejection history.
- Approved entries are locked from direct mutation and can be corrected only through additive approved-correction evidence.
- Weekly and monthly Timesheet Periods can be submitted, approved, or rejected while keeping period state separate from entry state.
- FrontComposer metadata and OpenAPI schemas were extended without introducing a bespoke Timesheets UI project.
- Final story evidence reported full restore/build success with warnings as errors and passing direct xUnit v3 lanes after local VSTest socket fallback.

Sprint status confirmed all Epic 2 story keys were `done` before this retrospective. The Epic 2 retrospective key was still `optional` before this workflow.

## Participants

- Amelia (Developer): Facilitator and implementation synthesis.
- Alice (Product Owner): Product readiness and Epic 3 dependency review.
- Winston (Architect): EventStore, aggregate boundary, policy, and sibling-module alignment.
- Murat (Test Architect): Test evidence, review findings, and risk assessment.
- Paige (Technical Writer): Documentation discrepancy review.
- Jerome (Project Lead): Represented by sprint status, story records, review notes, planning artifacts, and implementation artifacts in autonomous YOLO mode.

## What Went Well

Amelia (Developer): "Epic 2 stayed inside its intended boundary. We added submission, approval, correction, locking, and period review behavior without pulling in magic links, finance export, or a parallel UI."

Winston (Architect): "The aggregate split held. `TimeEntry` owns entry lifecycle, lock state, and correction lineage. `TimesheetPeriod` owns grouped review evidence. Period approval does not rewrite entry history."

Murat (Test Architect): "The test base matured materially. The epic ended with contract, server, projection, architecture, and in-process integration coverage for approval, correction, locking, period submission, and period approval."

Alice (Product Owner): "The product semantics are clearer after implementation. Approval is not confirmation, correction is not editing, and a period decision cannot hide mixed entry evidence."

Paige (Technical Writer): "Story records became useful implementation history. Review findings, fixed gaps, safe-denial behavior, test counts, and known follow-ups are documented well enough to guide Epic 3."

## Challenges

Amelia (Developer): "Early stories repeated File List omissions. Reviews fixed them, and Story 2.8 ended with an exact File List, but the pattern should stay visible."

Murat (Test Architect): "Several stories initially claimed branch coverage that was not yet executable. Reviews added missing tests for duplicate IDs, correction authority, lock bypasses, DST boundaries, stale period evidence, cross-tenant entry denial, and self-approval forwarding."

Winston (Architect): "Some policy seams are intentionally not resolved yet. Partial-submission policy, required-comment policy, carry-existing-approved-entry behavior inside period approval, and real provider fall-through on unavailable authority sources need explicit decisions before they are assumed."

Alice (Product Owner): "The workflow is internally coherent, but it is still mostly in-process. Runtime evidence through EventStore, Dapr, Aspire, and realistic persisted-state fixtures remains a launch-readiness dependency."

Paige (Technical Writer): "README and planning docs needed a cleanup pass after the epic. The code now covers more than AI capture in integration tests, and the PRD still had open questions that Epic 2 resolved."

## Previous Retrospective Follow-Through

Epic 1 committed to carry these improvements into Epic 2:

| Epic 1 commitment | Epic 2 result | Evidence |
| --- | --- | --- |
| Keep direct xUnit v3 executable fallback documented beside canonical `dotnet test`. | Completed and repeatedly used. | All Epic 2 stories recorded VSTest socket fallback and direct executable passes. |
| Require composed-service tests for service registrations and runtime seams. | Completed. | Submission, approval authority, entry approval, corrections, period submission, and period approval all added service or integration tests. |
| Compare File Lists against actual changes before marking stories done. | Improved, but not perfect. | Stories 2.1, 2.2, 2.4, and 2.6 had review-fixed omissions; Story 2.8 ended with an exact File List. |
| Make approval authority and policy fixture expectations explicit. | Completed. | Story 2.2 introduced the resolver and policy source model; later stories consumed it instead of adding ad hoc role checks. |
| Defer magic-link confirmation to Epic 3. | Completed. | Epic 2 did not implement external confirmation or magic-link capability behavior. |
| Verify docs after retrospective against code. | Completed by this workflow. | See Documentation Verification below. |

## Review Pattern Synthesis

The senior reviews found and fixed medium-severity gaps before stories were marked done:

- Story 2.1: duplicate entry IDs inside one submission batch could emit duplicate submitted transitions; integration test File List entries were missing.
- Story 2.2: approval authority behavior was sound, but File List omissions recurred and two low follow-ups were recorded around unavailable-provider fall-through and contributor source consistency.
- Story 2.3: approve/reject command services consumed authority resolution and preserved safe denial behavior; review verified self-approval denial and integration coverage.
- Story 2.4: correction authority needed to be explicit and tested as provider-resolved rather than contributor-self-owned.
- Story 2.5: lock bypass paths were hardened so approved and superseded entries cannot be directly mutated through approval/rejection or correction paths.
- Story 2.6: `TimeEntryCorrectionReason` validation was aligned with the published OpenAPI schema; approved correction coverage and File List records were corrected.
- Story 2.7: period boundary calculation was made fail-closed and single-source-of-truth; DST and deterministic entry dispatch tests were added.
- Story 2.8: period approval service tests were expanded for stale entry evidence, cross-tenant entry denial, and self-approval contributor/action forwarding.

The pattern is healthy after correction: reviews found real issues, fixed them, and re-ran the relevant lanes before approval. The remaining risks are policy decisions and runtime evidence, not known broken Epic 2 behavior.

## Key Learnings

1. Period state and entry state must stay separate in both domain decisions and read models.
2. Fail-closed defaults remain useful, but positive paths need explicit configured fixtures and tests.
3. Authority resolution should stay centralized; command services should not grow ad hoc role checks.
4. Additive correction events work for both rejected and approved entries, but policy copy must distinguish correction from editing.
5. Review claims need branch-level proof when stories say stale, unavailable, cross-tenant, duplicate, or self-approval paths are covered.
6. In-process integration tests are valuable workflow proof, but they do not replace runtime EventStore/Dapr/Aspire evidence.
7. Documentation drift shows up quickly after implementation-heavy epics; README, PRD, and boundary docs need verification after each epic.

## Epic 3 Preview

Epic 3 is "External Contributor Confirmation." It lets external contributors submit or confirm scoped time without becoming full internal users, using API-only submission and no-disclosure Magic-Link Confirmation.

Dependencies on Epic 2:

- External API-created entries must enter the same capture, submission, approval, rejection, correction, and locking workflow as internal entries.
- Confirmation must remain contributor evidence, not approval.
- Magic-link issuance and use must reuse fail-closed tenant/resource/Party/Project/Work/Activity Type validation.
- Invalid, expired, used, revoked, unauthorized, malformed, and unknown links must use equivalent no-disclosure behavior.
- External confirmation read models must not leak comments, target names, personal data, raw token values, decoded token material, command bodies, or protected identifiers.

Preparation needs:

- Define the magic-link capability state boundary before implementing issuance.
- Define token hash storage, no raw token logging, and no decoded capability persistence as explicit test cases.
- Build a no-disclosure equivalence matrix before the invalid-link story.
- Decide whether external API submission can create Draft, Submitted, or policy-selected initial states per tenant.
- Keep the first external page minimal and Fluent-compatible without adding internal shell navigation.
- Avoid treating confirmation as approval in command names, copy, events, or read models.

## Action Items

| Category | Action | Owner | Completion condition |
| --- | --- | --- | --- |
| Product/Architecture | Decide carry-existing-approved-entry behavior for period approval and update guidance copy if the current fail-closed behavior remains. | Alice + Winston | Story or planning artifact states whether already-approved entries can be carried as evidence inside a period approval. |
| Architecture | Decide whether higher-precedence unavailable authority sources may fall through to lower-precedence sources for real providers and export eligibility. | Winston | Resolver policy is documented and covered by tests before finance/export work depends on it. |
| Product/Policy | Decide partial-submission policy and policy-required-comment model before external API submission depends on them. | Alice + Winston | Policy vocabulary exists or the backlog explicitly defers it. |
| Testing | Keep branch-coverage claims tied to executable tests for stale, unavailable, duplicate, cross-tenant, and self-approval paths. | Murat | Review notes no longer need to add missing branch tests for claimed coverage. |
| Documentation | Keep README integration coverage language aligned with actual integration test classes. | Paige | README lists the current in-process workflow coverage and the explicit runtime/performance skips. |
| Architecture | Define Magic-Link Confirmation capability state and storage boundary. | Winston | Epic 3 stories name capability events/state and token-hash rules before implementation. |
| Testing | Create no-disclosure equivalence cases for Magic-Link Confirmation failures. | Murat | Story 3.5 tests cover all invalid-link categories with equivalent external disclosure. |
| Development | Ensure external API paths reuse existing approval, correction, locking, and safe-denial services instead of creating bypasses. | Amelia | Story 3.1 implementation has integration tests proving external entries follow the same workflow. |

## Critical Readiness Assessment

| Area | Assessment | Notes |
| --- | --- | --- |
| Story completion | Complete | All eight Epic 2 story keys are `done`. |
| Quality evidence | Ready for next epic planning | Final story records show restore/build success and passing direct xUnit v3 executable lanes. |
| Deployment evidence | Not present | No production deployment artifact was found in Epic 2 records. |
| Stakeholder acceptance evidence | Story-record acceptance only | No separate external stakeholder acceptance artifact was found. |
| Technical health | Suitable for Epic 3 with policy caveats | Core workflow is coherent; runtime and policy seams remain explicit dependencies. |
| Unresolved blockers | No code blocker found | Follow-up decisions should be handled before relying on the affected behavior. |

## Significant Discovery Assessment

No implementation learning requires rewriting Epic 3's scope. Epic 3 remains directionally sound.

Significant but non-blocking discoveries:

- Period approval currently fails closed for already-approved included entries unless a future carry-existing-approval policy allows them.
- Required-comment and partial-submission policy vocabulary is not yet modeled.
- Authority precedence is implemented and tested, but unavailable-source fall-through for real providers is an open policy decision.
- Runtime EventStore/Dapr/Aspire evidence remains outside the current in-process workflow proof.

Recommended response:

- Do not start Epic 3 with implicit trust assumptions.
- Add capability/no-disclosure/policy decisions directly to Epic 3 story Dev Notes.
- Keep external confirmation scoped and evidence-based; do not let it become approval or a portal.

## Documentation Verification

The retrospective produced the following candidate documentation updates. Each item was checked against current source before editing.

| Document | Why reviewed | Verification result | Decision |
| --- | --- | --- | --- |
| `../../../../README.md` | Epic 2 added many in-process integration workflows beyond AI capture. | Integration tests now cover submit, approval authority, entry approval/rejection, rejected correction, approved correction, period submission, period approval/rejection, and metadata endpoints; runtime/performance lanes remain explicitly skipped. | Updated. |
| `docs/boundary-decision-record.md` | Boundary wording implied period correction ownership although code implements entry corrections and period grouped review evidence. | Code has `TimeEntryCorrected` and `TimeEntryApprovedCorrected`; no period-correction command/event exists. | Updated. |
| `docs/performance-evidence.md` | The document still framed the lane as Story 1.1-only while Epic 2 added in-process workflow coverage. | `PerformanceEvidenceLaneTests` remains skipped; no realistic EventStore-backed latency evidence exists yet. | Updated. |
| `_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md` | Open Questions still listed approver precedence and correction model as unresolved. | Architecture and Epic 2 implementation now define provider precedence, same-precedence ambiguity denial, default self-approval denial, and superseding additive correction lineage. | Updated. |
| `_bmad-output/initiative-timesheets/architecture/architecture.md` | Checked whether implementation changed architecture decisions. | Architecture already states EventStore-first persistence, `TimeEntry`/`TimesheetPeriod` boundaries, superseding correction lineage, fail-closed validation, and projection freshness. | No update. |
| `src/Hexalith.Timesheets.Contracts/openapi/timesheets-capture-contracts.v1.json` | API documentation could have diverged from implemented commands/events. | OpenAPI contains Epic 2 command/event/read-model schemas including submit, approve/reject, corrections, lock evidence, period submission, and period approval/rejection. | No update. |
| Configuration documentation | Checked for changed package/runtime/config assumptions. | No package, runtime, or AppHost configuration change was introduced by the retrospective. | No update. |

## Commitments

- Keep approval, correction, and confirmation as separate evidence concepts.
- Keep fail-closed behavior until a policy explicitly allows otherwise.
- Keep period state separate from entry state in aggregates, projections, metadata, and copy.
- Keep File Lists and test coverage claims evidence-based.
- Keep external confirmation no-disclosure behavior central in Epic 3.

## Closure

Amelia (Developer): "Epic 2 is complete from a story perspective. The code now has the internal evidence workflow Epic 3 needs, with the right caveats called out."

Winston (Architect): "The next architecture risk is magic-link capability state, not the approval workflow. We should carry the same fail-closed discipline forward."

Murat (Test Architect): "Epic 3 needs no-disclosure equivalence tests from the start. That is the security shape of the epic."

Alice (Product Owner): "The product direction still holds. External confirmation can now build on a real approval and correction spine."
