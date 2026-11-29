---
title: 'Require SDK evidence for Project workflow qualification'
type: 'bugfix'
created: '2026-11-29'
status: 'done'
route: 'oneshot'
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/implementation-artifacts/spec-6-8-qualify-the-deployed-project-workflow.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

Story 6.8 requires evidence from both human and SDK surfaces. The qualification
script can report success with SDK routes omitted, accept denial envelopes that
carry protected data, and accept rebuilds without a verified generation change.

Require both SDK endpoints before sending requests. Exercise correctly bound
second-tenant capture and check SDK denial bodies for disclosure. Require a
changed ledger snapshot ID between the reads immediately before and after
rebuild. Keep the deployed gate unfinished until the release owner runs the
qualification against an authorized deployed target.

</frozen-after-approval>

## Implementation Notes

The runner requires both SDK endpoints, an app-channel token, and a
per-envelope signer for deployed runs. Static assertions remain available for
explicit loopback fixtures. The stub tests cover missing inputs, capture owner
binding, SDK denial metadata and state disclosure, duplicate denial properties,
and stale, missing, or reused rebuild snapshot IDs. Successful reports include
the before-and-after snapshot hashes and describe the persisted-event check
owned by the release owner. The composed tests supply local persisted-event
observations.

The Debug/source solution restored and built with zero warnings and errors.
Python discovery passed 52 tests, including 15 qualification tests. The focused
`ProjectWorkflowQualificationTests` passed both composed cases. The guarded
AppHost command `run-with-temp env PYTHONDONTWRITEBYTECODE=1 timeout --signal=TERM 120s python3 scripts/run_isolated_magic_link_dapr.py --public-port 18080`
exited 1 at the shared Redis preservation observation before starting resources.

## Review Triage Log

| Finding | Verdict | Disposition |
| --- | --- | --- |
| Blanket `/process` denial can mask an unadmitted receiver | medium | Deployed admission evidence remains with the release owner. |
| A null owner state can independently cause submit, approve, and correct `NoOp` results | medium | Deployed stateful probe evidence remains with the release owner. The local fixture uses retained owner state. |
| Missing or malformed SDK signer inputs were detected after writes | high | The deployed configuration preflights signer arguments and receiver credentials. |
| Duplicate JSON properties could conceal denial body disclosure | medium | Both SDK denial parsers reject duplicate properties. |
| Ordinary delivery can change the snapshot ID | medium | The operator guide requires the EventStore promotion receipt with hook-driven rebuild reports. |
| Post-restart refusal checks separated the baseline read from rebuild | medium | All post-restart probes now run before sampling the baseline. A missing baseline ID stops the rebuild. |
| SDK reads could use a different snapshot with identical rows | medium | The runner checks human and SDK snapshot ID equality at every stage. |
| The success report omitted rebuild snapshot evidence and the persistence boundary | medium | The report records both snapshot hashes and the release owner's EventStore verification. |
