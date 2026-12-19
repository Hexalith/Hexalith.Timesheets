---
title: Reject malformed UTF-16 in redacted finance export rows
type: bugfix
ticket: 2
created: '2026-12-19'
status: done
baseline_revision: 'baf38730b9a2a81a7302cf83a5cffc8dda3506d0'
route: oneshot
route_source: auto
risk: high
review: thorough
review_source: pinned
lenses_ran: [blind-hunter, edge-case-hunter, verification-gap, intent-alignment]
review_loop_iteration: 0
context:
  - AGENTS.md
  - README.md
  - _bmad-output/initiative-timesheets/architecture/architecture.md
  - _bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md
  - _bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-require-a-durable-audit-before-delivering-finance-output-plan.md
---

<frozen-after-approval reason="human-owned intent">

## Intent

**Traces:** R12, R13

Two different correction reasons with lone surrogates can produce identical v1 JSON bytes. The CSV omits the reason, so a retry can release rows that the receipt cannot distinguish. Reject malformed text in the redacted rows before hashing. Preserve valid v1 receipts, CSV bytes, disclosure rules and side-effect-free preview.

Under the same request, neither malformed reason may create or recover a receipt. A well-formed reason containing a literal replacement character must still commit once and recover unchanged.

</frozen-after-approval>

## Implementation Notes

Accepted on 2026-12-19 as part of the [Story 6.2 finance receipt decision](tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-require-a-durable-audit-before-delivering-finance-output-plan.md#acceptance-decision). Installed-host recovery remains open.

This focused [Story 6.2 follow-up](tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-require-a-durable-audit-before-delivering-finance-output-plan.md) can reuse the receipt text check, the service's redaction boundary and the existing actor fixture. No schema or storage change is needed.

The actor and custom-recorder tests both reproduced delivery with malformed input. A separate disposable probe verified one actor receipt across both malformed reasons and literal U+FFFD. The service uses a private copy of the v1 Web options with `ExportRowStringConverter` to validate nested strings with the existing receipt rune check. This leaves the row contract and CSV writer intact. The preview contract explicitly avoids reading lineage.

## Plan Change Log

Review strengthened the compatibility evidence with two fixed digests captured from the pre-change writer. The production logic was unchanged by review.

## Review Triage Log

All four reviewers completed. Seven distinct findings were addressed, four medium and three low. No new deferrals.

| Finding | Verdict and action |
| --- | --- |
| Old receipts cannot reveal prior replacement | Low. Documented that only original evidence can resolve the ambiguity. Rewriting receipts would break v1 compatibility. |
| Preview documentation promised identical gating | Low. Clarified the generation-only check. The existing preview test forbids reading lineage. |
| A digest computed from current output could drift with the serializer | Medium. Pinned the pre-change v1 JSON and CSV hashes for a valid pair and U+FFFD. |
| All four reviewers identified a missing exact value check | Medium. Compared the supplied reason with both delivered reasons and compared the two CSV strings. |
| Recovery could appear to pass without reading the stream | Medium. Asserted a read of the original owner, no resubmission and one unchanged event ID. |
| Single-row cases missed partial delivery | Medium. Supplied a valid first page and malformed second page to the custom recorder tests. |
| Redaction success covered only current text | Low. Excluded malformed current and previous comments independently and verified the retained corrected comment. |

## Verification

Both regressions failed before the fix and passed afterward. The [Story 6.2 verification commands](tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-require-a-durable-audit-before-delivering-finance-output-plan.md#verification) passed with 3,658 successes, eight default skips and no failures across six suites. The reviewed solution built without warnings. The 64 compiled probes, 43 focused cases, 355 Python tests and whitespace checks passed. The actor fixture provides local evidence only.
