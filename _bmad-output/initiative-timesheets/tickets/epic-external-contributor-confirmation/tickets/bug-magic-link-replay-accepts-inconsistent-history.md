---
id: 14
type: bug
title: "Magic-link replay accepts inconsistent history"
parent: epic-external-contributor-confirmation
covers: [R3, R4, R5]
context:
  - "_bmad-output/initiative-timesheets/deferred-work.md"
  - "_bmad-output/initiative-timesheets/architecture/architecture.md"
  - "_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md"
  - "docs/launch-readiness.md"
after: []
refined: true
hitl: false
risk: medium
severity: P2
---

# Magic-link replay accepts inconsistent history

## Description

DW-212 protects single-use confirmation when reading a proposed Time Entry. A later missing page can hide a terminal event. Conflicting duplicate metadata can also make history ambiguous.

## Reproduction

1. Use `EventStoreMagicLinkConfirmationCapabilityStateLoaderTests` with a proposed issuance. Supply owner sequence 1 with matching use, then sequence 2 with recording. Resolve the capability directly.
2. Replace only the second page at exclusive cursor 1 with HTTP 404 `MissingStream`. The local Debug probe changed from `Used` to `Issued`. Expect no capability.
3. Separately duplicate the same issuance at sequence 1. Change only global position from 0 to 12 or payload version from absent to 2. Both probes returned `Issued`. Expect refusal. Absent versus explicit version 1 remains compatible.

## Cause Hypothesis

The proposed-owner exception covers the whole paged read. Legacy duplicate comparison omits two gateway fields, even though exact replay already compares them.

## Acceptance Criteria

- **BUG-01 (R3)** WHEN the first proposed-owner request returns explicit 404 `MissingStream`, the capability loader shall allow empty owner history.
- **BUG-02 (R4)** IF a later owner page returns `MissingStream`, THEN the loader shall reject the incomplete history.
- **BUG-03 (R4)** IF same-sequence duplicates disagree on global position or effective payload version, THEN the loader shall reject that stream.
- **BUG-04 (R4)** WHEN otherwise equivalent legacy duplicates use absent and explicit payload version 1, the loader shall fold one event.
- **BUG-05 (R3)** WHEN complete history records consumption, the loader shall preserve that terminal state.
- **BUG-06 (R5)** IF history is incomplete or ambiguous, THEN token resolution shall return the existing opaque unavailable result.
- **Regression** WHEN behavior changes, regression tests shall demonstrate failure before correction and success afterward.
- **No-change proof** IF all cases already pass, THEN the builder shall record reproducible proof in Notes without changing behavior.

## Verification

Exercise direct capability lookup and indexed token resolution separately. Check strict workload confirmation replay independently.

| Case | Input | Observable result |
| --- | --- | --- |
| 01–02, 06 | Initial proposed owner missing versus later missing after a truncated page or advertised higher head. Also test missing issuance, existing owner, `MissingEvent`, bare 404 and wrong scope. | Only initial explicit proposed-owner absence permits the capability lookup. Token resolution still requires recorded entry and catalog evidence. |
| 02, 05–06 | Use on the first page, then missing continuation. Make any later read healthy. Restore the complete sequence as control. | Null capability, no second owner fold or catalog lookup after failure. Complete replay preserves use. No new issue or consumption. |
| 03–04 | On issuance and owner streams reverse duplicate order. Vary position (0/12 and 12/13) or version (null/2 and 1/2). Compare equal positions with null/1 and identical duplicates. | Conflicts deny in either order. Equivalent deliveries fold once. Preserve supported legacy wrappers, aliases and unprotected metadata. |
| 04–06 | Compare invalid-token response and diagnostics. Cancel or exhaust the read budget. Repeat existing gap, regression and duplicate tests. | No capability or entry, empty unavailable catalog on read failure, unchanged public refusal and no protected details. Propagate caller cancellation. |

## References

- parent — [External Contributor Confirmation](../epic-external-contributor-confirmation.md#requirements) and [local verification limits](../epic-external-contributor-confirmation.md#local-verification-during-the-deployment-hold)
- finding — [DW-212 proposed owner history](../../../deferred-work.md#dw-212-qualify-completeness-and-metadata-of-proposed-capability-owner-replay) and [dependency evidence](../../../deferred-work.md#replay-contracts-on-2026-12-20)
- architecture — [AD-5, exact confirmation](../../../architecture/architecture.md#ad-5--confirm-the-recorded-contribution-exactly-once-adopted)
- experience — [UJ-3, unavailable links](../../../ux-timesheets-2026-06-18/EXPERIENCE.md#uj-3-simon-confirms-supplier-time-through-magic-link-confirmation)

## Notes

- Medium risk, P2. An interrupted read can hide prior use. Preserve existing exact-evidence rules for other consumers. No blanket change to legacy decoding, token index authority or owner persistence.
