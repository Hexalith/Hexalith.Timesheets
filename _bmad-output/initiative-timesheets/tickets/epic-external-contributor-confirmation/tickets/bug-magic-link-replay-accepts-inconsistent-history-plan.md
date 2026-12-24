---
title: 'Magic-link replay accepts inconsistent history'
type: bugfix
ticket: 14
created: '2026-12-24'
status: done
baseline_revision: '68d1c446f2a0d754ae7eddf7ada4fd6d9b6520ca'
route: oneshot
route_source: auto
risk: medium
review: quick
review_source: pinned
lenses_ran: [quick]
review_loop_iteration: 0
context:
  - '_bmad-output/initiative-timesheets/deferred-work.md'
  - '_bmad-output/initiative-timesheets/architecture/architecture.md'
  - '_bmad-output/initiative-timesheets/ux-timesheets-2026-06-18/EXPERIENCE.md'
  - 'docs/launch-readiness.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Traces** R3, R4, R5

An interrupted proposed-entry read can hide prior usage. Duplicate events whose global positions or effective versions conflict can also appear trustworthy. Limit explicit missing-stream recovery to the first proposed-owner request and compare duplicate metadata before folding. Preserve legacy implicit version 1, exact workload evidence, terminal states, caller cancellation and opaque refusals.

</frozen-after-approval>

## Implementation Notes

Two local replay decisions and existing test fixtures cover BUG-01 through BUG-06. No change to contracts, persistence, index authority, deployment gates or Story 3.12. Accepted Story 3.13 edits were present before this build.

- BUG-01 and BUG-02. `EventStoreMagicLinkConfirmationCapabilityStateLoader` opts into initial absence only for the proposed owner. `AuthoritativeStreamReplay` checks the exclusive cursor, 404 and exact reason at the page read. The loader propagates cancellation even when the failed continuation returns a gateway exception at the same time.
- BUG-03 and BUG-04. Compare global position for every duplicate and effective payload version for legacy reads. Both exact replay consumers retain raw nullable version equality. The gateway contract at the pinned source `cb6cbff5` and tag `v7.5.1` agrees that null means version 1.
- BUG-05 and BUG-06. Loader tests interrupt a used owner once under each paging signal. Direct and indexed requests stop at cursors 0 and 1 without a catalog read. A fresh complete read preserves Used. Tests compare both streams in both duplicate orders, check scope, logging, read budgets and opaque failure, and retain the strict submission control in `TimeEntryConfirmationSubmissionServiceTests`. The concrete HTTP boundary test compares conflicts with an unknown token on all four routes.

### Reproduction

On main `68d1c446` with the accepted 3.13 changes, the 252 existing focused Debug cases passed. Adding the loader and submission controls gave 21 failures out of 288 on Debug source and Release packages. Four lost the use on a missing continuation, 16 accepted conflicting duplicates and one returned a capability instead of the opaque diagnostic failure. On uncorrected 7.5.1 package builds, the new concrete HTTP test also returned entry details for conflicting issuance. The no-change branch does not apply.

### Local verification on 2026-12-24

Fresh project builds passed 288 replay and strict submission cases and four focused HTTP cases on each graph. The public refusals matched on status, normalized body, byte length, media type and headers. All 12 Debug privacy checks passed. Both Release test projects resolved all six referenced EventStore packages to 7.5.1. A Release incremental rerun reused the uncorrected binary after the before-fix test. The results above use a separate fresh build.

Review added two second-read cases and three trace controls. The new cancellation and trace tests each failed before correction on Release. A separate Debug run reproduced the trace failure on a generated ID. After correction, each graph passed all 1,576 Server tests (including 290 focused) and 31 focused HTTP and privacy cases. Both graphs also passed 303 recording service and 99 combined recording and confirmation HTTP regression cases during this build.

The six independently built Debug suites passed 4,132 cases with eight opt-in or reserved skips before the review adjustments. The earlier HTTP class run passed 901 cases on Release and failed only the trace assertion on Debug. After correction the full Debug HTTP class passed 904 cases. These reruns overlap the broader suites. `git diff --check` passed.

`dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` failed before and after the patch with NU1903 on YamlDotNet 18.1.1 in Timesheets.AppHost and EventStore.Aspire. No fresh solution build or AppHost guard result. Keep audits, package versions, Platform 4.14 hold, blocked stories 3.6, 3.7, 3.12 and 6.8 and launch **FAIL** unchanged.

### Local acceptance decision

The user accepted BUG-01 through BUG-06 on 2026-12-24. This closes Story 3.14 and DW-212 locally. Story 3.12 remains blocked on EventStore. All deployment holds and launch classifications remain unchanged.

## Plan Change Log

## Review Triage Log

Quick review identified two medium and two low findings. All four were patched. No deferrals or rejected findings.

| Finding | Verdict and evidence |
|---|---|
| Random trace ID | Low. A legitimate 32-digit hexadecimal trace containing `a60b` failed the duration assertion. Recognize the complete state-read message format. Short traces and added duration text still fail the privacy check. |
| Cancellation on second replay | Medium. On Release 7.5.1 a cancelled indexed read returned unavailable when its second owner continuation threw. Check caller cancellation before logging either capability or entry failure. Test the second read with and without cancellation. |
| Stored history after refusal | Medium. Request counts could miss an appended event. Compare both stored streams before and after each HTTP request. |
| Generated identifiers | Low. Generic privacy sentinels missed the fixture's actual capability and entry IDs. Assert both are absent in the captured diagnostics for each route. |

## Verification

- Build the Debug source graph with warnings as errors. If the solution restore is blocked, build the test projects independently and record the limitation.
- Run the Server.Tests loader and submission classes before and after the correction. Exercise both lookup paths, first and later absence, both pagination signals, terminal use, duplicate order, strict comparison, cancellation and read budgets.
- Run the HTTP refusal and diagnostic privacy tests and confirm that incomplete replay reaches the same unavailable result. Check the published EventStore 7.5.1 path and run the wider local suites where available.

In separate `run-with-temp` copies, use `dotnet restore <project> -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` and `dotnet build <project> --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`. Repeat Server.Tests and IntegrationTests with Release and project references set to false. Run the respective xUnit executables with `-class` for `EventStoreMagicLinkConfirmationCapabilityStateLoaderTests`, `TimeEntryConfirmationSubmissionServiceTests` and `MagicLinkConfirmationHttpBoundaryTests`. Use `git diff --check` for whitespace.
