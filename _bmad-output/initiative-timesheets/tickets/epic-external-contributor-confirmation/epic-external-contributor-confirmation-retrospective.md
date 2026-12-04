---
epic: "epic-external-contributor-confirmation"
title: "External Contributor Confirmation retrospective"
created: "2026-06-19"
---

# External Contributor Confirmation retrospective

These are historical v6 records. Retrospective completion does not close open product or deployment gates.

## Retrospective on 2026-06-19

[Unchanged v6 source](../../archive-v6/epic-3-retro-2026-06-19.md)

### Original metadata

~~~yaml
epic: 3
title: "External Contributor Confirmation"
project: timesheets
date: 2026-06-19
facilitator: Amelia
mode: YOLO
status: complete
~~~


# Epic 3 Retrospective: External Contributor Confirmation

## Epic Summary

Epic 3 delivered the external contributor confirmation surface for Timesheets.

- 5 of 5 stories completed.
- External API callers can submit or confirm external Time Entry evidence without becoming internal tenant users.
- External contribution commands reuse existing Time Entry record/submission services instead of creating a bypass path.
- Confirmation remains contributor evidence, not approval, locking, or ledger eligibility.
- Magic-link capabilities are modeled as opaque, scoped, single-use, expiring capabilities with token-hash persistence in domain events and no raw token exposure.
- Magic-link confirm and adjust flows validate scoped state before display/use and record EventStore-backed capability-use and Time Entry evidence.
- Invalid, expired, used, revoked, unauthorized, malformed, unknown, wrong-recipient, wrong-action, wrong-target, and repeated links collapse to the same external no-disclosure denial.
- FrontComposer metadata and OpenAPI schemas were extended without introducing a bespoke Timesheets UI project.
- Final story records report clean build validation and passing direct xUnit v3 lanes after local VSTest socket fallback.

Sprint status confirmed all Epic 3 story keys were `done`. The Epic 3 aggregate row still said `in-progress` before this retrospective, so this workflow corrected it to `done` along with marking `epic-3-retrospective` as `done`.

## Participants

- Amelia (Developer): Facilitator and implementation synthesis.
- Alice (Product Owner): Product readiness and Epic 4 dependency review.
- Winston (Architect): EventStore, capability boundary, endpoint, and sibling-module alignment.
- Murat (Test Architect): Test evidence, disclosure equivalence, and quality risks.
- Paige (Technical Writer): Documentation discrepancy review.
- Jerome (Project Lead): Represented by sprint status, story records, review notes, planning artifacts, and implementation artifacts in autonomous YOLO mode.

## What Went Well

Amelia (Developer): "Epic 3 kept external contribution narrow. We added API submission, scoped magic links, confirmation, adjustment, and invalid-link handling without creating a full external portal."

Winston (Architect): "The security boundary stayed intact. Magic-link tokens are opaque, stored only as hashes in events, and never become login sessions or browse capability."

Murat (Test Architect): "No-disclosure got real attention. Service-level tests cover malformed, unknown, expired, used, revoked, tenant mismatch, contributor mismatch, wrong action, wrong scope, target mismatch, stale catalog, and replay cases."

Alice (Product Owner): "The product language stayed clean. Confirmation is still evidence from the contributor; approval remains the approver workflow."

Paige (Technical Writer): "The story records are honest about what is complete and what remains a launch-readiness gap, especially the live endpoint state-loader."

## Challenges

Amelia (Developer): "The live magic-link endpoint seam improved during the epic but did not become a concrete persisted loader. The registered loader is still fail-closed and unavailable by default."

Murat (Test Architect): "Endpoint coverage still leans on source-text assertions for route shape and denial helper reuse. The strongest invalid-link equivalence proof is at the service/workflow level, not the HTTP boundary."

Winston (Architect): "A safe persisted lookup for token candidates needs a real EventStore-backed capability fold, scoped Time Entry fold, and fresh Activity Type catalog. Fabricating an in-memory shortcut would have weakened the architecture."

Alice (Product Owner): "The deferred UI package means phone and keyboard behavior for the external confirmation and adjustment pages is represented by metadata and copy expectations, not executable component tests."

Paige (Technical Writer): "README integration coverage language lagged behind Epic 3. It still described Epic 2-era workflows and did not mention external contribution or magic-link workflow coverage."

## Previous Retrospective Follow-Through

Epic 2 committed to carry these improvements into Epic 3:

| Epic 2 commitment | Epic 3 result | Evidence |
| --- | --- | --- |
| Decide carry-existing-approved-entry behavior before finance/export depends on it. | Still open for Epic 4. | No Epic 3 implementation depended on this behavior; finance/export planning still needs it. |
| Decide unavailable authority fall-through before finance/export eligibility depends on it. | Still open for Epic 4. | Epic 3 preserved fail-closed behavior; no provider fall-through policy was added. |
| Decide partial-submission and required-comment policy before external API submission depends on them. | Partially addressed. | Story 3.1 used explicit external contribution policy with conservative Draft default and Submitted policy tests; broader policy vocabulary remains open. |
| Keep branch-coverage claims tied to executable tests. | Improved with caveat. | Service and workflow branches are executable; HTTP-boundary magic-link equivalence remains deferred. |
| Keep README integration coverage aligned with code. | Needs update after this retrospective. | Current README omits external contribution and magic-link workflow coverage. |
| Define Magic-Link Confirmation capability state and storage boundary. | Completed at the domain/service/projection level; persisted live loader deferred. | Capability commands/events/state/projection exist; `UnavailableMagicLinkConfirmationCapabilityStateLoader` remains registered. |
| Create no-disclosure equivalence cases for magic-link failures. | Completed at the service boundary. | Story 3.5 tests cover the invalid-link category matrix with equivalent external denial. |
| Reuse existing approval, correction, locking, and safe-denial services for external API paths. | Completed. | Story 3.1 reuses record/submission services and preserves approval separation. |

## Review Pattern Synthesis

The senior reviews found and fixed or tracked meaningful issues:

- Story 3.1: File List omission was fixed; an unreachable state-fabricating fallback was simplified; external contribution stayed on the existing record/submission path.
- Story 3.2: malformed scope handling was fixed so missing/unknown targets fail closed instead of throwing; workflow E2E test omissions were corrected.
- Story 3.3: a missing display path and untrusted audit-source channel were fixed; null host endpoint state remained a tracked follow-up.
- Story 3.4: adjustment validation and privacy held; `IMagicLinkConfirmationCapabilityStateLoader` was introduced, but only an unavailable fail-closed implementation was registered.
- Story 3.5: the overstated loader-replacement checkbox was corrected; outcome-vocabulary testing was strengthened; HTTP-boundary no-disclosure proof and telemetry recording remain tracked follow-ups.

The pattern is healthy after correction: no critical story-blocking defect remained when stories were marked `done`. The key remaining risk is not the domain behavior; it is live-host/persisted loader readiness and HTTP-boundary proof.

## Key Learnings

1. External confirmation must stay separate from approval in commands, events, projections, metadata, OpenAPI, and copy.
2. No-disclosure is a behavior matrix, not a single error message. It must cover status, payload, schema, route behavior, side effects, and diagnostics.
3. A fail-closed unavailable loader is safer than a fake persisted lookup, but it must be documented as not production-ready.
4. Service-level workflow tests are strong proof for domain rules; HTTP-boundary tests are still needed for external disclosure equivalence.
5. Token-hash and capability state are security-sensitive infrastructure. They need EventStore-backed load/fold design, not local caches, static dictionaries, projection mutation, or token inspection endpoints.
6. Metadata-only external UI descriptors are not a substitute for component accessibility tests once a UI package exists.
7. Story records need continued honesty about File Lists, test counts, and deferrals.

## Epic 4 Preview

Epic 4 is "Approved Time Ledger, Reporting & Finance Export." It will query time entries, project approved ledger evidence, produce actual-time reports, surface AI effort reporting, generate finance exports, verify export evidence, and add a dashboard overview.

Dependencies on Epic 3:

- Epic 4 query/report surfaces must include external contributor category and source type where filters require it.
- Approved ledger and export logic must treat external and magic-link evidence as contribution provenance, not approval authority.
- Magic-link confirmation and adjustment evidence should remain visible only through authorized read models and export policy.
- Finance/export paths must preserve no-token and no decoded-capability guarantees.
- Any Epic 4 dashboard or report shortcut that references confirmation state must not rely on the current unavailable default loader as live persisted truth.

Preparation needs:

- Decide whether Approved-Time Ledger/export rows include external source and magic-link confirmation/adjustment metadata beyond the current FR18 minimum.
- Keep finance export out of token, capability, invoice, payroll, rate, tax, and revenue-recognition ownership.
- Add report and ledger tests for external contributor category, source type, magic-link-adjusted entries, and no raw token/hash disclosure.
- Resolve or explicitly defer carry-existing-approved-entry behavior before ledger/export eligibility depends on it.
- Document the EventStore-backed magic-link state-loader requirement as launch-readiness work if live magic-link endpoints must function before finance workflows.

## Action Items

| Category | Action | Owner | Completion condition |
| --- | --- | --- | --- |
| Architecture | Design and implement a concrete EventStore-backed `IMagicLinkConfirmationCapabilityStateLoader` or explicitly mark it as launch-readiness work outside Epic 4 scope. | Winston | Host magic-link display/confirm/adjust can load capability, Time Entry state, and fresh catalog without using the unavailable default. |
| Testing | Add HTTP-boundary magic-link no-disclosure tests once endpoint test infrastructure is available. | Murat | Malformed, unknown, expired, used, revoked, unauthorized, cross-tenant, wrong-recipient, and replay cases produce equivalent 403 ProblemDetails responses at the route boundary. |
| Observability | Wire `MagicLinkInvalidLinkOutcomeCategory` into correlation-safe diagnostics/audit when abuse detection or rate limiting is implemented. | Murat + Amelia | Operators can distinguish internal failure categories without external disclosure or token/comment/personal-data leakage. |
| Product/Architecture | Decide Epic 4 ledger/export treatment for external source and magic-link evidence metadata. | Alice + Winston | Story 4.2/4.5 guidance states included fields and redaction rules. |
| Product/Architecture | Resolve carry-existing-approved-entry behavior before ledger/export eligibility relies on period approval state. | Alice + Winston | Finance/export stories do not depend on an implicit period approval assumption. |
| Documentation | Keep README integration coverage and architecture implementation notes aligned with Epic 3 code. | Paige | README and architecture notes reflect external contribution, magic-link workflows, and the unavailable loader caveat. |
| Development | Keep external confirmation out of approval and ledger eligibility until approver workflows explicitly approve the entry. | Amelia | Epic 4 tests prove ledger/export eligibility comes from approval evidence, not confirmation evidence. |

## Critical Readiness Assessment

| Area | Assessment | Notes |
| --- | --- | --- |
| Story completion | Complete | All five Epic 3 story keys are `done`. |
| Quality evidence | Ready for next epic planning with caveats | Build and direct xUnit lanes are green in story records; VSTest remains blocked locally by socket permissions. |
| Deployment evidence | Not present | No production deployment artifact was found in Epic 3 records. |
| Stakeholder acceptance evidence | Story-record acceptance only | No separate external stakeholder acceptance artifact was found. |
| Technical health | Suitable for Epic 4 planning | Domain/service behavior is coherent; live persisted magic-link endpoint loading remains incomplete. |
| Unresolved blockers | No code blocker for Epic 4 planning | Loader, HTTP-boundary tests, telemetry recording, and UI component tests are tracked follow-ups. |

## Significant Discovery Assessment

No implementation learning requires rewriting Epic 4's core scope. Epic 4 remains directionally sound.

Significant but non-blocking discoveries:

- Magic-link live host behavior is fail-closed by default because the only registered state loader returns unavailable state.
- Invalid-link no-disclosure is strong at the service boundary, but HTTP-boundary equivalence tests are still needed.
- Outcome-category vocabulary exists but is not yet recorded in diagnostics/audit.
- External UI accessibility remains metadata-level until a Timesheets UI package exists.
- README and architecture notes needed updates to stay honest about Epic 3 coverage and current loader readiness.

Recommended response:

- Do not let Epic 4 treat confirmation as approval evidence.
- Do not let finance/export surfaces expose token, hash, capability, or reason-disclosure material.
- Decide whether the loader is launch-readiness work independent of ledger/report/export implementation.
- Keep report and export tests focused on external contributor category, source type, correction lineage, and privacy.

## Documentation Verification

The retrospective produced the following candidate documentation updates. Each item was checked against current source before editing.

| Document | Why reviewed | Verification result | Decision |
| --- | --- | --- | --- |
| `../../../../README.md` | Epic 3 added external contribution and magic-link workflow coverage. | Current README lists integration coverage only through Epic 2 workflows plus AI capture; source contains `ExternalContributionWorkflowE2ETests` and `MagicLinkConfirmationCapabilityWorkflowE2ETests`. | Update required. |
| `_bmad-output/initiative-timesheets/architecture/architecture.md` | Story 3.5 surfaced a live-host loader gap that affects launch readiness. | Source registers `UnavailableMagicLinkConfirmationCapabilityStateLoader` as the default implementation; no concrete EventStore-backed loader exists. Architecture describes the target model but not the current implementation caveat. | Update required. |
| `docs/boundary-decision-record.md` | Epic 3 added magic-link capability state and external contributor evidence. | The doc already says Timesheets owns external contributor confirmation state/evidence and stores no tokens/secrets/sibling display data. It still matches code. | No update. |
| `docs/performance-evidence.md` | Epic 3 added external workflows; performance lane status could have changed. | Performance evidence tests remain reserved/skipped; no realistic EventStore/Dapr/Aspire latency evidence exists. The doc still matches. | No update. |
| `_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md` | FR13/FR14 and open questions were checked against implementation. | PRD scope still matches: API-only external submission, magic-link confirmation/adjustment, single-use scoped links, no full external portal, secondary identity deferred. | No update. |
| `src/Hexalith.Timesheets.Contracts/openapi/timesheets-capture-contracts.v1.json` | API docs could have diverged from Epic 3 endpoints and schemas. | OpenAPI includes external contribution, magic-link commands/read models, and opaque 403 invalid-link schemas without token/authority/target/detail leakage. | No update. |
| Configuration documentation | Checked for changed package/runtime/config assumptions. | No package, runtime, AppHost, or environment configuration change was introduced by Epic 3; the loader gap is a service implementation note, not current configuration documentation. | No update. |

## Commitments

- Keep external confirmation, approval, correction, and ledger eligibility as separate concepts.
- Keep magic-link no-disclosure behavior equivalent across external invalid states.
- Keep token values, decoded capability material, comments, personal data, target names, and protected identifiers out of logs, OpenAPI invalid responses, exports, and diagnostics.
- Keep fail-closed defaults until a real policy or loader explicitly enables a path.
- Keep Epic 4 finance/reporting work grounded in approved evidence, not confirmation evidence.

## Closure

Amelia (Developer): "Epic 3 is complete from a story perspective. The strongest result is the security shape: scoped external contribution without turning confirmation into approval."

Winston (Architect): "The architecture held, but the persisted loader is the next honest gap. We should either implement it deliberately or keep it out of launch claims."

Murat (Test Architect): "No-disclosure testing is in good shape at the service boundary. The next quality step is HTTP-boundary proof."

Alice (Product Owner): "Epic 4 can proceed, as long as finance evidence remains approved evidence and external confirmation stays provenance."

## Retrospective on 2026-06-22

[Unchanged v6 source](../../archive-v6/epic-3-retro-2026-06-22.md)

### Original metadata

~~~yaml
epic: 3
title: "External Contributor Confirmation"
project: timesheets
date: 2026-06-22
facilitator: Amelia
mode: YOLO
status: complete
supersedes: ../../archive-v6/epic-3-retro-2026-06-19.md
scope_note: "Re-run after the 2026-06-20 readiness repair added Stories 3.6 and 3.7. The 2026-06-19 retro covered 5 stories; this retro covers all 7."
~~~


# Epic 3 Retrospective (Closure): External Contributor Confirmation

## Why This Retrospective Exists

The first Epic 3 retrospective (2026-06-19) reviewed 5 stories and flagged two headline gaps as its top action items:

1. The registered `IMagicLinkConfirmationCapabilityStateLoader` was the fail-closed `Unavailable` stub — no concrete EventStore-backed loader existed.
2. No-disclosure was proven only at the service/workflow layer — there was no executable proof at the HTTP boundary external contributors actually hit.

The 2026-06-20 readiness repair turned those two gaps into owned feature work — Story 3.6 (EventStore-backed loader) and Story 3.7 (HTTP-boundary no-disclosure proof) — and reopened Epic 3 to `in-progress`. Both stories are now `done`. This retrospective closes Epic 3 across all 7 stories and verifies the prior commitments were honored.

## Epic Summary

Epic 3 delivered the external contributor confirmation surface for Timesheets: API-only external submission/confirmation, scoped opaque single-use magic links, magic-link confirm and adjust flows, uniform no-disclosure rejection of invalid links, a concrete EventStore-backed state loader, and executable HTTP-boundary proof of no-disclosure.

- 7 of 7 stories completed (3.1–3.7).
- External API callers submit or confirm Time Entry evidence without becoming internal tenant users, reusing the existing record/submission services rather than a bypass path.
- Confirmation remains contributor evidence — never approval, locking, or ledger eligibility.
- Magic-link capabilities are opaque, scoped (tenant, contributor Party, target entry, allowed action, expiry, single-use), persisted as token hashes in domain events, with no raw token exposure.
- Invalid links — malformed, unknown, expired, used, revoked, unauthorized, cross-tenant, wrong-recipient, wrong-action, wrong-target, stale-catalog, and replayed — all collapse to the same opaque external denial.
- Story 3.6 added the concrete `EventStoreMagicLinkConfirmationCapabilityStateLoader` (registered, replacing the `Unavailable` default), a new rebuildable non-authoritative token-hash candidate index, and a new `ITimesheetsTrustedContextAccessor` tenant-context seam.
- Story 3.7 added the module's first over-the-wire `WebApplicationFactory<Program>` tests proving equivalent opaque 403 responses across 11 invalid cases × 4 external routes, plus correlation-safe denial diagnostics (`LogExternalLinkDenial`, EventId 37001).
- FrontComposer metadata and OpenAPI schemas were extended without introducing a bespoke Timesheets UI project; the invalid-link outcome vocabulary stays server-internal and off the external contract.

**Sprint-status correction:** all seven Epic 3 story keys are `done`, but the `epic-3` aggregate row still read `in-progress` (the 2026-06-20 repair reopened it to add 3.6/3.7). This retrospective corrects `epic-3` to `done` and marks `epic-3-retrospective` as `done`.

## Participants

- Amelia (Developer): Facilitator and implementation synthesis.
- Alice (Product Owner): Product readiness and Epic 4 dependency review.
- Winston (Architect): EventStore fold/loader design, capability boundary, tenant-context seam, and sibling-module alignment.
- Murat (Test Architect): No-disclosure equivalence, HTTP-boundary proof, and test-honesty risks.
- Paige (Technical Writer): Documentation discrepancy review.
- Jerome (Project Lead): Represented by sprint status, story records, review notes, planning artifacts, and implementation artifacts in autonomous YOLO mode.

## What Went Well

Amelia (Developer): "The epic finished what it started. The two biggest gaps from the first retro — the live loader and HTTP-boundary proof — are now real code with real tests, not follow-up promises. Story 3.6 established the first concrete EventStore read pattern in the whole module, and 3.7 is the module's first over-the-wire test."

Winston (Architect): "The security shape held end to end. Tokens stay opaque, persisted only as hashes; the new token-hash index is explicitly a non-authoritative candidate resolver, while single-use, revoked, and expired truth still comes from folding the authoritative capability aggregate. The authority split was guarded by name in the tests."

Murat (Test Architect): "No-disclosure is now proven as a behavior matrix at the layer that matters. The HTTP-boundary test sends 44 real requests (11 invalid cases × 4 routes) and asserts identical status, content type, ProblemDetails body, and header set — plus a non-vacuous success case so we know the test isn't trivially green. Determinism got real attention too: 3.6's catalog freshness was fixed to be clock-free so identical event sets fold identically."

Alice (Product Owner): "Product language stayed clean across all seven stories. Confirmation is contributor evidence, adjustment is a dedicated pre-approval path — deliberately not the correction commands — and approval remains the approver workflow."

Paige (Technical Writer): "Story records stayed honest about the difference between story-complete and launch-ready, especially the remaining runtime projection-host wiring for the token-hash index."

## Challenges

Amelia (Developer): "The recurring honesty failures kept showing up. Story 3.5 marked the loader task `[x]` while shipping the `Unavailable` stub — that overstatement is literally why Story 3.7 exists. And 3.7 itself reported the wrong test counts (+5 reported vs +9 real) until review corrected them."

Murat (Test Architect): "Test technique was weak before this closure. Earlier 'endpoint tests' asserted source text via `File.ReadAllText` + `ShouldContain` rather than exercising routes — which is exactly how Story 3.3's unimplemented display path slipped through with a checked-off task until manual review caught the CRITICAL."

Winston (Architect): "The deepest challenge was structural: there was no concrete EventStore read pattern anywhere in Timesheets, so 3.6 had to invent token→capability resolution from scratch. The token hash lives only inside the `Issued` event and is deliberately not exposed on the read model, which forced a dedicated rebuildable index."

Alice (Product Owner): "External UI accessibility (NFR13) stayed deferred across the whole epic. There is no Timesheets UI package, so accessibility is represented by FrontComposer metadata descriptors, not component tests. The external failure surface is a JSON ProblemDetails response."

Paige (Technical Writer): "README and architecture notes lagged the loader and HTTP-boundary work. After 3.6/3.7 they still described the loader as unavailable and tests as source assertions — both corrected by this retrospective's documentation verification."

Murat (Test Architect): "A sibling submodule (`Hexalith.Tenants`) was accidentally bumped in Story 3.7 and reverted in review — the same File-List/no-modify discipline the Epic 1 retro flagged as the #1 recurring failure."

## Previous Retrospective Follow-Through

### Against the 2026-06-19 Epic 3 retrospective (the headline)

| 2026-06-19 action item | Result | Evidence |
| --- | --- | --- |
| Design and implement a concrete EventStore-backed `IMagicLinkConfirmationCapabilityStateLoader`, or mark it explicitly as launch-readiness work. | ✅ Completed. | Story 3.6 added `EventStoreMagicLinkConfirmationCapabilityStateLoader` (registered Scoped, replacing `Unavailable`), folding capability + scoped Time Entry state via `IEventStoreGatewayClient.ReadStreamAsync` and loading a fresh Activity Type catalog. |
| Add HTTP-boundary magic-link no-disclosure tests once endpoint test infrastructure is available. | ✅ Completed. | Story 3.7 added `MagicLinkConfirmationHttpBoundaryTests` (`WebApplicationFactory<Program>`): 11 invalid cases × 4 routes return equivalent 403 `application/problem+json`. |
| Wire `MagicLinkInvalidLinkOutcomeCategory` into correlation-safe diagnostics/audit. | ✅ Completed. | Story 3.7 added `LogExternalLinkDenial` (EventId 37001) carrying only correlation id, timestamp, and outcome category; enum stays server-internal. |
| Decide Epic 4 ledger/export treatment for external source and magic-link evidence metadata. | ⏳ Open for Epic 4. | No Epic 3 story depended on it; remains a Story 4.2/4.5 guidance decision. |
| Resolve carry-existing-approved-entry behavior before ledger/export eligibility relies on it. | ⏳ Open for Epic 4. | Inherited unresolved from Epic 2; no Epic 3 work depended on it. |
| Keep README integration coverage and architecture notes aligned with Epic 3 code. | ✅ Completed by this workflow. | README and architecture loader/test-status notes corrected — see Documentation Verification. |
| Keep external confirmation out of approval/ledger eligibility. | ✅ Held. | Confirmation and adjustment remain contributor evidence; approval separation preserved in commands, events, and copy. |

### Against the 2026-06-19 Epic 2 retrospective (continuity)

| Epic 2 commitment carried toward Epic 3+ | Result | Evidence |
| --- | --- | --- |
| Define magic-link capability state and storage boundary. | ✅ Completed and now live-loadable. | Capability commands/events/state/projection plus the concrete EventStore loader (3.6). |
| Create no-disclosure equivalence cases for magic-link failures. | ✅ Completed to the HTTP boundary. | 3.5 service matrix + 3.7 HTTP-boundary matrix. |
| Reuse existing approval/correction/locking/safe-denial services for external paths. | ✅ Completed. | 3.1 reuses record/submission services; adjustment uses a dedicated pre-approval path, not approval/correction authority. |
| Keep branch-coverage claims tied to executable tests. | ✅ Improved and closed. | The service→HTTP gap that Epic 2 flagged is now closed by 3.7. |
| Decide carry-existing-approved-entry and unavailable-authority fall-through. | ⏳ Still open for Epic 4. | Neither was needed by Epic 3; both remain finance/export decisions. |

## Review Pattern Synthesis

Across the epic, reviews found and fixed or tracked real issues; no critical story-blocking defect survived a `done` mark after correction.

- 3.1: File List omission fixed; an unreachable state-fabricating fallback simplified; external contribution kept on the existing record/submission path. Origin of the "null-state fail-closed seam" that propagated through 3.2–3.4.
- 3.2: a malformed-scope `NullReferenceException` (would have surfaced as HTTP 500) was fixed to a fail-closed `ValidationFailed`; missing rejection-branch tests added; `MagicLinkDisclosure` operation value declared ahead of need.
- 3.3: **CRITICAL** — a task marked `[x]` was a no-op display stub (`GET …/confirm` always denied while OpenAPI advertised a 200 display response); fixed with `DescribeAsync` + shared `IsValidForUse` validation. Also: untrusted external `Source` removed from the confirm command (server now derives audit source).
- 3.4: introduced `IMagicLinkConfirmationCapabilityStateLoader` and routed every endpoint through it, but only the `Unavailable` default was registered; the real loader required EventStore fold infrastructure absent across the epic's command services.
- 3.5: the overstated loader-replacement checkbox was corrected to a tracked deferral; outcome vocabulary strengthened; HTTP-boundary proof and telemetry recording left as tracked follow-ups (→ 3.6/3.7).
- 3.6: catalog freshness made deterministic (clock-free `AsOfUtc`); a dead DI registration removed; token-hash index built as a non-authoritative candidate resolver with the authority split guarded by test names.
- 3.7: accidental `Hexalith.Tenants` submodule bump reverted; inaccurate test counts corrected; production endpoints changed minimally (denial diagnostics) while keeping the single-`Denied()`/single-`Results.Problem(` fitness invariant green.

The persistent theme is honesty discipline — File Lists, test counts, and `[x]` marks — caught reliably by adversarial review, not by self-reporting.

## Key Learnings

1. **Story-complete is not launch-ready, and a checkbox is not proof.** Story 3.7 exists because Story 3.5's checkbox overstated completion. Behavior must be proven to execute at the boundary external callers hit.
2. **No-disclosure is a behavior matrix, not one error message.** Status, content type, ProblemDetails body, headers, side effects, and diagnostics must all be equivalent across every invalid category — proven over the wire, with a non-vacuous success case so the assertion can fail.
3. **Token→capability resolution needs a dedicated, non-authoritative index.** A candidate resolver folded from `Issued` events is fine for lookup, but single-use/revoked/expired truth must come from folding the authoritative aggregate. Do not blur the two.
4. **Determinism must not depend on the system clock.** The sequence cursor already conveys freshness; reaching for `DateTimeOffset.UtcNow` in a fold breaks idempotency.
5. **Fail-closed defaults plus host replacement is the right composition shape.** The kernel keeps `Unavailable`/`DenyAll` defaults; the host replaces them (`HttpContextTimesheetsTrustedContextAccessor`). Test doubles belong in the test host, never in production DI.
6. **A registered concrete loader is necessary but not sufficient for live operation.** The token-hash candidate index still needs live projection-host wiring before a valid magic link resolves end-to-end. This is honest launch-readiness work, not a hidden defect.
7. **Metadata-only external UI descriptors are not accessibility tests.** NFR13 remains deferred until a Timesheets UI package exists; do not scaffold UI just to claim coverage.
8. **Adversarial review is load-bearing.** Every recurring honesty lapse (File Lists, counts, `[x]` marks, submodule drift) was caught at review, not at authoring.

## Epic 4 Preview

Epic 4 is "Approved Time Ledger, Reporting & Finance Export." Stories 4.1–4.7 are `done`; 4.8 (works planned-effort adapter), 4.9 (approved export preview behavior), and 4.10 (report/export/dashboard performance evidence) remain `backlog`, and an `epic-4-retrospective` already exists — Epic 4 is a separate, still-open track outside this retrospective's scope.

Dependencies on Epic 3 (carried forward as guidance):

- Query/report/export surfaces must treat external and magic-link evidence as contribution provenance, not approval authority.
- Finance/export paths must preserve the no-token, no-decoded-capability, no-reason-disclosure guarantees proven in Epic 3.
- Any report/dashboard surface referencing confirmation state must not assume live magic-link resolution works until the token-hash index projection host is wired.

Preparation needs (decisions, not new Epic 3 work):

- Decide whether ledger/export rows include external source and magic-link confirmation/adjustment metadata beyond the FR18 minimum (Story 4.2/4.5 guidance).
- Keep finance export out of token, capability, invoice, payroll, rate, tax, and revenue-recognition ownership.
- Resolve or explicitly defer carry-existing-approved-entry behavior before ledger/export eligibility depends on period approval state.

## Action Items

| Category | Action | Owner | Completion condition |
| --- | --- | --- | --- |
| Architecture / Runtime | Wire a live projection host for `MagicLinkTokenHashCapabilityIndexProjection` so a valid magic link resolves end-to-end (the index currently reads empty in the running topology). | Winston | A valid issued magic link resolves capability + Time Entry + fresh catalog through the live host without weakening no-disclosure; tracked as launch-readiness (Epic 5). |
| Architecture | Confirm event-payload format fidelity in the loader (currently `JsonSerializerDefaults.Web` + `EndsWith` type-name match, ignoring `SerializationFormat`) when projection-host wiring lands. | Winston | Loader deserializes production-format envelopes correctly under the real projection host. |
| Performance | Revisit the domain-wide (`aggregateId: null`) catalog/admin replays and the single global token-hash index document under runtime load. | Winston + Murat | Magic-link load latency is measured against an NFR target rather than assumed from the v1 candidate-resolver shape. |
| Testing | Add a `Production`-environment `WebApplicationFactory` variant so malformed-body binding asserts a bare 400 (the in-process `Development` host renders the developer exception page). | Murat | An HTTP-boundary test proves the production 400 body carries no framework stack trace. |
| Testing | Harden `AssertSensitiveMaterialAbsent` so it cannot spuriously match a `traceId` containing the bare substring `"60"`. | Murat | The assertion matches structured fields, not raw-body substrings, without masking real leaks. |
| Product / Architecture | Decide Epic 4 ledger/export treatment for external source and magic-link evidence metadata. | Alice + Winston | Story 4.2/4.5 guidance states included fields and redaction rules. |
| Product / Architecture | Resolve carry-existing-approved-entry behavior before ledger/export eligibility relies on period approval state. | Alice + Winston | Finance/export stories do not depend on an implicit period-approval assumption. |
| Process | Keep File Lists, test counts, and `[x]` task marks evidence-based; never modify sibling submodules in a story. | Amelia | Reviews stop re-finding count/File-List/submodule-drift discrepancies. |
| Documentation | Keep README and architecture loader/test-status notes aligned with code as runtime wiring advances. | Paige | README and architecture reflect live magic-link resolution status accurately. |

## Critical Readiness Assessment

| Area | Assessment | Notes |
| --- | --- | --- |
| Story completion | Complete | All seven Epic 3 story keys are `done`; the `epic-3` aggregate row is corrected to `done` by this retrospective. |
| Quality evidence | Strong, with caveats | Service matrix, EventStore loader determinism tests, and HTTP-boundary equivalence are green; VSTest remains blocked locally by socket permissions, so direct xUnit v3 executable lanes are the canonical run. |
| Deployment evidence | Not present | No production deployment artifact was found in Epic 3 records. |
| Stakeholder acceptance evidence | Story-record acceptance only | No separate external stakeholder acceptance artifact was found. |
| Technical health | Suitable for Epic 4 planning | Domain/service/loader behavior is coherent; live magic-link end-to-end resolution awaits projection-host wiring. |
| Unresolved blockers | No code blocker for Epic 4 planning | Projection-host wiring, payload-format fidelity, performance under load, the `Production`-env 400 test, and the substring-assertion hardening are tracked follow-ups, not Epic 4 blockers. |

## Significant Discovery Assessment

No implementation learning requires rewriting Epic 4's core scope. Epic 4 remains directionally sound.

Significant but non-blocking discoveries:

- The concrete EventStore-backed loader exists and is registered, but the token-hash candidate index has no live projection-host wiring, so a valid magic link does not yet resolve end-to-end in the running topology. Invalid-link no-disclosure is fully proven regardless.
- A new `ITimesheetsTrustedContextAccessor` seam was introduced during implementation (not in the frozen Story 3.4 interface design) to supply tenant context to the tenant-less loader interface.
- The token-hash index is a non-authoritative candidate resolver; validity authority remains the folded capability aggregate.
- `ConfirmAsync` does not consume the Activity Type catalog, so the projection-freshness gate applies only to the adjust/describe paths — a deliberate behavioral asymmetry.
- NFR13 external-UI accessibility remains metadata-level until a Timesheets UI package exists.

Recommended response:

- Treat live magic-link resolution (projection-host wiring) as explicit Epic 5 launch-readiness work, independent of ledger/report/export implementation.
- Do not let Epic 4 treat confirmation/adjustment as approval evidence.
- Keep finance/export surfaces free of token, hash, capability, and reason-disclosure material.

## Documentation Verification

Each candidate document was checked against current source before any edit.

| Document | Why reviewed | Verification result | Decision |
| --- | --- | --- | --- |
| `../../../../README.md` | Stories 3.6/3.7 changed loader registration and added HTTP-boundary tests. | The "magic-link endpoint tests" paragraph still said the loader is "fail-closed and unavailable" and that coverage lives in source assertions — both stale. Code registers `EventStoreMagicLinkConfirmationCapabilityStateLoader` (`ServiceCollectionExtensions.cs:47`) and `MagicLinkConfirmationHttpBoundaryTests` exists. | **Updated.** Now describes the three-layer no-disclosure proof, the registered EventStore loader, the host trusted-context replacement, and the remaining empty-index runtime caveat. |
| `_bmad-output/initiative-timesheets/architecture/architecture.md` | The 2026-06-19/06-20 notes described the loader as not-yet-implemented (Story 3.6 future work). | Story 3.6 implemented and registered the concrete loader; Story 3.7 proved HTTP-boundary no-disclosure. The historical notes were accurate as-of-then but no longer reflect current state. | **Updated.** Added a dated `Status update (2026-06-22)` documenting the loader, token-hash candidate index, trusted-context seam, HTTP-boundary tests, denial diagnostics, and the remaining projection-host wiring gap; historical notes preserved. |
| `docs/boundary-decision-record.md` | 3.6 added a token-hash index and a Server→EventStore dependency. | The doc forbids storing tokens/secrets/sibling display data; the index stores only the token **hash** (explicitly not a token/secret), and EventStore is the doc's stated authoritative persistence dependency. Still matches code. | No update. |
| `docs/performance-evidence.md` | 3.6 noted domain-wide replay and single-index performance caveats. | The doc is scoped to NFR10 (command acknowledgement) and NFR11 (report queries); the EventStore-backed/runtime path is already recorded as waived/deferred with a reserved skipped lane. Magic-link loader performance falls inside that already-documented deferral; nothing in the doc is now false. | No update. |
| `src/Hexalith.Timesheets.Contracts/openapi/timesheets-capture-contracts.v1.json` | API docs could have diverged from 3.6/3.7. | 3.6 added no external contract surface; 3.7 deliberately kept `MagicLinkInvalidLinkOutcomeCategory` server-internal and off the external contract (enforced by a new fitness test). Opaque 403 invalid-link schema unchanged. | No update. |
| `_bmad-output/initiative-timesheets/prd-timesheets-2026-06-18/prd-timesheets-2026-06-18.md` | FR13/FR14 and open questions checked against implementation. | Scope still matches: API-only external submission, magic-link confirm/adjust, single-use scoped links, no full external portal, secondary identity deferred. | No update. |
| Configuration documentation | 3.6 added `Hexalith.EventStore.Client`; 3.7 added `Microsoft.AspNetCore.Mvc.Testing 10.0.9`. | No dedicated configuration document exists; package references are recorded in `Directory.Packages.props`/`.csproj` (the source of truth). README run instructions remain valid. | No update. |

## Commitments

- Keep external confirmation, adjustment, approval, correction, and ledger eligibility as separate concepts.
- Keep magic-link no-disclosure behavior equivalent across all invalid states, proven at the HTTP boundary.
- Keep token values, decoded capability material, comments, personal data, target names, and protected identifiers out of logs, OpenAPI invalid responses, exports, and diagnostics.
- Keep the token-hash index non-authoritative; validity authority stays with the folded capability aggregate.
- Keep fail-closed kernel defaults until the host or a real loader explicitly enables a path.
- Keep Epic 4 finance/reporting work grounded in approved evidence, not confirmation evidence.

## Closure

Amelia (Developer): "Epic 3 is genuinely complete now — all seven stories, with the two gaps from the first retro closed by real code and real tests. The honest remaining item is runtime projection-host wiring for the token-hash index, and it's tracked as launch-readiness."

Winston (Architect): "The architecture held under the hardest part: a non-authoritative candidate index for token resolution, a deterministic fold, and a clean fail-closed-then-replace composition. Wiring the live projection host is the next deliberate step."

Murat (Test Architect): "No-disclosure is now proven where it counts — over the wire, across the matrix, with a non-vacuous success contrast. The follow-ups are hardening, not gaps in the proof."

Alice (Product Owner): "Epic 4 can proceed. External confirmation stayed provenance, never approval, through all seven stories."
