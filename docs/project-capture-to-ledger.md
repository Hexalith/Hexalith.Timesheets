# Project capture-to-ledger workflow

The `Hexalith.Timesheets` HTTP host owns the opt-in composition for one tenant and
one Project. A contributor records and submits time. A configured Project
approver approves it and can append a correction. The ledger exposes the
effective approved evidence and, when requested, its superseded original with
approval and correction lineage.

## Provider bindings

| Provider | Source of authority |
| --- | --- |
| Tenant | Tenants supplies the actor's active membership and role through the EventStore gateway's `get-user-tenants` query. The tenant index must report current, complete evidence. |
| Party | Parties through the EventStore gateway (`PartyDetail` / `party-detail` on domain `party`) validates the contributor's Party in that tenant. |
| Project | Projects through the EventStore gateway validates the configured target and its lifecycle. |
| Activity | The Timesheets tenant Activity Type catalog supplies active types and Project restrictions. The selected catalog generation needs complete Project policy coverage from an authoritative rebuild. |
| Approval | The host configures Project approver Party IDs for the selected tenant and Project. Existing approval policy evaluates the actor and the requested action. |
| Evidence policy | The host supplies the tenant's approved retention, legal hold and comment sensitivity decisions. |
| Ledger reader | The Timesheets delivered Approved Time Ledger projection supplies tenant-scoped approved rows and their source lineage. Writes require an enrolled, healthy ledger generation. |

Set `Timesheets:ProjectWorkflow:Enabled` and supply the owning `TenantId`,
`ProjectId`, `ApproverPartyIds` and `EvidencePolicy` in that configuration section.
An enabled workflow with missing scope, approvers, or HTTPS authority origin
fails host startup.
Apply the tenant's approved evidence policy to `LegalHoldPolicyConfigured`,
`TenantRetentionOverridePolicyConfigured` and `CommentSensitivityPolicyConfigured`.
This composition suppresses projection comment text. It retains the configured
retention, legal hold and comment sensitivity gates.

Set `Timesheets:ProjectWorkflow:AuthorityGatewayEndpoint` to the HTTPS origin of the
EventStore gateway's authenticated ingress. Configure the SDK's authority client
under `EventStore:Authentication`. Enroll `tenants-get-user-tenants` in the
gateway catalog and grant the service identity `tenants:read`. Assign its
authenticated subject the `TenantOwner` role scoped to the enrolled tenant. The
schema-three catalog uses the authority credential's
`eventstore:surface=service` claim. Grant the service identity read access to
Party detail (`PartyDetail` / `party-detail` on domain `party`) in that tenant. Project lifecycle reads require an authenticated
workload identity with `projects.read`, the audience configured by Projects,
the `TenantOperator` or `TenantProjectAdministrator` role, and fresh Tenant
authorization for the enrolled tenant. On the gateway, include
`Hexalith.Projects.Queries.GetProject.v1` in
`Authentication:QueryAuthority:RequiredQueries:projects` so Projects receives
the verified caller binding. Include `QueryApprovedTimeLedger` in
`Authentication:QueryAuthority:RequiredQueries:timesheets` for the SDK ledger
query. The host uses the Timesheets workload identity on the existing Dapr
transport for owner command and status requests.

The reusable Server kernel supplies deny or unavailable defaults. The host
authorizes authenticated tenant and actor evidence against the providers and
refuses access when required authority is unavailable. Timesheets persists
sibling identifiers through EventStore. The Activity Type and ledger projections
consume delivered owner events.

## Entry points

Send human requests under the host's authenticated `HumanPolicy`. Use the same
`Idempotency-Key` of up to 128 characters when retrying the same mutation. The
authenticated subject must match the actor's Party ID. Confirmed mutations return
`204 No Content`, ledger reads return `200 OK`, and workflow refusals return an
empty `404 Not Found`. An observation deadline without a terminal EventStore
status returns an empty `503 Service Unavailable` with `Retry-After`. Retrying
with the same body and key can recover an observable status while the required
workflow providers continue to admit the request.
An exact `PublishFailed` status confirming one stored event returns `204`.
The release owner must rebuild the ledger before relying on that event's ledger
evidence. A terminal `TimedOut` status, a `Completed` status without verified
event-count evidence, a terminal publication failure without commit proof, or
a terminal `Rejected` status without verified domain rejection evidence returns
an empty `504 Gateway Timeout` with no `Retry-After`. A publication failure
without commit proof or a rejection returns `503` with `Retry-After` when
EventStore has armed a retry.
A `504` means the outcome is unknown. Verify the owner stream before
attempting the mutation under a new key.

| Method and path | Request contract |
| --- | --- |
| `POST /api/timesheets/time-entries` | Employee `RecordTimeEntry` for the enrolled Project and authenticated contributor. |
| `POST /api/timesheets/time-entries/{id}/submit` | `SubmitTimeEntriesForApproval` with exactly one selected entry that matches the path. |
| `POST /api/timesheets/time-entries/{id}/approve` | `ApproveTimeEntry` with the entry ID from the path. |
| `POST /api/timesheets/time-entries/{id}/corrections` | `CorrectApprovedTimeEntry` with the entry ID from the path. |
| `POST /api/timesheets/approved-ledger` | `QueryApprovedTimeLedger`. Set `IncludeSupersededRows` to include the original row. |

Capture, submission, and correction require current Activity Type eligibility.
Approval can proceed for an already submitted entry after its Activity Type is
deactivated.

Ledger reads return 50 rows by default. Timesheets caps its query payload page
size at 500 rows. An explicit paging override in the EventStore gateway query
envelope has a maximum of 200 rows. Follow the returned cursor with the same
filters. Each cursor is bound to the selected generation, its ETag, and the
snapshot position. A ledger write in the tenant invalidates open cursors. On an
empty `404` while following a cursor, start from the first page. The SDK ledger
query requires cursor paging when continuing; first-page `Offset: 0` is admitted
only without a cursor.

The EventStore SDK exposes the four Project command receivers on `POST /process`,
delivers the named `approved-time-ledger` projection on `POST /project/v2`,
rebuilds shared projection epochs on `POST /project/rebuild/shared/v1`, and
dispatches `QueryApprovedTimeLedger` on `POST /query`. The SDK receiver policies and
Timesheets internal-listener guard apply to these routes. The query route requires
SDK-verified delegated caller evidence. The signed aggregate ID must identify the
configured Project and match any Project filter in the payload.

## Dependency graph

The Release build and focused workflow tests used EventStore **5.8.0**, Projects
Contracts **2.1.1**, Parties Contracts **4.0.3**, and Tenants Contracts **8.1.2**
with .NET SDK **11.0.100**. Debug used the root-declared source revisions. The
local workflow tests exercised the EventStore aggregate actor and SDK routes
with in-memory state and controlled sibling gateway responses. All seven packed
consumers passed, including standalone Server, standalone Projections, and their
composed route catalog. The three sibling Contracts references belong to the
non-packed HTTP host.

## Story 6.8 deployment prerequisites

Platform owns the production-equivalent host and EventStore gateway activation,
the internal receiver and public ingress policies, and the release route
catalog. The tenant owner supplies a tenant with active membership, an active
Party and Project, a populated Activity Type catalog, designated approvers, and
approved evidence policy. Enroll the ledger writer and prepare an opening
generation through EventStore before serving commands. For existing owner
streams, rebuild from complete histories so ordinary delivery can validate
future suffixes against the correct prefix. Project commands and ledger reads
are withheld during a rebuild. During ordinary pending delivery, commands can
proceed while ledger reads wait for catch-up. Qualify a tenant volume whose
accumulated ledger fits the SDK shared rebuild candidate limit, which defaults
to 1 MiB. The encoded ledger snapshot must also fit the SDK's 256 KiB limit
for a single batch mutation.

Monitor the ledger's degraded status and SDK parking evidence. After two failed
fold attempts, the delivery is parked and the tenant's Project writes and
ledger reads are refused. For invalid evidence, rebuild from authoritative owner
histories once they can be folded, promote an epoch that covers the parked source
position, and resolve any remaining parking evidence through the SDK's
`SharedProjectionEpochCoordinator.ResolveDeliveryConflictsAsync` operation.

An oversized ledger mutation requires resolving the single-slot capacity limit
before restoring service. Rebuild finalization uses the same 256 KiB limit as
ordinary delivery. Keep the tenant's workflow closed until a supported storage
layout or SDK capacity change can hold its ledger, then qualify and promote the
rebuilt generation.

The release owner verifies the recorded events and ledger lineage after restart
and after projection rebuild, and repeats the cross-tenant refusals from a second
tenant.

## Story 6.8 qualification tooling and local scope

The repository supplies two repeatable qualification artifacts without mutating
deployed clusters or claiming deployed acceptance:

- **Deployed-target qualification CLI (`scripts/qualify_project_workflow.py`):**
  Requires explicit HTTPS URLs for the Timesheets host, SDK `/query`, and SDK
  `/process`, enrolled tenant/Project/Party/Activity Type/approver and second-tenant
  identifiers, bearer credentials and `TIMESHEETS_QUALIFY_DAPR_APP_TOKEN`, and
  `--sdk-sign-hook` for per-envelope SDK workload assertions. Provide a restart
  hook and choose a rebuild hook or the multi-owner HTTP
  `/project/rebuild/shared/v1` inputs with `TIMESHEETS_QUALIFY_REBUILD_ASSERTION`.
  Executes capture -> submit -> approve ->
  correction, restarts, rebuilds, follows cursor pagination with supported
  ledger filters, compares canonicalized row identities, effective values, and
  approval/correction lineage across pre-restart, post-restart, and post-rebuild
  human and SDK ledger reads, verifies that the shared snapshot ID changes across
  rebuild, repeats second-tenant wire-level write/read denials at every stage,
  and emits sanitized JSON and Markdown reports (zero tokens, secrets,
  PII, comments, or raw payloads). Exits non-zero on missing targets/credentials
  (`2`) or any mismatch/isolation violation (`1`). Verified against a loopback
  stub server by `scripts/tests/test_project_workflow_qualification.py` (re-exported
  by `scripts/test_qualify_project_workflow.py`). The release owner verifies zero
  persisted effects from deployed second-tenant probes using EventStore evidence.
  For an operator-hook rebuild, retain the EventStore generation promotion receipt
  alongside the CLI report. Ordinary ledger delivery can also change the snapshot ID.
- **Composed in-process qualification (`tests/Hexalith.Timesheets.IntegrationTests/ProjectWorkflowQualificationTests.cs`):**
  Verifies capture -> submit -> approve -> correction with populated comment
  suppression, recreated HTTP host and `AggregateActor` over retained
  EventStore, command-status, and read-model stores, post-restart same-key
  idempotent retry, HTTP `/project/rebuild/shared/v1` owner-event ledger rebuild
  (including mid-rebuild fail-closed refusals, post-rebuild live write/delivery
  continuity, and parked malformed-fold recovery via HTTP shared rebuild plus
  `ResolveDeliveryConflictsAsync`), exact row-ID/effective-value/lineage
  equality across six human and SDK ledger surfaces, repeated second-tenant
  denials at every stage, and C#-to-Python contract parity against
  `scripts/qualify_project_workflow.py`. Local in-process execution does not
  substitute for deployed qualification.

The [launch readiness record](launch-readiness.md) tracks deployed qualification,
named owners for unavailable deployed prerequisites, tenant and legal decisions,
FR14 evidence in Stories 3.6 and 3.7, and product UAT.
