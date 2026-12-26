# Deferred Work

## Work during the deployment hold

### Confirmation retry check on 2026-12-24

The original [Story 3.12](tickets/epic-external-contributor-confirmation/tickets/story-retry-confirmation-after-a-retained-terminal-decision.md) blocker was reproduced with EventStore 7.5.1 and Debug source `cb6cbff5`. After temporary authority loss, the actor retained a terminal decision with zero events. Repeating the request after recovery returned 403 even across restart. Repairing status could only reproduce that decision. The upstream ticket was **Authorize a workload retry after a retained no-op** in Hexalith.EventStore.

### Confirmation retry verification on 2026-12-25

The [standalone package catalog](../../Directory.Packages.props) selects EventStore **7.6.0**. Its seven resolved NuGet packages identify the same revision as the Debug source checkout used for this confirmation retry check, `7642e92e54ded6f5337a0ab8f86929b34c1ce515`. Caller-supplied catalogs remain independent.

The [receiver](../../src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs) signals temporary loss of authority before dispatch using the [published contract](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Contracts/Commands/WorkloadRetry.cs). After reauthorization and fresh owner readback, the [workload SDK](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Client/Gateway/WorkloadRetryExtensions.cs) requests one actor-authorized successor. Only the server-assigned audit instant can change. Definitive denials and legacy no-ops without evidence remain closed.

**DW-195 is done locally.** [Story 3.12 verification and review](tickets/epic-external-contributor-confirmation/tickets/story-retry-confirmation-after-a-retained-terminal-decision-plan.md#local-acceptance-decision) covered concurrent retries after restart, absent status, and lost duplicate and successor replies. The actor retained one confirmation. Authorized replay recovered the same owner event without another submission. Both configurations passed the confirmation, authorization and recording regressions. The fixture uses an in-process handler and actor with an adapted gateway and in-memory stores. Installed transport remains unqualified.

**[DW-201, split-owner AppHost admission](#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) is done locally.** The [2026-12-26 isolated `--route-catalog` pass](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/README.md) (`run-dindwddu`, exit 0) verified live split-owner admission, SDK binding, owned Dapr 1.18.7 mTLS transport, writer activation, the full persisted magic-link journey (`MagicLinkLiveDaprTests` 1/1 in `46.210s`), gateway replacement (`aspire resource eventstore restart` -> `identity_replaced: true`, `same_dcp_parent: true`, `old_identity_exited: true`), matching pre- and post-restart serving readbacks at schema v3 / generation 1 / epoch 1, unchanged source/assets, and complete owned cleanup. The paired [2026-12-26 isolated `--security-smoke` pass](../implementation-artifacts/evidence/6-6/20261226T181030Z-dw-201-security-smoke-pass/README.md) (`run-6qrl6zij`, exit 0, after human-approved pruning of stale test keys in shared `dapr_redis` DB0 and Option 1 runner scoping for EventStore 7.6.0's mandatory route-catalog `/ready`) verified live Aspire `17.0.2` CLI-bundle DCP/dashboard ownership, kernel socket `/health` `200` before and after checks, Keycloak `26.8` loopback-only HTTPS (`CERT_REQUIRED` + `check_hostname=True`) generated credential/claim handoff, byte-identical source/assets, complete owned cleanup (`containers_removed: 3`, Keycloak removed, `21/21` processes gone), and shared `dapr_redis` + `dapr_scheduler` preservation (`matches: true`).

### Replay contracts on 2026-12-20

As of 2026-12-25, all four replay tickets passed local acceptance.

| Priority | Finding and follow-up | Readiness | Acceptance boundary |
| --- | --- | --- | --- |
| 1 | [DW-196 · 3.11 Recording publication](tickets/epic-external-contributor-confirmation/tickets/bug-recording-succeeds-without-verified-publication.md) | Done locally | A stored batch without verified completion cannot yield 202. Preserve recovery when EventStore repairs completion. |
| 2 | [DW-195 · 3.12 Retained confirmation](tickets/epic-external-contributor-confirmation/tickets/story-retry-confirmation-after-a-retained-terminal-decision.md) | Done locally | EventStore 7.6.0 authorizes a single successor from retained temporary-loss evidence. Preserve the logical ID and verify the owner event. |
| 3 | [DW-198 · 3.13 Retained v2 comment](tickets/epic-external-contributor-confirmation/tickets/bug-restart-rejects-retained-v2-recording-comments-plan.md#local-acceptance-decision) | Done locally | Require proof of the same pre-existing batch before dispatch and after verified completion. Keep v3 for fresh comments. |
| 4 | [DW-212 · 3.14 Capability history](tickets/epic-external-contributor-confirmation/tickets/bug-magic-link-replay-accepts-inconsistent-history-plan.md#local-acceptance-decision) | Done locally | Refuse interrupted owner reads and conflicting duplicates. Retain the initial proposed-owner absence exception. |

**Historical dependency check at Timesheets `8caff1b9c5940438cf5c0e78f0a25e63cf923883`.** The [standalone catalog](../../references/Hexalith.Builds/Props/Directory.Packages.props#L27) at `97622f43` selects EventStore **7.0.1** for packages. Debug uses the [source checkout](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Server/Actors/AggregateActor.CommandRecovery.cs#L169) at `dd6675c3`. Compared with tag `v7.0.1` (`d05f325e`), the repair implementation, idempotency checker, submit handler, command contracts and stream event fields agree. A caller-supplied catalog or installed image needs its own verification.

- **Publication.** An exact terminal duplicate with a retained successful, non-withheld result and positive event count can repair missing status or a matching domainless `Received` placeholder. This requires definitive observation and a conditional write. The [repair tests](../../references/Hexalith.EventStore/tests/Hexalith.EventStore.Server.Tests/Actors/CommandRecoveryIntegrityTests.cs#L113) exercise the boundary. Repaired `Completed` can omit the sequence. Verify the exact ordered owner batch. The [submit response](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Server/Pipeline/SubmitCommandHandler.cs#L909) alone cannot prove publication. At that revision [the observer](../../src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs#L869) could return success on two absent probes. The [failed publication restart test](../../tests/Hexalith.Timesheets.IntegrationTests/ExternalContributionRecordingPersistenceTests.cs#L135) expected that result. The current regression is `RecordingWithFailedPublicationRefusesAfterRestartWhenStatusIsLostAsync`. See [3.11 gateway evidence](tickets/epic-external-contributor-confirmation/tickets/bug-recording-succeeds-without-verified-publication-plan.md#gateway-evidence) for the 7.5.0 release and newer source checkout.
- **Confirmation.** A transient receiver denial can become a [zero-event decision](../../src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs#L472). The [actor](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Server/Actors/IdempotencyChecker.cs#L145) distinguishes recoverable work from retained terminal duplicates. The ordinary workload operation gives Timesheets no safe way to reopen a terminal no-op. Repairing a positive recording cannot resolve that case.
- **Comments.** At that revision the [recording service](../../src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs) used preflight status presence to admit historical policy. A [v2 policy](../../src/Hexalith.Timesheets.Contracts/Policies/TimeEntryCommentPolicy.cs#L30) carries no server export decision. Story 3.13 checks current access and requires the same evidence before dispatch and after repaired completion.
- **Capability reads.** At that revision the loader caught missing streams around the entire owner read. Story 3.14 limits the [proposed-owner exception](../../src/Hexalith.Timesheets.Server/MagicLinks/EventStoreMagicLinkConfirmationCapabilityStateLoader.cs#L445) to the initial request in [shared replay](../../src/Hexalith.Timesheets.Server/MagicLinks/AuthoritativeStreamReplay.cs). Legacy duplicates must agree on position and effective version. The [gateway contract](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Contracts/Streams/StreamReadEvent.cs) defines omitted payload version as one. Exact replay still compares the raw versions.

**Local evidence only.** Existing Debug executables passed 1,343 Server cases and 66 focused integration cases (52 recording, 14 confirmation). Disposable service probes reproduced the status, version and paging differences recorded in the tickets. The actor-backed HTTP fixture supplies a gateway adapter. This evidence does not qualify installed transport or runtime behavior.

### Other open findings on 2026-12-25

Of 214 numbered findings, 201 are done and 13 remain open. **[DW-205 · 6.11 SDK ledger freshness and paging](#dw-205-carry-approved-ledger-lifecycle-and-paging-through-the-sdk-gateway) is done locally** (PR #6, merged as `78b5ef7`, with standalone code review patches in `f7ad804` and zero deferred findings) and **[DW-201 · AppHost admission](#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) is done locally** (`run-dindwddu` + `run-6qrl6zij`, both exit 0). The four completed replay tickets stay closed. No remaining Timesheets story is ready independently of staging or external prerequisites.

| Finding | Owner and next step | What still prevents closure |
| --- | --- | --- |
| [DW-211 · Submit status](#dw-211-preserve-authoritative-http-status-on-eventstore-submit-exceptions) | EventStore can reproduce and correct the client independently. | Timesheets needs a verified SDK that preserves the HTTP status before rechecking refusal and uncertainty handling. |
| [DW-199 · Historical actor](#dw-199-verify-historical-actor-identity-on-completed-external-recording-receipts) | Timesheets and EventStore can prepare the receipt comparison below. | An authorized history owner must establish supported subject mappings before tightening acceptance. |
| DW-19 · Historical commit | Keep the governance context recorded against `ee76a92`. | Historical discrepancy only. Leave Git history intact. |

The other **ten** findings require installed evidence. Keep them with the existing blocked stories. Each row needs its own result, even where one approved run supplies several observations.

| Finding | Owning story | Evidence still needed |
| --- | --- | --- |
| DW-86 · Activity Type ownership | 3.6 · Magic-link continuity | Certify capability and entry histories, including an empty inventory. Verify approved remediation for any affected histories. |
| DW-113 · Management identity | 3.6 | Verify production tenant and Party authority for issue and revoke. Check persisted effects and unchanged state on refusal. |
| DW-132 · Read models | 3.6 | Inventory installed components and prior layouts. Verify both index and catalog against certified histories through a fenced rebuild or migration. |
| DW-137 · Legacy continuity | 3.6 | Verify each owner's delivery sequence from certified histories and reconcile the four previously pending deliveries. Candidate rows cannot establish checkpoints. |
| DW-143 · Migration authority | 3.6 | Prove the installed provider and ingress bind the intended operator to the certified operation and evidence. The local default denies access. |
| DW-145 · Automatic delivery | 3.6 | Correlate subscriber delivery, persisted index update and owner checkpoint without manual dispatch. |
| DW-119 · Link visibility | 3.6 | The host already registers the index. Time committed issuance to persisted visibility and first successful resolution against the approved budget, separately from delivery attribution. |
| DW-194 · Bootstrap latency | 3.6 | Measure ordinary and streamed bootstrap under automatic delivery against effective client deadlines. Verify cancellation and obsolete-writer fencing. |
| DW-203 · Sibling provenance | 6.8 · Deployed Project workflow | Capture production-equivalent Party and Project query evidence. Distinguish current projection-backed Party metadata from Project snapshot evidence in the payload. |
| DW-204 · Receiver latency | 6.8 | Measure sibling lookups and ledger readiness inside the receiver against installed actor and command budgets. Client elapsed time alone cannot establish this. |

Release must verify the installed digest and target. Use the [magic-link handoff](../../docs/deployed-magic-link-qualification-handoff.md#bind-the-acceptance-run) for the approved scope and certified inventories. Keep 3.7 refusal privacy across ingress, sidecar and application independent. For [Project qualification](../../docs/project-capture-to-ledger.md#story-68-qualification-tooling-and-local-scope), keep ingress closed pending approved `project-staging`, catalog and ingress controls, Tenant and Legal approval. Require separate restart and rebuild authority, ledger parity, comment suppression and unchanged second-tenant state.

The unnumbered review notes also contain historical observations. Both [external endpoints](../../src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs) now resolve the workload context and use the injected clock. The [Project evidence policy](../../src/Hexalith.Timesheets/Runtime/ProjectWorkflow/ProjectWorkflowEvidencePolicy.cs) scopes its override to the workflow and configured tenant. Keep initial approval policy changes, comment policy changes, the idempotency retention window and installed diagnostics outside the four tickets. The retry checks assume unchanged policy and a retained command identity.

Platform 4.14 staging and deployment remain on hold. Keep 3.6 magic-link continuity, 3.7 refusal privacy and 6.8 deployed Project qualification blocked and in progress. Project approval excludes all four FR14 routes. Preserve all [launch gates](../../docs/launch-readiness.md) and **FAIL**.

### Completed local work on 2026-12-19

On 2026-12-19 the three deployment stories remain blocked. All three local bugs below (DW-213, DW-207, and DW-214) are implemented, reviewed, and marked done. Their [verification limits](tickets/epic-external-contributor-confirmation/epic-external-contributor-confirmation.md#local-verification-during-the-deployment-hold) preserve every deployment gate.

| Order | Local ticket | Local check |
| --- | --- | --- |
| 1 | [DW-213 · Direct recording timestamps](tickets/epic-external-contributor-confirmation/tickets/bug-direct-recording-accepts-a-default-submission-timestamp.md) | Send default and non-UTC instants through the direct receiver with automatic submission. Verify zero owner events. A valid UTC control should record and submit once. A stored default instant can prevent projection. |
| 2 | [DW-207 · Explicit publication failure](tickets/epic-external-contributor-confirmation/tickets/bug-recording-reports-success-after-publication-fails.md) | With command status unavailable, verify that an explicit publication failure cannot become a success from stored events alone. Compare an in-flight response under the same deadline and identity. |
| 3 | [DW-214 · Magic-link refusals](tickets/epic-external-contributor-confirmation/tickets/bug-magic-link-issue-and-use-keep-polling-after-refusal.md) | For issue and use, distinguish definitive refusal from ambiguous transport failure. Check prompt termination on refusal, bounded observation on uncertainty, cancellation and exact readback without duplicate effects. |

The [managed project context](../../AGENTS.md#timesheets) was refreshed in `8caff1b` on 2026-12-20. It now points to the initiative and records twelve commands, five projections, one query and [AppHost SDK 17.0.1](../../src/Hexalith.Timesheets.AppHost/Hexalith.Timesheets.AppHost.csproj).

### Review reconciliation on 2026-12-19

- Story 6.10 remains done. The [production review follow-up](plan-6-10-period-recovery-review-follow-up.md#review-triage-log) records 34 dispositions and the [post-hardening follow-up](plan-6-10-period-recovery-post-hardening.md#review-triage-log) covers 22 more. The original checklists predate those fixes. The managed route inventory refresh remains separate.
- The [deployed magic-link evidence](../../docs/deployed-magic-link-qualification-handoff.md#evidence-required-for-each-deferral) and [Project acceptance](../../docs/project-capture-to-ledger.md#story-68-qualification-tooling-and-local-scope) stay open. Local work cannot authorize either run.

## Findings

### DW-1: Codex hooks hard-code this machine path and still call deleted bmad-story-automator.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md"), 2026-10-25
source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md
archived: 2026-10-25

### DW-2: BMAD party-mode, forge-idea, and customization-merge tests do not pin the 6.12 override behavior.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md"), 2026-10-25
source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md
archived: 2026-10-25

### DW-3: bmad-loop hook can crash on non-UTF-8 stdin.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md"), 2026-10-25
source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md
archived: 2026-10-25

### DW-4: bmad-loop event filenames are not sanitized for path separators.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md"), 2026-10-25
source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md
archived: 2026-10-25

### DW-5: Copilot agent wrappers do not cover every installed BMAD skill.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md"), 2026-10-25
source_spec: _bmad-output/implementation-artifacts/spec-move-submodules-to-references.md
archived: 2026-10-25

### DW-6: Historical Epic 5 planning artifacts still describe sibling-only Works checkout ownership.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md"), 2026-10-25
source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md
archived: 2026-10-25

### DW-7: The move-spec review log still describes Story 5.3 as draft or backlog.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md"), 2026-10-25
source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md
archived: 2026-10-25

### DW-8: Move-spec `DependencyDirectionTests` assertions miss some slash and quote forms of a root Exists probe.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md"), 2026-10-25
source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md
archived: 2026-10-25

### DW-9: The managed bmad:context block is stale relative to the Story 5.3 Works checkout pin.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md"), 2026-10-25
source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md
archived: 2026-10-25

### DW-10: Move-spec ScaffoldGovernanceTests treat any path starting with `references/` as under references/.

status: done 2026-10-21
origin: migrated from legacy ledger ("source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md"), 2026-10-25
source_spec: _bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-consume-the-umbrella-owned-hexalith-works-checkout-plan.md
archived: 2026-10-25

### DW-11: The `bmad:context` block was added to `../../AGENTS.md`, `../../CLAUDE.md`, and `.github/copilot-instructions.md` although this story deferred editing those files, and it ships stale: it never states the `references/Hexalith.Works` rule the story exists to pin, says "README omits Works.Tests", pins the superseded SDK `10.0.302`, and rewrites a sentence the shared baseline header declares normalized across the Codex, Claude, and Copilot entry points.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-3-consume-umbrella-owned-hexalith-works-checkout (2026-09-12)"), 2026-10-25
archived: 2026-10-25

### DW-12: The `references/Hexalith.EventStore` pin bump changes the AppHost's composed security topology (`AddHexalithEventStoreSecurity` now creates generated secret parameters and injects `HEXALITH_EVENTSTORE_CLIENT_USERNAME`/`_PASSWORD` into Keycloak), guarded only by a text read of `Program.cs` in `ScaffoldGovernanceTests`. An Aspire hosting test belongs to a later infrastructure story, since the AppHost is deliberately a minimal scaffold.

origin: migrated from legacy ledger ("Deferred from: code review of spec-5-3-consume-umbrella-owned-hexalith-works-checkout (2026-09-12)"), 2026-10-25
location: Program.cs
reason: The `references/Hexalith.EventStore` pin bump changes the AppHost's composed security topology (`AddHexalithEventStoreSecurity` now creates generated secret parameters and injects `HEXALITH_EVENTSTORE_CLIENT_USERNAME`/`_PASSWORD` into Keycloak), guarded only by a text read of `Program.cs` in `ScaffoldGovernanceTests`. An Aspire hosting test belongs to a later infrastructure story, since the AppHost is deliberately a minimal scaffold.
status: done 2026-10-25

evidence: The `references/Hexalith.EventStore` pin bump changes the AppHost's composed security topology (`AddHexalithEventStoreSecurity` now creates generated secret parameters and injects `HEXALITH_EVENTSTORE_CLIENT_USERNAME`/`_PASSWORD` into Keycloak), guarded only by a text read of `Program.cs` in `ScaffoldGovernanceTests`. An Aspire hosting test belongs to a later infrastructure story, since the AppHost is deliberately a minimal scaffold.

Update 2026-10-25: The compiled security-construction probe now executes actual Keycloak environment callbacks, verifies unique generated secret parameter references for the username/password and application channels without resolving values, then builds/disposes without Start/Run. The 67/67 current compiled probes pass. This closes construction coverage only; runtime smoke remains DW-67/DW-106/DW-166. See [current verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md) and [the approved spec](../implementation-artifacts/spec-five-apphost-security-runtime-deferrals.md).

resolution 2026-10-26: Current local Debug/source qualification passes: 199 Python regressions, 67 actual compiled probes and the complete unskipped persisted security/journey/restart run `run-y2ktjsim`. Exact source/asset identity, native NuGet DCP ownership, generated credentials, owned cleanup and shared preservation are recorded in [verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md). Deployed acceptance and launch FAIL remain open.

### DW-13: `docs/launch-readiness.md:21` misstates the imported Builds catalog: it claims Dapr `1.18.4`, Aspire Hosting `13.4.6`, `Microsoft.FluentUI.Components` `4.11.6`, while the catalog at both the old (`35c3d1e`) and new (`a32cb42`) pin has `Dapr.AspNetCore` `1.18.5`, `Aspire.Hosting` `13.5.3`, `Microsoft.FluentUI.AspNetCore.Components` `5.0.0-rc.5-26219.1`. Story 5.2 evidence, already wrong at baseline. (Resolved 2026-10-18 by Story 5.2: the launch-readiness package section no longer states those values; its current verdict rows, the prerelease waiver row, and `architecture.md` version notes now carry catalog versions that `LaunchReadinessTests` derives from the imported catalog.)

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-3-consume-umbrella-owned-hexalith-works-checkout (2026-09-12)"), 2026-10-25
archived: 2026-10-25

### DW-14: `src/Hexalith.Timesheets.AppHost/KeycloakRealms/hexalith-realm.json` hardcodes `admin-pass`, `tenant-a-pass`, `tenant-b-pass`, `readonly-pass`, and `no-tenant-pass`, where the upstream file it was copied from uses `__HEXALITH_*_PASSWORD__` substitution placeholders. Pre-existing and outside the diff; the EventStore pin bump widens the drift.

origin: migrated from legacy ledger ("Deferred from: code review of spec-5-3-consume-umbrella-owned-hexalith-works-checkout (2026-09-12)"), 2026-10-25
location: src/Hexalith.Timesheets.AppHost/KeycloakRealms/hexalith-realm.json
reason: `src/Hexalith.Timesheets.AppHost/KeycloakRealms/hexalith-realm.json` hardcodes `admin-pass`, `tenant-a-pass`, `tenant-b-pass`, `readonly-pass`, and `no-tenant-pass`, where the upstream file it was copied from uses `__HEXALITH_*_PASSWORD__` substitution placeholders. Pre-existing and outside the diff; the EventStore pin bump widens the drift.
status: done 2026-10-25

evidence: `src/Hexalith.Timesheets.AppHost/KeycloakRealms/hexalith-realm.json` hardcodes `admin-pass`, `tenant-a-pass`, `tenant-b-pass`, `readonly-pass`, and `no-tenant-pass`, where the upstream file it was copied from uses `__HEXALITH_*_PASSWORD__` substitution placeholders. Pre-existing and outside the diff; the EventStore pin bump widens the drift.

Update 2026-10-25: The five fixed-password accounts were replaced with one generated-client account using the platform helper's ${HEXALITH_EVENTSTORE_CLIENT_USERNAME}/${HEXALITH_EVENTSTORE_CLIENT_PASSWORD} contract. Tenant, Timesheets-domain and permission claim mappers remain; credential handoff refuses unresolved values. Realm and compiled-reference checks pass. Actual realm startup/authentication remains in DW-67. See [current verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md) and [the approved spec](../implementation-artifacts/spec-five-apphost-security-runtime-deferrals.md).

resolution 2026-10-26: Current local Debug/source qualification passes: 199 Python regressions, 67 actual compiled probes and the complete unskipped persisted security/journey/restart run `run-y2ktjsim`. Exact source/asset identity, native NuGet DCP ownership, generated credentials, owned cleanup and shared preservation are recorded in [verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md). Deployed acceptance and launch FAIL remain open.

### DW-15: Reconcile the overall launch-readiness verdict while Stories 3.6 and 5.1 remain open (owner: Story 5.1).

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-09-12)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`
archived: 2026-10-25

### DW-16: `AGENTS.md:92`, `CLAUDE.md:92`, and `.github/copilot-instructions.md:92` still say the `../../global.json` SDK is `10.0.302`, now two steps behind the approved `10.0.401`. The fix edits agent-context files and the spec's Never clause assigns agent-guidance synchronization to Story 5.1; the existing ledger entries above describe the pre-baseline drift and should be refreshed when 5.1 runs. (Update 2026-10-18: `../../global.json` now pins `10.0.402`, so the entry points are three steps behind the current pin; the sync remains Story 5.1's.)

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-09-12)"), 2026-10-25
archived: 2026-10-25

### DW-17: `docs/launch-readiness.md:78` still records the overall release decision as `CONCERNS`, while `_bmad-output/implementation-artifacts/epic-5-context.md:19` (rewritten in this change) and the approved 2026-09-12 course correction both require `FAIL` until Stories 3.6 and 5.1 close. Final release classification belongs to Story 5.1. Note that the same change cites proposal §7 as approval evidence for its prerelease waiver while not honoring §3/§4 of the same document. (Update 2026-10-18: the record now says `Overall release decision: FAIL`; this bullet is superseded by the moved Story 5.1 entry at the top of this section, which keeps the final classification open.)

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-09-12)"), 2026-10-25
archived: 2026-10-25

### DW-18: The AppHost SDK `13.5.3` and `AspireUseCliBundle=true` change orchestration-runtime dependency resolution, but no test loads or starts the host: `ScaffoldGovernanceTests` parses the csproj XML and `LaunchReadinessTests` asserts prose. The only runtime proof is a one-off manual `aspire start` smoke run. An `Aspire.Hosting.Testing` lane would pull Docker/Keycloak into the default ArchitectureTests path, so it belongs to the later infrastructure story — the existing entry above covers only the composed security topology and should be widened to cover CLI-bundle resolution. (Update 2026-10-18: the Option 2 decision removed the CLI bundle; the AppHost now restores `Aspire.Hosting.Orchestration` and `Aspire.Dashboard.Sdk` from NuGet at `13.6.1`, so no CLI-bundle resolution remains to test. The remaining start-the-host gap stays with the infrastructure-owned automated AppHost runtime smoke entry.)

status: done 2026-10-25
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-09-12)"), 2026-10-25
archived: 2026-10-25

### DW-19: Commit `ee76a92` is messaged `build: align SDK and Aspire package baseline` but also rewrites roughly 60 lines of Epic 5 governance text (`archive-v6/epic-5-context.md`). Correcting the message requires a history rewrite.

origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-09-12)"), 2026-10-25
location: epic-5-context.md
reason: Commit `ee76a92` is messaged `build: align SDK and Aspire package baseline` but also rewrites roughly 60 lines of Epic 5 governance text (`archive-v6/epic-5-context.md`). Correcting the message requires a history rewrite.
status: open

evidence: Commit `ee76a92` is messaged `build: align SDK and Aspire package baseline` but also rewrites roughly 60 lines of Epic 5 governance text (`archive-v6/epic-5-context.md`). Correcting the message requires a history rewrite.

### DW-20: Commit `ee76a92` was made directly on `main`; the shared agent guidance says to branch first. Already committed, so the correction is procedural.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-09-12)"), 2026-10-25
archived: 2026-10-25

### DW-21: A lagging EventStore replica reporting `LatestSequence` equal to the last returned sequence would let `EventStoreMagicLinkConfirmationCapabilityStateLoader.ReadAllEventsAsync` treat a stale prefix as a complete history, folding a Revoked/Used capability as still Issued and leaving the link reusable. Unverified: settled by whether `ReadStreamAsync` guarantees read-your-writes/linearizable reads against the writing actor. Would be high severity if confirmed.

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
location: n/a
reason: A lagging EventStore replica reporting `LatestSequence` equal to the last returned sequence would let `EventStoreMagicLinkConfirmationCapabilityStateLoader.ReadAllEventsAsync` treat a stale prefix as a complete history, folding a Revoked/Used capability as still Issued and leaving the link reusable. Unverified: settled by whether `ReadStreamAsync` guarantees read-your-writes/linearizable reads against the writing actor.
status: done 2026-10-26

<a id="deferred-from-code-review-of-3-6-implement-eventstore-backed-magic-link-state-loading-2026-09-13"></a>
legacy_section: Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)
evidence: A lagging EventStore replica reporting `LatestSequence` equal to the last returned sequence would let `EventStoreMagicLinkConfirmationCapabilityStateLoader.ReadAllEventsAsync` treat a stale prefix as a complete history, folding a Revoked/Used capability as still Issued and leaving the link reusable. Unverified: settled by whether `ReadStreamAsync` guarantees read-your-writes/linearizable reads against the writing actor. Would be high severity if confirmed.

resolution 2026-10-26: The specific lagging-replica premise is superseded by current SDK source routing to the owning AggregateActor and its state-cache metadata barrier. Twelve persisted-owner cases include issuance-only loader evidence against used/revoked/expired owners and corrected scope across recreation. This closes the stated local replay/use mechanism; deployed actor/authority qualification remains under Story 3.6. Exact commands, receipts and scope are in [consistency verification](../implementation-artifacts/tests/five-magic-link-consistency-deferrals.md). Launch remains FAIL.

### DW-22: The stream paging loop (`EventStoreMagicLinkConfirmationCapabilityStateLoader.cs:307`) has no page or event cap, so a gateway returning `IsTruncated` pages indefinitely causes unbounded memory growth and a hung external magic-link request. Not demonstrated reachable with a trusted gateway.

status: done 2026-10-25
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
archived: 2026-10-25

### DW-23: Non-`Fresh` catalog states (`Stale`, `Rebuilding`, `Degraded`, `Unknown`) are collapsed to `Unavailable` by the loader, losing the explicit freshness vocabulary AC2 requires. Fail-closed behavior is preserved. Resolution depends on how the catalog-freshness decision item is settled.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
archived: 2026-10-25

### DW-24: The valid-path HTTP acceptance is proven with `ITimesheetsAccessGuard` replaced by `ScriptedAccessGuard` and `IEventStoreGatewayClient` replaced by `ScriptedEventStoreGateway`, so the claim that valid links succeed "in the live host" exceeds the evidence; production `DenyAllTimesheetsTenantAccessValidator`/`DenyAllContributorPartyValidator` still deny. The fail-closed defaults are intentional per CLAUDE.md and cannot change without a story that wires real validators.

status: done 2026-10-25
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
archived: 2026-10-25

### DW-25: `src/Hexalith.Timesheets.AppHost` declares no `eventstore` resource, so the gateway's default target does not exist in the local topology. Topology changes are forbidden by the spec's Never clause and CLAUDE.md.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
archived: 2026-10-25

### DW-26: The tenant-wide Activity Type catalog is persisted under the magic-link-scoped key `timesheets:magic-links:activity-type-catalog:{tenant}:v1` while `TenantActivityTypeCatalogProjectionHandler` declares itself canonical writer for the whole tenant catalog, inviting a second divergent writer later. Changing a persisted state key is a data migration, not a direct correction.

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
location: n/a
reason: The tenant-wide Activity Type catalog is persisted under the magic-link-scoped key `timesheets:magic-links:activity-type-catalog:{tenant}:v1` while `TenantActivityTypeCatalogProjectionHandler` declares itself canonical writer for the whole tenant catalog, inviting a second divergent writer later. Changing a persisted state key is a data migration, not a direct correction.
status: done 2026-10-25

evidence: The tenant-wide Activity Type catalog is persisted under the magic-link-scoped key `timesheets:magic-links:activity-type-catalog:{tenant}:v1` while `TenantActivityTypeCatalogProjectionHandler` declares itself canonical writer for the whole tenant catalog, inviting a second divergent writer later. Changing a persisted state key is a data migration, not a direct correction.
resolution_2026_10_25: Canonical tenant catalog ownership now lives in Contracts.Models.ActivityTypes.TenantActivityTypeCatalogReadModelAddress. Writer and loader use it; the old Server facade delegates. The exact v1 physical key/store/slot remain compatibility contracts, avoiding an unapproved data migration. Evidence: six-suite implementation run (2640 passed, five declared skips, zero failures/errors), followed by the passing post-review build, affected bootstrap/release checks and six isolated NuGet consumers; see `_bmad-output/implementation-artifacts/tests/five-read-model-boundaries/README.md`.
resolution_spec: _bmad-output/implementation-artifacts/spec-five-read-model-boundary-deferrals.md

### DW-27: Story artifact and agent context are stale after this change: `3-6-…md` Completion Notes still claim the index "has no live `IDomainProjectionHandler` wiring" and that the loader folds the catalog from a domain-wide (`aggregateId: null`) read — both now false; the File List omits all eight new files; and the CLAUDE.md "Known pitfalls" entry about the unwired `MagicLinkTokenHashCapabilityIndexProjection` is obsolete. The fix edits spec and agent-context files.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
archived: 2026-10-25

### DW-28: Authorization for the EventStore domain-service route group mapped by `app.UseEventStoreDomainService()` (`/process`, `/replay-state`, `/query`, `/project`, `/project/v2`, the rebuild routes and `/admin/operational-index-metadata`). These are reachable anonymously on the Timesheets host, which registers no authentication or authorization middleware, alongside the anonymous magic-link routes; `MagicLinkConfirmationHttpBoundaryTests.cs:792` shows an anonymous `POST /project/v2` returning `200 OK` while mutating the token-hash index and the trust-bearing catalog read model. Per code-review decision 2 (2026-09-14) the auth scheme belongs to the platform: the Hexalith baseline forbids a domain module re-implementing hosting/DAPR plumbing. Raise upstream against Hexalith.EventStore; `docs/launch-readiness.md` records sidecar/network isolation as the interim control.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
archived: 2026-10-25

### DW-29: Harden projection and loader correctness across the Story 3.6 review patch items that are not part of live-host catalog freshness.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-30: Move the shared magic-link read-model and address shapes to Hexalith.Timesheets.Contracts and drop the Projections to Server project reference.

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
location: n/a
source_spec: none
reason: Split from the Story 3.6 remediation intent (2026-09-14) as an independently shippable goal; code-review decision 3 resolved to option A. `Hexalith.Timesheets.Projections` references `Hexalith.Timesheets.Server` and `Hexalith.EventStore.DomainService` to reach four shapes, inverting layering and satisfying `Kernel_projects_do_not_reference_runtime_hosting_ui_or_direct_persistence_packages` in letter only because it string-matches direct `Include` values.
status: done 2026-10-25

summary: Move the shared magic-link read-model and address shapes to Hexalith.Timesheets.Contracts and drop the Projections to Server project reference.
evidence: Split from the Story 3.6 remediation intent (2026-09-14) as an independently shippable goal; code-review decision 3 resolved to option A. `Hexalith.Timesheets.Projections` references `Hexalith.Timesheets.Server` and `Hexalith.EventStore.DomainService` to reach four shapes, inverting layering and satisfying `Kernel_projects_do_not_reference_runtime_hosting_ui_or_direct_persistence_packages` in letter only because it string-matches direct `Include` values. Moves `MagicLinkTokenHashCapabilityIndexEntry`, `MagicLinkTokenHashCapabilityIndexReadModel`, `MagicLinkTokenHashCapabilityIndexProjection`, and `MagicLinkActivityTypeCatalogReadModelAddress`.
resolution_2026_10_25: Pure index DTOs and policy options moved to Contracts; the now SDK-bound index helper, reader/builder and stored payload wrappers moved to shared ReadModels. Projections no longer references Server. All 26 relocated public types retain their full names with Server type forwarding; the old four-file proposal was expanded to cover current dependencies. Evidence: six-suite implementation run (2640 passed, five declared skips, zero failures/errors), followed by the passing post-review build, affected bootstrap/release checks and six isolated NuGet consumers; see `_bmad-output/implementation-artifacts/tests/five-read-model-boundaries/README.md`.
resolution_spec: _bmad-output/implementation-artifacts/spec-five-read-model-boundary-deferrals.md

### DW-31: Bind the EventStore gateway target and API token through IConfiguration/options instead of process environment variables at registration time.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-32: Record the two Story 3.6 review documentation outcomes in docs/launch-readiness.md.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-33: Strengthen the Story 3.6 test suite where assertions cannot currently catch the regressions they imply.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-13)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-34: Eight prior-round deferred goals re-verified against the current tree and confirmed still accurate; not re-filed.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-14)"), 2026-10-25
source_spec: _bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md
archived: 2026-10-25

### DW-35: The kernel-reference fitness rule cannot observe what Hexalith.Timesheets.Projections pulls in transitively.

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-14)"), 2026-10-25
location: DependencyDirectionTests.cs:111-130
source_spec: _bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md
reason: `DependencyDirectionTests.cs:111-130` reads only direct `Include` attribute values via `ReadIncludeValues`, so the new `Hexalith.EventStore.DomainService` project reference — which carries `FrameworkReference Microsoft.AspNetCore.App` and `PackageReference Dapr.AspNetCore` — enters the kernel closure with `Kernel_projects_do_not_reference_runtime_hosting_ui_or_direct_persistence_packages` still green. Ledger decision 3 (move the four shared shapes to `Hexalith.Timesheets.Contracts` and drop the `Projections`→`Server` reference) removes the leak and is the better fix than adding transitive-closure checks to the rule.
status: done 2026-10-25

summary: The kernel-reference fitness rule cannot observe what Hexalith.Timesheets.Projections pulls in transitively.
evidence: `DependencyDirectionTests.cs:111-130` reads only direct `Include` attribute values via `ReadIncludeValues`, so the new `Hexalith.EventStore.DomainService` project reference — which carries `FrameworkReference Microsoft.AspNetCore.App` and `PackageReference Dapr.AspNetCore` — enters the kernel closure with `Kernel_projects_do_not_reference_runtime_hosting_ui_or_direct_persistence_packages` still green. Ledger decision 3 (move the four shared shapes to `Hexalith.Timesheets.Contracts` and drop the `Projections`→`Server` reference) removes the leak and is the better fix than adding transitive-closure checks to the rule.
resolution_2026_10_25: Static and evaluated Debug/source and Release/package tests now prohibit Server in the owned Projections/ReadModels closure. The boundary record explicitly retains the required EventStore DomainService composition and its intentional platform runtime closure; removing Server is not claimed to remove that SDK closure. Evidence: six-suite implementation run (2640 passed, five declared skips, zero failures/errors), followed by the passing post-review build, affected bootstrap/release checks and six isolated NuGet consumers; see `_bmad-output/implementation-artifacts/tests/five-read-model-boundaries/README.md`.
resolution_spec: _bmad-output/implementation-artifacts/spec-five-read-model-boundary-deferrals.md

### DW-36: The repeated agent-context finding is consolidated into the canonical open 2026-09-16 Story 3.6 entry below.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of story-3.6 (2026-09-14)"), 2026-10-25
archived: 2026-10-25

### DW-37: Sprint-status header count disagrees with the story.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of story-3.6 (2026-09-14)"), 2026-10-25
archived: 2026-10-25

### DW-38: `RuntimeRegistrationTests` mutate process-wide environment variables.

status: done 2026-10-25
origin: migrated from legacy ledger ("Deferred from: code review of story-3.6 (2026-09-14)"), 2026-10-25
archived: 2026-10-25

### DW-39: Move the shared magic-link read-model and address shapes to Hexalith.Timesheets.Contracts and drop the Projections to Server project reference.

origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
location: n/a
source_spec: none
reason: Split from the Story 3.6 remaining-work intent (2026-09-15); the user chose to ship projection/loader correctness plus its falsifying tests first. Re-verified open at `fe82c7d`: `Hexalith.Timesheets.Projections.csproj:13,16` still reference `Hexalith.Timesheets.Server` and `Hexalith.EventStore.DomainService`.
status: done 2026-10-25

<a id="deferred-from-bmad-build-scope-split-of-story-36-remaining-work-2026-09-15"></a>
legacy_section: Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)
summary: Move the shared magic-link read-model and address shapes to Hexalith.Timesheets.Contracts and drop the Projections to Server project reference.
evidence: Split from the Story 3.6 remaining-work intent (2026-09-15); the user chose to ship projection/loader correctness plus its falsifying tests first. Re-verified open at `fe82c7d`: `Hexalith.Timesheets.Projections.csproj:13,16` still reference `Hexalith.Timesheets.Server` and `Hexalith.EventStore.DomainService`. Carries the earlier decision-3 entry forward unchanged.
resolution_2026_10_25: Resolved together with DW-30: Projections consumes Contracts and ReadModels independently of Server, including the SDK-dependent helpers and payload wrappers added since the original four-shape proposal. Forwarding, persisted shape and both dependency-mode checks pass. Evidence: six-suite implementation run (2640 passed, five declared skips, zero failures/errors), followed by the passing post-review build, affected bootstrap/release checks and six isolated NuGet consumers; see `_bmad-output/implementation-artifacts/tests/five-read-model-boundaries/README.md`.
resolution_spec: _bmad-output/implementation-artifacts/spec-five-read-model-boundary-deferrals.md

### DW-40: Bind the EventStore gateway target and API token through IConfiguration/options instead of process environment variables at registration time.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-41: Record the Hexalith.Timesheets.ServiceDefaults ownership handover to the EventStore SDK in docs/launch-readiness.md.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-42: Synchronize Story 3.6 tracking artifacts and the three agent-context entry points with the delivered implementation.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-43: Restore loader fold integrity for same-sequence events and remove the inert de-duplication path.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-projection-write-and-fold-correctness.md`
archived: 2026-10-25

### DW-44: Make the kernel's EventStore gateway registrations independent so a pre-registered client cannot suppress them.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-projection-write-and-fold-correctness.md`
archived: 2026-10-25

### DW-45: Settle whether a rebuild plan may carry LastWrite for an existing read-model row that comes back without an ETag.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-projection-write-and-fold-correctness.md`
archived: 2026-10-25

### DW-46: Guard the magic-link index rebuild path against null-deserialized entry fields the way the catalog path now guards freshness.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-projection-write-and-fold-correctness.md`
archived: 2026-10-25

### DW-47: Guard the catalog rebuild candidate's Items collection against JSON-null the way its freshness is guarded.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-projection-write-and-fold-correctness.md`
archived: 2026-10-25

### DW-48: Extend ProjectionEventReader's wire-payload hardening beyond EventTypeName to SerializationFormat and Payload.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-projection-write-and-fold-correctness.md`
archived: 2026-10-25

### DW-49: Reconcile the two rebuild handlers' malformed-candidate exception types.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: bmad-build scope split of story 3.6 remaining work (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-projection-write-and-fold-correctness.md`
archived: 2026-10-25

### DW-50: Decide how loaders should treat unknown future events in authority streams.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-51: Add a total read budget if realistic aggregate history can amplify one magic-link request.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-52: Prove or close the stale-snapshot authorization risk across the loader's separate reads.

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-15)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
reason: Capability, Time Entry, and catalog state are loaded separately, so a concurrent mutation can occur between snapshots. The default topology is not live and the downstream append/concurrency behavior is outside this chunk; the decisive evidence is whether dispatch can commit based on stale loader state without EventStore optimistic revalidation.
status: done 2026-10-26

summary: Prove or close the stale-snapshot authorization risk across the loader's separate reads.
evidence: Capability, Time Entry, and catalog state are loaded separately, so a concurrent mutation can occur between snapshots. The default topology is not live and the downstream append/concurrency behavior is outside this chunk; the decisive evidence is whether dispatch can commit based on stale loader state without EventStore optimistic revalidation.

resolution 2026-10-26: Local processing revalidates current serialized owner facts and terminal history. Persisted actor recreation cases deny stale HTTP/loader evidence without another effect. The approved processing-snapshot policy bounds catalog races; it does not provide cross-aggregate atomicity or latest-source visibility. Story 3.6 deployed qualification remains open. Exact commands, receipts and scope are in [consistency verification](../implementation-artifacts/tests/five-magic-link-consistency-deferrals.md). Launch remains FAIL.

### DW-53: Wire and prove an EventStore resource in the default live AppHost topology.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-54: Preserve explicit non-Fresh catalog state only when the no-disclosure bundle can represent it safely.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-55: Correct the launch-readiness UI revisit condition to match the FrontComposer policy.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-15)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-56: Unknown future capability or Time Entry authority events are silently ignored after otherwise valid state. Every event emitted by current producers is recognized; a current or planned authorization-changing event would settle whether unknown-event tolerance can make a stale link usable.

status: done 2026-10-25
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading rerun (2026-09-15)"), 2026-10-25
archived: 2026-10-25

### DW-57: Capability, Time Entry, and catalog are read as separate snapshots without a final capability revision check. Establish whether downstream EventStore dispatch can commit from this stale loaded state without optimistic revalidation; the default topology does not currently provide that live path.

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading rerun (2026-09-15)"), 2026-10-25
location: n/a
reason: Capability, Time Entry, and catalog are read as separate snapshots without a final capability revision check. Establish whether downstream EventStore dispatch can commit from this stale loaded state without optimistic revalidation; the default topology does not currently provide that live path.
status: done 2026-10-26

evidence: Capability, Time Entry, and catalog are read as separate snapshots without a final capability revision check. Establish whether downstream EventStore dispatch can commit from this stale loaded state without optimistic revalidation; the default topology does not currently provide that live path.

resolution 2026-10-26: Current owner revalidation and processing-snapshot semantics are proven locally: blocked authorization retains its validated catalog snapshot and a subsequent decision sees the update. Terminal/corrected owner persistence survives actor recreation. No cross-aggregate transactional or latest-source claim is made; deployed acceptance remains open. Exact commands, receipts and scope are in [consistency verification](../implementation-artifacts/tests/five-magic-link-consistency-deferrals.md). Launch remains FAIL.

### DW-58: Non-`Fresh` catalog states collapse to one `Unavailable` bundle instead of preserving the AC2 freshness vocabulary. This real Medium gap remains deferred because preserving individual states requires changing the approved no-disclosure bundle contract.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading rerun (2026-09-15)"), 2026-10-25
archived: 2026-10-25

### DW-59: Decide whether contributor confirmation remains valid after a Time Entry has already been approved or corrected.

origin: migrated from legacy ledger ("Deferred from: build review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-2 (2026-09-16)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-2.md`
reason: `ValidateConfirmationScope` and `TimeEntry.ValidateExternalConfirmation` accept an otherwise-valid recorded contribution without excluding approved or corrected lifecycle state. The stories say confirmation must not itself approve, lock, or correct the entry, but do not define whether those prior transitions disqualify confirmation.
status: done 2026-10-25

<a id="deferred-from-build-review-of-spec-3-6-implement-eventstore-backed-magic-link-state-loading-2-2026-09-16"></a>
legacy_section: Deferred from: build review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-2 (2026-09-16)
summary: Decide whether contributor confirmation remains valid after a Time Entry has already been approved or corrected.
evidence: `ValidateConfirmationScope` and `TimeEntry.ValidateExternalConfirmation` accept an otherwise-valid recorded contribution without excluding approved or corrected lifecycle state. The stories say confirmation must not itself approve, lock, or correct the entry, but do not define whether those prior transitions disqualify confirmation. An explicit product policy for confirmation relative to approval and correction would settle the risk.

resolution_2026_10_25: Closed by the user-approved 2026-10-25 recommendation: otherwise valid scoped external confirmation remains eligible after approval or correction and adds contributor evidence only. Named HTTP lifecycle cases verify unchanged approval, lock, correction values/identifiers, persisted confirmation/use evidence and replay refusal. See spec-five-magic-link-eligibility-deferrals.md and tests/five-magic-link-eligibility-deferrals.md; changed scope still refuses confirmation.

### DW-60: Determine whether capability folds must reject illegal transition sequences found in EventStore history.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: build review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-2 (2026-09-16)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-2.md`
archived: 2026-10-25

### DW-61: Determine whether Time Entry folds must reject lifecycle events in illegal orders found in EventStore history.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: build review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-2 (2026-09-16)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-2.md`
archived: 2026-10-25

### DW-62: Decide whether contributor confirmation must check Activity Type availability the way the display path does.

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-16)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-2.md`
reason: `DescribeAsync` gates on `TryResolveDisplayLabel`, which requires `IsActive && IsAvailableForCapture`, while `ConfirmAsync` receives no `ActivityTypeCatalogReadModel` at all, so `ValidateConfirmationScope` cannot see availability. An Activity Type deactivated after issuance therefore yields GET 403 / POST 200 and confirmation still emits its event.
status: done 2026-10-25

<a id="deferred-from-code-review-of-3-6-implement-eventstore-backed-magic-link-state-loading-2026-09-16"></a>
legacy_section: Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-16)
summary: Decide whether contributor confirmation must check Activity Type availability the way the display path does.
evidence: `DescribeAsync` gates on `TryResolveDisplayLabel`, which requires `IsActive && IsAvailableForCapture`, while `ConfirmAsync` receives no `ActivityTypeCatalogReadModel` at all, so `ValidateConfirmationScope` cannot see availability. An Activity Type deactivated after issuance therefore yields GET 403 / POST 200 and confirmation still emits its event. The 2026-09-16 remediation tightened display, confirm, and adjust symmetrically for tenant ownership but left availability asymmetric. Carried as BH-01 / R2-EC-01 / R3-BH-01 / R3-EC-01 across four review loops, each citing a prior ledger entry that did not exist; this is the first entry.
resolution_note: The preceding evidence is historical. The 2026-09-18 decision selected confirm-as-is: confirmation describe may display the recorded tenant-owned Activity Type after deactivation, while issuance and adjustment describe retain capture-availability checks. Implemented by `887db4718bf611f9ea505fe7500b2c6ef53c27d1` on 2026-10-03; `DescribeAsync` no longer requires those flags and the former GET 403 / successful POST mismatch no longer describes confirmation. Retain this ledger entry for traceability without closing it or re-opening the settled confirmation decision; adjustment policy remains separately deferred below.

resolution_2026_10_25: Closed in this approved five-item batch with current retired-type confirmation proof. The historical resolution_note and its then-current retention instruction are preserved; this dated disposition supersedes that retention decision without reopening confirm-as-is. Display and authoritative commit require fresh, unambiguous tenant-owned recorded-type evidence while permitting retirement. Adjustment policy is resolved separately by DW-73; Project restrictions remain open in DW-63. See tests/five-magic-link-eligibility-deferrals.md.

### DW-63: Decide whether the tenant Activity Type catalog must represent per-Project restriction rules for magic-link selection.

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-16)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-2.md`
reason: The magic-link path consumes the tenant catalog, while project restriction availability is computed only by `TenantActivityTypeCatalogProjection.ProjectForProject`. A tenant-owned Activity Type that is restricted for a given Project can therefore still be selected for a Project target through issuance and adjustment.
status: done 2026-10-26

summary: Decide whether the tenant Activity Type catalog must represent per-Project restriction rules for magic-link selection.
evidence: The magic-link path consumes the tenant catalog, while project restriction availability is computed only by `TenantActivityTypeCatalogProjection.ProjectForProject`. A tenant-owned Activity Type that is restricted for a given Project can therefore still be selected for a Project target through issuance and adjustment. Carried as BH-02 / R2-BH-04 / R3-BH-02 across three review loops, each citing a prior ledger entry that did not exist; this is the first entry.

resolution 2026-10-26: Approved policy is implemented: Project restrictions govern new issuance and adjustment selection, while historical confirmation is retained. The canonical tenant catalog carries source-preserving policy materialization; missing/legacy/incomplete/stale/foreign/malformed/ambiguous evidence denies Project selection. Work targets perform no inferred Project lookup. Existing deployments require a certified complete catalog rebuild. Exact commands, receipts and scope are in [consistency verification](../implementation-artifacts/tests/five-magic-link-consistency-deferrals.md). Launch remains FAIL.

### DW-64: Refresh the agent-context files that still describe the token-hash index as unwired.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-16)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-2.md`
archived: 2026-10-25

### DW-65: Implement durable, atomic magic-link confirmation and adjustment persistence for unfinished Story 3.3/3.4 behavior.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: build planning for Story 3.6 (2026-09-17)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-3.md`
archived: 2026-10-25

### DW-66: Remove the launch-readiness instruction to scaffold forbidden Timesheets UI projects.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: build review of Story 3.6 review-evidence increment (2026-09-17)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-3.md`
archived: 2026-10-25

### DW-67: Add automated AppHost runtime smoke evidence for the resolved Aspire and Keycloak package graph.

origin: migrated from legacy ledger ("Deferred from: build review of Story 3.6 review-evidence increment (2026-09-17)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-3.md`
reason: Existing fitness tests inspect AppHost source and project text but do not start the topology, so an Aspire SDK/package incompatibility can compile while `security` or `timesheets` fails at runtime. An automated Aspire testing lane changes package and topology scope excluded by this increment and remains infrastructure-owned.
status: done 2026-10-26

summary: Add automated AppHost runtime smoke evidence for the resolved Aspire and Keycloak package graph.
evidence: Existing fitness tests inspect AppHost source and project text but do not start the topology, so an Aspire SDK/package incompatibility can compile while `security` or `timesheets` fails at runtime. An automated Aspire testing lane changes package and topology scope excluded by this increment and remains infrastructure-owned.

Update 2026-10-25: The existing isolated runner now has explicit --security-smoke startup, security/eventstore/timesheets readiness, actual generated-credential authentication and scope checks, and owned cleanup/preservation. The 2026-10-25 attempt refused unchanged admission because the foreign Dapr application parties-five-erasure-20261025 was present. Nothing started; no runtime closure is claimed. See [current verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md) and [the approved spec](../implementation-artifacts/spec-five-apphost-security-runtime-deferrals.md).

resolution 2026-10-26: Current local Debug/source qualification passes: 199 Python regressions, 67 actual compiled probes and the complete unskipped persisted security/journey/restart run `run-y2ktjsim`. Exact source/asset identity, native NuGet DCP ownership, generated credentials, owned cleanup and shared preservation are recorded in [verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md). Deployed acceptance and launch FAIL remain open.

### DW-68: Decide whether authoritative Time Entry folds must reject approved-correction events without a preceding approval transition.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: build review of Story 3.6 review-evidence increment (2026-09-17)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-3.md`
archived: 2026-10-25

### DW-69: Decide whether Time Entry aggregate and evidence-projection folds must reject nested adjustment-scope disagreement the way the magic-link loader now does.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-3.md (2026-09-17)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-3.md`
archived: 2026-10-25

### DW-70: Decide whether magic-link Time Entry folding must reject correction `PreviousValues` whose recorded scope disagrees with folded state.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-3.md (2026-09-17)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-3.md`
archived: 2026-10-25

### DW-71: Rewrite historical Story 3.6 Completion Notes that still describe the token-hash index as unwired.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-4.md (2026-09-17)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-4.md`
archived: 2026-10-25

### DW-72: Confirm whether Aspire publishes the Timesheets internal HTTP endpoint off the pod network when `isExternal` is omitted.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading (2026-09-18)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-73: Decide whether a magic-link adjustment may move a Time Entry off a retired recorded Activity Type.

origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md (2026-10-03)"), 2026-10-25
location: MagicLinkConfirmationCapabilityCommandService.cs:246
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md`
reason: `DescribeAdjustmentAsync` passes `requireCaptureAvailability: true` for the recorded `capabilityState.ActivityTypeId`. `AdjustAsync` (`MagicLinkConfirmationCapabilityCommandService.cs:246`) checks only the requested `command.ActivityTypeId`, and `ValidateAdjustmentScope` does not tie the two together.
status: done 2026-10-25

<a id="deferred-from-code-review-of-spec-3-6-implement-eventstore-backed-magic-link-state-loading-6md-2026-10-03"></a>
legacy_section: Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md (2026-10-03)
legacy_context: Increment `887db47^..887db47` (confirmation display and host verification patches).
summary: Decide whether a magic-link adjustment may move a Time Entry off a retired recorded Activity Type.
evidence: `DescribeAdjustmentAsync` passes `requireCaptureAvailability: true` for the recorded `capabilityState.ActivityTypeId`. `AdjustAsync` (`MagicLinkConfirmationCapabilityCommandService.cs:246`) checks only the requested `command.ActivityTypeId`, and `ValidateAdjustmentScope` does not tie the two together. After deactivation the adjust GET returns the opaque 403, while a POST naming another active tenant type returns 202. Pre-existing: `887db47` changed only confirmation display.

resolution_2026_10_25: Closed by the user-approved 2026-10-25 recommendation: adjustment may replace a retired recorded type with an active type allowed by the supplied catalog capture gates. Display and submission require valid historical recorded-type evidence; selecting the retired type again refuses without partial domain writes. HTTP persisted previous/adjusted evidence and replay controls pass. Project-specific restriction evidence remains open under DW-63. See tests/five-magic-link-eligibility-deferrals.md.

### DW-74: Reconcile the launch-readiness package waiver rows with the current imported catalog, and scope the fitness pin to those rows.

status: done 2026-10-18
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md (2026-10-03)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md`
archived: 2026-10-25

### DW-75: Capture the cause of the 2026-10-03 AppHost smoke in which the Timesheets resource did not stay up.

origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md (2026-10-03)"), 2026-10-25
location: src/Hexalith.Timesheets.AppHost/Program.cs:22
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md`
reason: `aspire wait timesheets` exited 18; `aspire describe` showed Timesheets `Finished` and security `Unhealthy`. No console log, exit code or exception was recorded.
status: done 2026-10-26

summary: Capture the cause of the 2026-10-03 AppHost smoke in which the Timesheets resource did not stay up.
evidence: `aspire wait timesheets` exited 18; `aspire describe` showed Timesheets `Finished` and security `Unhealthy`. No console log, exit code or exception was recorded. `src/Hexalith.Timesheets.AppHost/Program.cs:22` still states that the host "comes up and fails closed". This extends the existing AppHost runtime-smoke entry (2026-09-18 section, "Add automated AppHost runtime smoke evidence…") and does not replace it.

resolution 2026-10-26: Superseded historical diagnosis. The exact October 3 cause remains unknown because no console exception or application-exit receipt survives. Archived DW-82 separately records the October 4 port-8080 collision and exit 134; the later public-port override fixes that demonstrated conflict, and October 26 local qualification supplies successor startup/journey proof. No cause is retroactively attributed to October 3. See [reconciliation](../implementation-artifacts/tests/five-local-runtime-evidence-deferrals.md#historical-startup-reconciliation).

### DW-76: Register an authentication scheme so the host's trusted-context accessor can receive tenant and actor claims in a deployment.

origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md (2026-10-03)"), 2026-10-25
location: src/Hexalith.Timesheets/Program.cs
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md`
reason: Neither `src/Hexalith.Timesheets/Program.cs` nor `AddEventStoreDomainService` calls `AddAuthentication`/`UseAuthentication`. `HttpContextTimesheetsTrustedContextAccessor` therefore reads an anonymous principal, and administrator issue/revoke fail closed in a deployment.
status: done 2026-10-25

summary: Register an authentication scheme so the host's trusted-context accessor can receive tenant and actor claims in a deployment.
evidence: Neither `src/Hexalith.Timesheets/Program.cs` nor `AddEventStoreDomainService` calls `AddAuthentication`/`UseAuthentication`. `HttpContextTimesheetsTrustedContextAccessor` therefore reads an anonymous principal, and administrator issue/revoke fail closed in a deployment. The 2026-10-03 HTTP tests inject claims through a test `IStartupFilter`. The concern pairs with the upstream route-group authorization entry above. Update 2026-10-09: workload authentication now runs through the SDK and Timesheets host, but supplies no Timesheets `tenant_id` or Party actor claim. The remaining management-identity work is cross-referenced in the public-route compatibility entry below.
resolution_note: Superseded diagnosis / open identity handoff (2026-10-22), verified in `../implementation-artifacts/spec-close-five-historical-story-tracking-deferrals.md`. The SDK registers workload authentication and the host invokes authentication/authorization middleware; existing credential tests reject missing/forged assertions. This closes only the historical no-scheme/no-middleware diagnosis. Production tenant/Party identity remains open under “Supply trusted tenant and actor identity to production magic-link management routes”; fixture claims and local Development bindings are not deployed identity evidence. See `_bmad-output/implementation-artifacts/tests/five-historical-story-tracking-deferrals.md`.

resolution_2026_10_25: Closed only for the superseded no-scheme/no-middleware diagnosis after rerunning composed HTTP credential regressions. The host authentication/authorization middleware and SDK workload scheme already exist. Missing/forged credentials are rejected, while production tenant/Party identity remains open in DW-113; fixture claims do not close it. Original evidence and resolution_note are preserved. See tests/five-magic-link-eligibility-deferrals.md.

### DW-77: Reconcile the 37 unchecked Story 3.6 `[Review][Patch]` items before the story is marked done.

status: done 2026-10-04
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md (2026-10-03)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md`
archived: 2026-10-25

### DW-78: Refresh the agent-context SDK version and build instruction.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md (2026-10-03)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-6.md`
archived: 2026-10-25

### DW-79: Preserve the external Works reference's Configuration so the bare Timesheets solution build selects the intended dependency mode.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: build guidance review patches for Story 3.6 (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-7.md`
archived: 2026-10-25

### DW-80: Restore a working `dotnet test` path for the Timesheets test projects under SDK `10.0.401`.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-7.md (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-7.md`
archived: 2026-10-25

### DW-81: Extend the agent-context refresh entry above ("Refresh the agent-context SDK version and build instruction") to cover the test runner, now that the Build decision is made.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-7.md (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-7.md`
archived: 2026-10-25

### DW-82: Resolve the fixed Timesheets AppHost public port 8080 colliding with other Hexalith AppHosts.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-7.md (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-7.md`
archived: 2026-10-25

### DW-83: Bring test method names in line with the baseline PascalCase rule.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-8.md (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-8.md`
archived: 2026-10-25

### DW-84: Make the AppHost endpoint comment use the declared endpoint name.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-8.md (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-8.md`
archived: 2026-10-25

### DW-85: Semantic analysis of escaped or computed configuration keys and escaped C# property identifiers remains outside the bounded source fitness check.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: alternate-configuration and literal-parsing patches for Story 3.6 (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-9.md`
archived: 2026-10-25

### DW-86: Perform the deployed magic-link Activity Type ownership inventory and approved remediation before rollout.

origin: migrated from legacy ledger ("Deferred from: historical review reconciliation for Story 3.6 (2026-10-04)"), 2026-10-25
location: docs/launch-readiness.md
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-10.md`
reason: The tenant-only issuance, adjustment and loader policy is implemented, but no deployed capability or TimeEntry history access was available during this build. `docs/launch-readiness.md` retains the release owner’s obligation to inventory affected histories, obtain authorization for correction, revoke/reissue affected capabilities, and explicitly accept or separately remediate legacy shapes.
status: open

<a id="deferred-from-historical-review-reconciliation-for-story-36-2026-10-04"></a>
legacy_section: Deferred from: historical review reconciliation for Story 3.6 (2026-10-04)
summary: Perform the deployed magic-link Activity Type ownership inventory and approved remediation before rollout.
evidence: The tenant-only issuance, adjustment and loader policy is implemented, but no deployed capability or TimeEntry history access was available during this build. `docs/launch-readiness.md` retains the release owner’s obligation to inventory affected histories, obtain authorization for correction, revoke/reissue affected capabilities, and explicitly accept or separately remediate legacy shapes. The original historical review item is now marked Defer for this remaining deployment work; no migration-free claim is made.

### DW-87: Record correlation-safe projection transport-failure outcomes without logging exception payloads or protected material.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: historical review reconciliation for Story 3.6 (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-10.md`
archived: 2026-10-25

### DW-88: Decide whether to retain the test-only static magic-link index Rebuild helper or retire its unsupported surface.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: historical review reconciliation for Story 3.6 (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-10.md`
archived: 2026-10-25

### DW-89: Complete store-component isolation and optimistic-concurrency enforcement in the projection and HTTP read-model doubles.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: historical review reconciliation for Story 3.6 (2026-10-04)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-10.md`
archived: 2026-10-25

### DW-90: State the status intent of future build specs as "in-progress until finalization" so reviews stop re-raising the settled finalization question.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-91: Replace the drifted `docs/launch-readiness.md` line pointers in the spec-6 waiver-reconciliation entry with the row names.

status: done 2026-10-18
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-92: Authorize admin issue/revoke/expire requests before the loader replays capability streams or reads the tenant catalog.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-93: Reconcile the agent guidance "Leave `AddTimesheetsServerKernel` fail-closed" with the spec-mandated EventStore loader registration in the kernel.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-94: Give the magic-link loader a correlation-safe internal outcome channel so dependency outages and integrity failures are distinguishable from invalid links.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-95: Establish how the token-hash index and tenant catalog are populated for histories that predate handler deployment.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-96: Confirm that unfenced shared rebuilds cannot drop live index or catalog writes made between aggregate enumeration and FinalizeAsync.

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
location: MagicLinkTokenHashCapabilityIndexProjectionHandler.cs:152
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
reason: Unverified; medium if confirmed. Index `FinalizeAsync` (`MagicLinkTokenHashCapabilityIndexProjectionHandler.cs:152`) calls `ReplaceTenant`, which replaces every entry of the tenant with the rebuild candidate.
status: done 2026-10-26

summary: Confirm that unfenced shared rebuilds cannot drop live index or catalog writes made between aggregate enumeration and FinalizeAsync.
evidence: Unverified; medium if confirmed. Index `FinalizeAsync` (`MagicLinkTokenHashCapabilityIndexProjectionHandler.cs:152`) calls `ReplaceTenant`, which replaces every entry of the tenant with the rebuild candidate. Catalog `FinalizeAsync` (`TenantActivityTypeCatalogProjectionHandler.cs:154`) writes only the candidate's items. A link issued, or an Activity Type changed, after enumeration but before Finalize's read would be dropped, or overwritten and marked `Fresh`. Settle it by checking whether EventStore pauses named ordinary deliveries for non-epoch `IAsyncDomainSharedProjectionRebuildHandler`s during a session. The SDK's fenced `IAsyncDomainSharedProjectionEpochHandler` (`references/Hexalith.EventStore/docs/guides/named-projection-authoring.md`, "Fenced shared projections") is the documented answer if it does not.

resolution 2026-10-26: The catalog now uses the SDK tenant-scoped epoch/catch-up path, alongside the existing global candidate-index epoch. Building fences owner-sequenced deliveries with retryable backpressure; accepted pending work survives cancellation/reconstruction. Local tests cover add/rename/deactivate/restriction changes, retry and malformed persisted policy. Certified deployed inventory/continuity, obsolete-writer fencing and shared-rebuild acceptance remain open under Story 3.6. Exact commands, receipts and scope are in [consistency verification](../implementation-artifacts/tests/five-magic-link-consistency-deferrals.md). Launch remains FAIL.

### DW-97: Declare the Timesheets public magic-link listener external in the deployed app model, or correct the AppHost comment that says it is.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-98: Bound the cross-tenant magic-link token-hash index: prune terminal capabilities and size or shard the single key.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-99: Redact query-string values from request logs in the shared EventStore ServiceDefaults.

status: done 2026-10-24
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-100: Reject null capability identifiers on revoke and expire before dereferencing them.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: Story 3.6 spec-14 independent review (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-14.md`
archived: 2026-10-25

### DW-101: Capture exported log scopes and exception text in the HTTP privacy test harness.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: Story 3.6 spec-14 independent review (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-14.md`
archived: 2026-10-25

### DW-102: Verify malformed-body and exception-path diagnostics cannot disclose query values (unverified, medium if confirmed).

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: Story 3.6 spec-14 independent review (2026-10-05)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-14.md`
archived: 2026-10-25

### DW-103: Require the capability id, contributor, Time Entry id and audit source in magic-link issuance validation.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-14.md (2026-10-08)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-14.md`
archived: 2026-10-25

### DW-104: Refresh the CLAUDE.md `timesheets` block's SDK pin.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-14.md (2026-10-08)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-14.md`
archived: 2026-10-25

### DW-105: Integrate Timesheets public capability routes and authenticated internal HTTP fixtures with the current EventStore domain-service security contract.

status: done 2026-10-09
origin: migrated from legacy ledger ("Deferred from: Story 3.6 spec-15 verification and review (2026-10-08)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-15.md`
archived: 2026-10-25

### DW-106: Configure required internal credentials for a live Timesheets AppHost runtime smoke.

origin: migrated from legacy ledger ("Deferred from: Story 3.6 spec-15 verification and review (2026-10-08)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-15.md`
reason: On 2026-10-09, `aspire wait timesheets --apphost src/Hexalith.Timesheets.AppHost/Hexalith.Timesheets.AppHost.csproj --timeout 30 --non-interactive` exited 18 because `APP_API_TOKEN` and JWT Authority/SigningKey were missing. Owner: AppHost runtime/security configuration.
status: done 2026-10-26

summary: Configure required internal credentials for a live Timesheets AppHost runtime smoke.
evidence: On 2026-10-09, `aspire wait timesheets --apphost src/Hexalith.Timesheets.AppHost/Hexalith.Timesheets.AppHost.csproj --timeout 30 --non-interactive` exited 18 because `APP_API_TOKEN` and JWT Authority/SigningKey were missing. Owner: AppHost runtime/security configuration. This is distinct from the earlier package-graph smoke entry and must be closed with a credentialed live startup and persisted-topology evidence.

Update 2026-10-25: Generated application-channel/signing checks and optional generated-realm authentication are now part of the existing opt-in persisted journey. The 2026-10-25 security attempt stopped at preflight before startup; the default live xUnit skip and compiled construction proof do not qualify stored record/issue/index/use/replay/restart outcomes on the current graph. See [current verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md) and [the approved spec](../implementation-artifacts/spec-five-apphost-security-runtime-deferrals.md).

resolution 2026-10-26: Current local Debug/source qualification passes: 199 Python regressions, 67 actual compiled probes and the complete unskipped persisted security/journey/restart run `run-y2ktjsim`. Exact source/asset identity, native NuGet DCP ownership, generated credentials, owned cleanup and shared preservation are recorded in [verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md). Deployed acceptance and launch FAIL remain open.

### DW-107: Refresh Story 5.2 launch-readiness catalog observations after the prior Builds update.

status: done 2026-10-18
origin: migrated from legacy ledger ("Deferred from: Story 3.6 spec-15 verification and review (2026-10-08)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-15.md`
archived: 2026-10-25

### DW-108: Make the launch-readiness full-suite fitness assertion check current evidence instead of a historical zero-failure sentence.

status: done 2026-10-09
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-08)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md`
archived: 2026-10-25

### DW-109: Replace substring-based numeric privacy exclusions with assertions that distinguish business values from permitted diagnostic correlation and timestamp fields.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: Story 3.6 spec-16 independent review (2026-10-09)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-16.md`
archived: 2026-10-25

### DW-110: Refresh the launch posture in the agent entry points' `timesheets` block.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: code review of spec-3-6-implement-eventstore-backed-magic-link-state-loading-16.md (2026-10-09)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-16.md`
archived: 2026-10-25

### DW-111: Check protected magic-link material in HTTP response headers as well as bodies.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: Story 3.6 spec-17 independent review (2026-10-09)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-17.md`
archived: 2026-10-25

### DW-112: Check protected material in early non-403 magic-link HTTP responses before asserting the expected status.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: Story 3.6 spec-17 independent review (2026-10-09)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-17.md`
archived: 2026-10-25

### DW-113: Supply trusted tenant and actor identity to production magic-link management routes.

origin: migrated from legacy ledger ("Deferred from: public-route compatibility review (2026-10-09)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-restore-public-capability-routes.md`
reason: EventStore workload authentication yields a workload caller and operation, but no Timesheets `tenant_id` or Party claim. The management HTTP success fixture adds those claims through test-only `MagicLinkFixtureClaimsTransformation`; production has no equivalent.
status: open

<a id="deferred-from-public-route-compatibility-review-2026-10-09"></a>
legacy_section: Deferred from: public-route compatibility review (2026-10-09)
summary: Supply trusted tenant and actor identity to production magic-link management routes.
evidence: EventStore workload authentication yields a workload caller and operation, but no Timesheets `tenant_id` or Party claim. The management HTTP success fixture adds those claims through test-only `MagicLinkFixtureClaimsTransformation`; production has no equivalent. Its default access guard fails closed. This continues the spec-6 authentication entry above: workload authentication now runs, while Timesheets tenant and Party claims remain unavailable in production. Define and test a supported server-side identity source before claiming live issuance or revocation.

### DW-114: Give magic-link management endpoints a route-specific workload policy.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: public-route compatibility review (2026-10-09)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-restore-public-capability-routes.md`
archived: 2026-10-25

### DW-115: Add the missing server-side authorization decision to magic-link expiry before durable submission.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: public-route compatibility review (2026-10-09)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-restore-public-capability-routes.md`
archived: 2026-10-25

### DW-116: Set cache and referrer controls on public token-bearing magic-link responses.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: public-route compatibility review (2026-10-09)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-restore-public-capability-routes.md`
archived: 2026-10-25

### DW-117: Refresh the managed repository agent context for the current launch posture and magic-link projection wiring.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: Story 3.6 public-route review reconciliation (2026-10-09)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-18.md`
archived: 2026-10-25

### DW-118: Decide how public magic-link routes should handle unexpected loader or command-service exceptions.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: fail-closed Story 3.6 review (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-close-remaining-acceptance-gaps.md`
archived: 2026-10-25

### DW-119: Wire and measure token-hash index projection readiness before treating a newly issued link as immediately resolvable.

origin: migrated from legacy ledger ("Deferred from: fail-closed Story 3.6 review (2026-10-10)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-durable-magic-link-submission.md`
reason: The production projection handler is discovered, and local HTTP fixtures deliver through the mapped projection route. A token returned after committed issuance may still be looked up before the rebuildable index advances; that visibility delay is unmeasured in a deployed topology.
status: open

summary: Wire and measure token-hash index projection readiness before treating a newly issued link as immediately resolvable.
evidence: The production projection handler is discovered, and local HTTP fixtures deliver through the mapped projection route. A token returned after committed issuance may still be looked up before the rebuildable index advances; that visibility delay is unmeasured in a deployed topology. A live issue-to-use journey would settle end-to-end readiness.
update_2026_10_10: The original unwired-index observation was superseded by the discovered projection handler; the remaining item is deployed visibility timing.

### DW-120: Add a production EventStore recording writer for Time Entry owner streams before live magic-link acceptance.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: fail-closed Story 3.6 review (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-durable-magic-link-submission.md`
archived: 2026-10-25

### DW-121: Wire production capability and Time Entry read-model projection handlers for stored magic-link events.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: fail-closed Story 3.6 review (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-durable-magic-link-submission.md`
archived: 2026-10-25

### DW-122: Resolve magic-link helper collision cases before broadening production command routing.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: fail-closed Story 3.6 review (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-durable-magic-link-submission.md`
archived: 2026-10-25

### DW-123: Decide whether `ExistingTimeEntry` magic links are usable, or stop issuing them.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-durable-magic-link-submission.md`
archived: 2026-10-25

### DW-124: Define the authorization principal for system-initiated magic-link expiry (medium, unverified).

origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-10)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-durable-magic-link-submission.md`
reason: With a null `Actor`, `MagicLinkEventStoreDomainProcessor.ProcessTransitionAsync` builds the management context from `envelope.UserId`, which is the workload identity when the assertion binds no actor (`:275`). The production kernel is `DenyAll`, so whether a concrete access guard denies system expiry or matches a same-named Party is unknown.
status: done 2026-10-25

summary: Define the authorization principal for system-initiated magic-link expiry (medium, unverified).
evidence: With a null `Actor`, `MagicLinkEventStoreDomainProcessor.ProcessTransitionAsync` builds the management context from `envelope.UserId`, which is the workload identity when the assertion binds no actor (`:275`). The production kernel is `DenyAll`, so whether a concrete access guard denies system expiry or matches a same-named Party is unknown. The concrete management/system-expiry authorization design settles it; see the existing `Expire` guard entry above.

resolution_2026_10_25: Closed by explicit principal separation: actorless expiry requires IMagicLinkSystemExpiryAuthorizer for the gateway-verified workload and authoritative tenant/capability/entry/target scope; the kernel and compatibility constructor default to denial. Explicit Party actors retain the management gate. Name-collision, forged/missing evidence, default denial, authorized persistence and actor-recreation controls pass. No deployed provider or runtime acceptance is claimed. See tests/five-magic-link-eligibility-deferrals.md.

### DW-125: Re-run vulnerable, deprecated, and transitive package audits against the current 13.6.1 catalog graph.

status: done 2026-10-18
origin: migrated from legacy ledger ("Deferred from: code review of 3-6-implement-eventstore-backed-magic-link-state-loading.md (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/5-2-reconcile-package-currency-and-platform-dependency-versions.md`
archived: 2026-10-25

### DW-126: Decide and enforce a deadline for magic-link stored-event readback after terminal status.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: Story 3.6 review of polling and projection scope (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-19.md`
archived: 2026-10-25

### DW-127: Bind magic-link receipt events to the submitted command's correlation and causation identity.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: Story 3.6 review of polling and projection scope (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-19.md`
archived: 2026-10-25

### DW-128: Verify complete prior-value audit snapshots for magic-link adjustments.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: Story 3.6 review of polling and projection scope (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-19.md`
archived: 2026-10-25

### DW-129: Enforce checkpoint tenant scope consistently in Timesheets read-model projections.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: Story 3.6 review of polling and projection scope (2026-10-10)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-19.md`
archived: 2026-10-25

### DW-130: Reconcile an uncertain committed magic-link use across separate HTTP retries.

origin: migrated from legacy ledger ("Deferred from: Story 3.6 review of polling and projection scope (2026-10-10)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-19.md`
reason: Public endpoints pass a new `HttpContext.TraceIdentifier` on each request. The durable service keeps a message ID stable only within one request, so a later retry after an opaque committed outcome can use a new ID and receive a replay denial.
status: done 2026-10-26

summary: Reconcile an uncertain committed magic-link use across separate HTTP retries.
evidence: Public endpoints pass a new `HttpContext.TraceIdentifier` on each request. The durable service keeps a message ID stable only within one request, so a later retry after an opaque committed outcome can use a new ID and receive a replay denial. Define an idempotency or status-reconciliation policy without exposing capability state.

resolution 2026-10-26: Optional Idempotency-Key binds the complete resolved intent and token hash. Authorized retained-key retries verify the original stored command status and exact use/effect pair, including original audit time and adjustment prior values; mismatched keys, token, payload and terminal/no-receipt attempts remain opaque. Persisted HTTP race/recovery and recreated-service regressions pass. See [verification](../implementation-artifacts/tests/five-retry-recovery-tooling-deferrals.md).

### DW-131: Commit and pin the EventStore-owned AppPort and metadata changes in a later authorized repository update.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: local Aspire/Dapr topology review (2026-10-11)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-local-aspire-dapr-topology.md`
archived: 2026-10-25

### DW-132: Inventory deployed read-model components and rebuild or migrate prior magic-link index and catalog data before deployment.

origin: migrated from legacy ledger ("Deferred from: local Aspire/Dapr topology review (2026-10-11)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-local-aspire-dapr-topology.md`
reason: Local preflight found no Timesheets Dapr sidecar or usable prior store, while the shared read-model addresses now name `timesheets-readmodels`. Any deployed `statestore` data or component wiring is unobserved; the release decision remains FAIL pending its separate inventory and journey.
status: open

summary: Inventory deployed read-model components and rebuild or migrate prior magic-link index and catalog data before deployment.
evidence: Local preflight found no Timesheets Dapr sidecar or usable prior store, while the shared read-model addresses now name `timesheets-readmodels`. Any deployed `statestore` data or component wiring is unobserved; the release decision remains FAIL pending its separate inventory and journey.
followup_note: Open acceptance retained 2026-10-23 by `../implementation-artifacts/spec-consolidate-five-operational-followups.md`. This task includes full certified source histories predating handler deployment even when no read-model rows exist, population and verification of both token-hash index and tenant catalog before traffic, and documentation of the chosen replay/rebuild/migration procedure and its verification in the deployment runbook. Applicable hosting modes, actual component wiring and prior statestore content remain unqualified. No automatic replay or operational acceptance is established; see `_bmad-output/implementation-artifacts/tests/five-operational-followups.md`.

### DW-133: Include keyed-only domains in the legacy operational metadata path when that path must serve them.

status: done 2026-10-24
origin: migrated from legacy ledger ("Deferred from: local Aspire/Dapr topology review (2026-10-11)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-local-aspire-dapr-topology.md`
archived: 2026-10-25

### DW-134: Detect colliding local AppHost identities and Redis database use before running topology probes on shared developer machines.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: local Aspire/Dapr topology review (2026-10-11)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-local-aspire-dapr-topology.md`
archived: 2026-10-25

### DW-135: Reconcile an uncertain committed magic-link use across separate HTTP retries.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: Story 3.6 local persisted journey review (2026-10-11)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-20.md`
archived: 2026-10-25

### DW-136: Verify deployed read-model component wiring and migration independently of the opt-in local journey.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: Story 3.6 local persisted journey review (2026-10-11)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-20.md`
archived: 2026-10-25

### DW-137: Establish independently verified legacy owner delivery continuity and pending-journal recovery before enabling the v1 migration in a real environment.

origin: migrated from legacy ledger ("Deferred from: Story 3.6 local persisted journey review (2026-10-11)"), 2026-10-25
location: n/a
source_spec: `archive-v6/spec-3-6-migrate-v1-magic-link-index-to-v7.md`
reason: The index inventory contains candidates, not authoritative owner event sequences. SDK ReadOwnerCheckpointAsync preserves existing checkpoints independently of generation; JournalAsync returns DeliveryGap for sequence 2 when acceptedSequence is zero both before and after index migration.
status: open

summary: Establish independently verified legacy owner delivery continuity and pending-journal recovery before enabling the v1 migration in a real environment.
evidence: The index inventory contains candidates, not authoritative owner event sequences. SDK ReadOwnerCheckpointAsync preserves existing checkpoints independently of generation; JournalAsync returns DeliveryGap for sequence 2 when acceptedSequence is zero both before and after index migration. Existing legacy checkpoint/capture absence is not repaired by candidate reconstruction. Verify every retained owner's current SDK sequence/provenance from certified histories and complete source coverage through the actual EventStore handoff mechanisms, including the previously recorded four pending deliveries. Real inventory/authority/enforcement evidence is absent here; never infer or seed these checkpoints from unique-only legacy index rows. Story 3.6 and release remain FAIL.

### DW-138: Direct AppHost starts with bare TIMESHEETS_LIVE_DAPR_FIXTURE=1 enable development fixture authorization while retaining shared component defaults.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: Story 3.6 local persisted journey review (2026-10-11)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-isolate-live-dapr-fixture-storage.md`
archived: 2026-10-25

### DW-139: The deferred bare TIMESHEETS_LIVE_DAPR_FIXTURE=1 startup gap is closed by a separate scoped increment.

status: done 2026-10-22
origin: migrated from legacy ledger ("Resolution: AppHost fixture startup hardening (2026-10-13)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-harden-live-dapr-fixture-startup.md`
archived: 2026-10-25

### DW-140: Verify whether any deployed direct legacy shard must be rejected before v7 bootstrap.

origin: migrated from legacy ledger ("Deferred from: final review of Story 3.6 materialization (2026-10-13)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-materialize-magic-link-read-models.md`
reason: The bootstrap checks selected legacy shards and the direct v1 single root. No released direct-shard writer is established here; deployed key-layout inspection or historical writer evidence would settle whether a direct shard can be present.
status: done 2026-10-25

<a id="deferred-from-final-review-of-story-36-materialization-2026-10-13"></a>
legacy_section: Deferred from: final review of Story 3.6 materialization (2026-10-13)
summary: Verify whether any deployed direct legacy shard must be rejected before v7 bootstrap.
evidence: The bootstrap checks selected legacy shards and the direct v1 single root. No released direct-shard writer is established here; deployed key-layout inspection or historical writer evidence would settle whether a direct shard can be present.
resolution_2026_10_25: Both fresh v7 bootstrap paths now conservatively refuse any persisted direct legacy shard, including empty, malformed and JSON-null rows. Forty passing regressions cover both paths, boundary shards, selected-shard early return, failures/cancellation, retry, bounded concurrency and preserved legacy/recovery state. No deployed layout was inventoried; deployed inventory and obsolete-writer fencing remain separate open acceptance under DW-132 and Story 3.6. Evidence: six-suite implementation run (2640 passed, five declared skips, zero failures/errors), followed by the passing post-review build, affected bootstrap/release checks and six isolated NuGet consumers; see `_bmad-output/implementation-artifacts/tests/five-read-model-boundaries/README.md`.
resolution_spec: _bmad-output/implementation-artifacts/spec-five-read-model-boundary-deferrals.md

### DW-141: Recover a committed external recording when its submit response is lost.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: final review of Story 3.6 materialization (2026-10-13)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-materialize-magic-link-read-models.md`
archived: 2026-10-25

### DW-142: Verify sealed v6 migration resume against a changed source or damaged staged root.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: final review of Story 3.6 materialization (2026-10-13)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-materialize-magic-link-read-models.md`
archived: 2026-10-25

### DW-143: Bind deployed migration authorization to the intended operator as well as its certified operation.

origin: migrated from legacy ledger ("Deferred from: final review of Story 3.6 materialization (2026-10-13)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-materialize-magic-link-read-models.md`
reason: The endpoint requires authentication, while the authority port receives operation and receipt identifiers without ClaimsPrincipal. No permitted production authority is installed; review the eventual provider and ingress operator policy before enabling the route.
status: open

summary: Bind deployed migration authorization to the intended operator as well as its certified operation.
evidence: The endpoint requires authentication, while the authority port receives operation and receipt identifiers without ClaimsPrincipal. No permitted production authority is installed; review the eventual provider and ingress operator policy before enabling the route.

Update 2026-10-27: Both internal migration endpoints now require a separately registered, default-deny principal/operation/evidence binding before migration IO. Local mapped-route tests prove cross-caller replay refusal, independent certification and preserved stored contents. No production provider is installed; intended-operator/ingress policy and deployed acceptance remain open. This is non-closing local evidence for DW-143. See [local follow-ups](../implementation-artifacts/tests/remaining-local-deferred-followups.md).

### DW-144: Retire obsolete same-generation capability projection fragments after repeated large-view updates.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: final review of Story 3.6 materialization (2026-10-13)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-materialize-magic-link-read-models.md`
archived: 2026-10-25

### DW-145: Establish subscriber-driven projection delivery independently of manual mapped-route dispatch.

origin: migrated from legacy ledger ("Deferred from: final review of Story 3.6 materialization (2026-10-13)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-materialize-magic-link-read-models.md`
reason: The isolated journey explicitly invokes `/project/v2` after reading stored events. Its 1/1 pass proves the composed mapped route and private pub/sub wiring, while automatic deployed subscription and shared rebuild acceptance remain unchecked.
status: open

summary: Establish subscriber-driven projection delivery independently of manual mapped-route dispatch.
evidence: The isolated journey explicitly invokes `/project/v2` after reading stored events. Its 1/1 pass proves the composed mapped route and private pub/sub wiring, while automatic deployed subscription and shared rebuild acceptance remain unchecked.

### DW-146: Validate the complete selected v6 shard in the local Python candidate diagnostic.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: final review of Story 3.6 materialization (2026-10-13)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-materialize-magic-link-read-models.md`
archived: 2026-10-25

### DW-147: Distinguish selected-format read failure from an absent v7 format in the local index diagnostic.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: final review of Story 3.6 materialization (2026-10-13)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-materialize-magic-link-read-models.md`
archived: 2026-10-25

### DW-148: Put compiled AppHost fixture-control refusal probes in a routine verification lane.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: final review of Story 3.6 materialization (2026-10-13)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-materialize-magic-link-read-models.md`
archived: 2026-10-25

### DW-149: The local recording lost-response follow-up from the final materialization review is implemented.

status: done 2026-10-22
origin: migrated from legacy ledger ("Resolution: Recording response-loss recovery (2026-10-13)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-implement-eventstore-backed-magic-link-state-loading-22.md`
archived: 2026-10-25

### DW-150: Extend the local diagnostic sanitizer to redact OTLP/API-key headers before retaining or displaying monitoring output.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: Story 3.6 deployed qualification planning (2026-10-13)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/story-implement-eventstore-backed-magic-link-state-loading-plan.md`
archived: 2026-10-25

### DW-151: Address deferred projection storage and migration hardening in separate increments.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: diagnostic credential-redaction scope selection (2026-10-18)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-152: Address deferred BMAD hook and test-coverage maintenance in separate increments.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: diagnostic credential-redaction scope selection (2026-10-18)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-153: Refresh stale repository guidance and reconcile launch documentation separately.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: diagnostic credential-redaction scope selection (2026-10-18)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-154: The deferred local OTLP/API-key diagnostic sanitization gap is closed.

status: done 2026-10-22
origin: migrated from legacy ledger ("Resolution: Local diagnostic telemetry and API-key redaction (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-redact-diagnostic-telemetry-credentials.md`
archived: 2026-10-25

### DW-155: Harden the deferred BMAD hooks in a separate increment.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: projection checkpoint scope selection (2026-10-18)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-156: Refresh stale repository guidance in a separate increment.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: projection checkpoint scope selection (2026-10-18)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-157: The deferred cross-tenant checkpoint freshness gap is closed across Timesheets projection folds.

status: done 2026-10-22
origin: migrated from legacy ledger ("Resolution: Projection checkpoint tenant isolation (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-enforce-projection-checkpoint-tenant-scope.md`
archived: 2026-10-25

### DW-158: Shared-state verification now refuses active baselines and reports the specific changed services without exposing state keys or values.

status: done 2026-10-22
origin: migrated from legacy ledger ("Resolution: Shared-state preservation admission and diagnostics (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-fix-shared-state-preservation-checks.md`
archived: 2026-10-25

### DW-159: Diagnose the EventStore process-stop timeout that prevents the isolated journey's restart assertion.

status: done 2026-10-21
origin: migrated from legacy ledger ("Resolution: Shared-state preservation admission and diagnostics (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-fix-shared-state-preservation-checks.md`
archived: 2026-10-25

### DW-160: Harden BMAD hooks and remove obsolete hook references in a separate increment.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: EventStore restart timeout scope selection (2026-10-18)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-161: Address projection storage and migration hardening in separate increments.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: EventStore restart timeout scope selection (2026-10-18)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-162: Refresh synchronized repository guidance in a separate increment.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: EventStore restart timeout scope selection (2026-10-18)"), 2026-10-25
source_spec: none
archived: 2026-10-25

### DW-163: Resolve the upstream braces/micromatch semantic-release advisory chain before merging or activating Timesheets CI/CD.

status: done 2026-10-24
origin: migrated from legacy ledger ("Deferred from: EventStore restart timeout scope selection (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-implement-timesheets-ci-cd.md`
archived: 2026-10-25

### DW-164: Align the existing Works EventStore-version forwarding with the consuming source-build catalog in a separate build increment.

status: done 2026-10-24
origin: migrated from legacy ledger ("Deferred from: EventStore restart timeout scope selection (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-direct-isolated-eventstore-execution.md`
archived: 2026-10-25

### DW-165: The selected local restart timeout now has a reviewed and verified direct-execution correction.

status: done 2026-10-22
origin: migrated from legacy ledger ("Resolution: isolated EventStore restart timeout (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-direct-isolated-eventstore-execution.md`
archived: 2026-10-25

### DW-166: Prove that the `Aspire.AppHost.Sdk` `13.6.1` AppHost with NuGet-backed orchestration starts DCP, the dashboard, and its resources, including the DCP-owned compiled gateway.

origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-10-18)"), 2026-10-25
location: scripts/run_isolated_magic_link_dapr.py
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`
reason: Story 5.2 moved the AppHost from the CLI-bundle DCP to NuGet `Aspire.Hosting.Orchestration.linux-x64`/`Aspire.Dashboard.Sdk.linux-x64` `13.6.1` (`AspireUseCliBundle=false`). No test starts the host, the 2026-10-18 `scripts/run_isolated_magic_link_dapr.py` journey refused at preflight because foreign Dapr apps were running, and the direct-process proof later published in Timesheets `9523d94983a346d866246a2c45c3515b1bc54580` ran on the CLI-bundle DCP.
status: done 2026-10-26

<a id="deferred-from-code-review-of-spec-5-2-reconcile-package-currency-and-platform-dependency-versions-2026-10-18"></a>
legacy_section: Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-10-18)
summary: Prove that the `Aspire.AppHost.Sdk` `13.6.1` AppHost with NuGet-backed orchestration starts DCP, the dashboard, and its resources, including the DCP-owned compiled gateway.
evidence: Story 5.2 moved the AppHost from the CLI-bundle DCP to NuGet `Aspire.Hosting.Orchestration.linux-x64`/`Aspire.Dashboard.Sdk.linux-x64` `13.6.1` (`AspireUseCliBundle=false`). No test starts the host, the 2026-10-18 `scripts/run_isolated_magic_link_dapr.py` journey refused at preflight because foreign Dapr apps were running, and the direct-process proof later published in Timesheets `9523d94983a346d866246a2c45c3515b1bc54580` ran on the CLI-bundle DCP. Its source worktree was based on Timesheets `72d9fdaa813daf9d39d296e268fd2e1086a8dd87` and EventStore `d55c6f7c11e9bce6f17d490a84c83f1561979d63`, both with uncommitted implementation changes; implementation was later published in EventStore `9b66153515687463fc1b1e929f8b0e73d8145e2c`. Publication revisions are not the tested source identities. The `_bmad-output/implementation-artifacts/evidence/3-6/20261018-direct-eventstore-local-proof/historical-live/direct-process-proof.json` receipt covers the earlier 128.350 s run; the final 131.536 s journey is retained in `_bmad-output/implementation-artifacts/evidence/3-6/20261018-direct-eventstore-local-proof/post-review/verification.json`. Rerun the isolated journey once the shared placement is free, with `HexalithEventStoreVersion=3.125.1` set for the Debug source-reference build and in the script's environment (as the proof published in Timesheets `9523d94983a346d866246a2c45c3515b1bc54580` did; `scripts/run_isolated_magic_link_dapr.py` forces the Debug source graph but takes that property only from the caller) until the Works forwarding entry closes, and confirm the compiled gateway's parent is still a fixture-bound `dcp`/`dcpctrl` process; the automated lane remains with the existing "automated AppHost runtime smoke evidence" entry. Update 2026-10-20 (Story 5.2 round-9 review): `3.125.1` is superseded. At `929ea22c977385590d77d95f73af86e8b051c4fc` the Works default and the catalog both selected EventStore `3.126.0`, so forcing `3.125.1` would pin an older EventStore than both. Set `HexalithEventStoreVersion` to the catalog's EventStore version, and only when the Works default differs from it. At this review a foreign Projects AppHost holding Dapr app ID `eventstore` and five other Dapr applications were running, so the isolated journey's preflight would still refuse.

Update 2026-10-25: The --security-smoke runner now rebuilds the matching Debug/source AppHost after idle admission, captures source/build identities, requires actual fixture-bound NuGet DCP/dashboard processes and dashboard HTTP readiness, and retains the existing direct-DCP compiled-gateway replacement/exit proof. The 2026-10-25 foreign-Dapr refusal prevented this runtime lane; historical receipts remain historical. See [current verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md) and [the approved spec](../implementation-artifacts/spec-five-apphost-security-runtime-deferrals.md).

resolution 2026-10-26: Current local Debug/source qualification passes: 199 Python regressions, 67 actual compiled probes and the complete unskipped persisted security/journey/restart run `run-y2ktjsim`. Exact source/asset identity, native NuGet DCP ownership, generated credentials, owned cleanup and shared preservation are recorded in [verification](../implementation-artifacts/tests/five-apphost-security-runtime-deferrals.md). Deployed acceptance and launch FAIL remain open.

### DW-167: Qualify the release-gate `Build` and `Tests (full suite)` rows and the README/`docs/ci-cd.md` source-reference test instructions with the `HexalithEventStoreVersion` requirement.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`
archived: 2026-10-25

### DW-168: Reconcile the launch record's classification vocabulary (`implemented`, `waived`, `post-v1`, `blocked`) with the approved `implemented/unfinished/waived/post-v1` dispositions.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`
archived: 2026-10-25

### DW-169: Point Story 5.1's version ground truth at the re-baselined Story 5.2 package state (owner: Story 5.1).

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`
archived: 2026-10-25

### DW-170: Fix the agent entry points' "Running and verifying" flow, which runs `bin/Debug` test executables that its own bare restore/build never produces (owner: Story 5.1).

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-10-18)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`
archived: 2026-10-25

### DW-171: Correct the agent entry points and the `dotnet test` runner entry, which still say the repository has no `.github/workflows`, and the stale `../../README.md` build and test lines (owner: Story 5.1).

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-10-19)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`
archived: 2026-10-25

### DW-172: Refresh the release-gate `Build` and `Tests (full suite)` rows, which still call the round-20 runs "latest" (owner: Story 5.1).

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-10-19)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`
archived: 2026-10-25

### DW-173: Correct the stale "Current Timesheets HEAD pins EventStore `3099cb27`" claims in the durable confirm/adjust row and the overall release decision (owner: Story 5.1).

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: code review of spec-5-2-reconcile-package-currency-and-platform-dependency-versions (2026-10-20)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-5-2-reconcile-package-currency-and-platform-dependency-versions.md`
archived: 2026-10-25

### DW-174: Reassess catalog-owned EventStore `3.125.1 -> 3.126.0` package drift through the Builds/platform owner.

status: done 2026-10-20
origin: migrated from legacy ledger ("Deferred from: Story 5.2 round-7 patch verification review (2026-10-20)"), 2026-10-25
source_spec: `_bmad-output/initiative-timesheets/tickets/epic-release-readiness-verification/tickets/story-reconcile-package-currency-and-platform-dependency-versions-plan.md`
archived: 2026-10-25

### DW-175: Run the installed BMAD party-mode and forge-idea regression suites in CI.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: review of BMAD customization override regression coverage (2026-10-21)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-pin-bmad-customization-override-behavior.md`
archived: 2026-10-25

### DW-176: Harden the streamed magic-link index partition decoder independently of legacy shared-candidate decoding.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: review of five projection rebuild integrity closures (2026-10-21)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-close-five-projection-rebuild-deferrals.md`
archived: 2026-10-25

### DW-177: Name the standalone kernel read dependencies explicitly in the synchronized managed agent guidance.

status: done 2026-10-21
origin: migrated from legacy ledger ("Deferred from: review of five runtime-guidance handoffs (2026-10-21)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-close-five-runtime-guidance-deferrals.md`
archived: 2026-10-25

### DW-178: Align local index diagnostic readiness with the selected epoch lifecycle and pending delivery state.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: review of five developer-tooling and diagnostic closures (2026-10-21)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-close-five-tooling-diagnostic-deferrals.md`
archived: 2026-10-25

### DW-179: Reconcile omitted-scope legacy adjustment delivery between direct folds and persisted evidence handlers.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: review of five replay-integrity closures (2026-10-21)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-close-five-replay-integrity-deferrals.md`
archived: 2026-10-25

### DW-180: Align authoritative and direct evidence approved-correction decision attribution with the persisted handler fence.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: review of five replay-integrity closures (2026-10-21)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-close-five-replay-integrity-deferrals.md`
archived: 2026-10-25

### DW-181: Align authoritative and direct evidence rejected-correction attribution with the persisted handler fence.

status: done 2026-10-22
origin: migrated from legacy ledger ("Deferred from: review of five replay-integrity closures (2026-10-21)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-close-five-replay-integrity-deferrals.md`
archived: 2026-10-25

### DW-182: Assess complete SDK typed epoch and scope-boundary validation for the local selected-index diagnostic.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: review of five magic-link operability closures (2026-10-22)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-close-five-magic-link-operability-deferrals.md`
archived: 2026-10-25

### DW-183: Abort an interrupted v6 migration when selected-source format/root/single metadata becomes invalid before resumed validation.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: review of five magic-link operability closures (2026-10-22)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-five-magic-link-runtime-deferrals.md`
archived: 2026-10-25

### DW-184: Establish safe v6 migration abort recovery when pending deliveries encounter corrupt selected metadata.

origin: migrated from legacy ledger ("Deferred from: review of five magic-link safety deferrals (2026-10-23)"), 2026-10-25
location: n/a
source_spec: `_bmad-output/implementation-artifacts/spec-five-magic-link-safety-deferrals.md`
reason: Review B1 traced the unchanged normal FoldCatchUpAsync through SDK AbortAsync/CatchUpAsync: journaled issuance rereads corrupt selected format/root/single metadata and refuses it, retaining the journal in Aborting. The same baseline abort path is reachable when selected metadata becomes invalid after Begin.
status: done 2026-10-28 (module publication; production certification and deployed acceptance remain open)

<a id="deferred-from-review-of-five-magic-link-safety-deferrals-2026-10-23"></a>
legacy_section: Deferred from: review of five magic-link safety deferrals (2026-10-23)
summary: Establish safe v6 migration abort recovery when pending deliveries encounter corrupt selected metadata.
evidence: Review B1 traced the unchanged normal FoldCatchUpAsync through SDK AbortAsync/CatchUpAsync: journaled issuance rereads corrupt selected format/root/single metadata and refuses it, retaining the journal in Aborting. The same baseline abort path is reachable when selected metadata becomes invalid after Begin. The new empty-journal retry tests prove release only when abort can drain safely; they do not authorize deleting corrupt metadata, discarding journaled events or bypassing integrity checks. Define and verify the certified source-repair/catch-up procedure before claiming pending-journal recovery or deployed readiness.

resolution 2026-10-26: Default-denied original-layout certification and complete unchanged v6 source guards permit only an exact SDK-reserved metadata repair. Immutable original corrupt evidence and ETags survive interruption; conflicting repair, catch-up and abort closeout refuse while reserved. Normal journal drain releases the existing abort fence without promoting v7 or inventing owner checkpoints. Format/root/single and malformed-shape recovery, partial delete, restart, changed-source refusal and second-epoch cases pass. Production certification and deployed acceptance remain unavailable. See [verification](../implementation-artifacts/tests/five-retry-recovery-tooling-deferrals.md).

publication update 2026-10-26: SDK implementation c613e55aefd0650c1e64ed0580c8495657585a89 is pushed. The complete Timesheets wiring and regression patch is implemented, independently reviewed and tested, but held in evidence/five-retry-recovery-tooling-deferrals/certified-repair-pending.patch.gz because no published SDK package contains the API. Exact-source SDK CI still fails on pre-existing missing Tenants Routing declarations. This item stays open until that release gate clears, the consuming package pin advances and the module patch is applied/pushed. Bounded large-inventory qualification and production certification remain separate gates.


implementation update 2026-10-28: The package prerequisite is now available. Published EventStore Client 3.128.4 exposes both repair methods, identifies source `717a06e16c3afd81b904eaf4de646b74b13262d2`, and matches a fresh NuGet download; successful Release run 40656509578 and commit ancestry include reviewed repair `c613e55aefd0650c1e64ed0580c8495657585a89`. The held patch is applied with all four production files matching its committed hashes, and the consumer pin advances to 3.128.4 without changing dependency checkouts/gitlinks or other floors. Focused persisted-state tests cover default denial, malformed/JSON-null evidence, mismatched certificates/witness/source, repair reservation/delete interruptions and exact cold retry, original journal drain and byte/guard limits. Final verification, independent review and publication are tracked in [the repair/guidance report](../implementation-artifacts/tests/remaining-repair-and-guidance-deferrals.md); this implementation update alone does not close the publication gate. Production certification and deployed acceptance remain open.

Publication resolution 2026-10-28: **module publication complete**. Reviewed Timesheets implementation `1b17c2e012d1fbc889686392cad98e2ee06f4547` is pushed and remotely verified on main, consuming published EventStore 3.128.4. Final matching source and full isolated package solution builds pass with zero warnings/errors; source and published-package migration lanes each pass 97 cases. Independent review and recheck are complete. This closes the held-patch/package/publication gate only. Production certification remains denied by default; larger/deployed inventories, current runtime qualification and Story 3.6 deployed acceptance remain open, with launch FAIL. Exact publication and composite verification receipts are in [the repair/guidance report](../implementation-artifacts/tests/remaining-repair-and-guidance-deferrals.md).


### DW-185: Resume an interrupted v6 migration abort through an operation-and-inventory-authorized recovery path.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: review of five magic-link safety deferrals (2026-10-23)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-five-magic-link-safety-deferrals.md`
archived: 2026-10-25

### DW-186: Qualify candidate-index and catalog read deadlines separately from authority-history allowances.

status: done 2026-10-23
origin: migrated from legacy ledger ("Deferred from: review of five magic-link safety deferrals (2026-10-23)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-five-magic-link-safety-deferrals.md`
archived: 2026-10-25

### DW-187: Remove duplicate gateway app-channel parameter registration before current-graph Timesheets AppHost runtime qualification.

status: done 2026-10-24
origin: migrated from legacy ledger ("Deferred from: review of five magic-link safety deferrals (2026-10-23)"), 2026-10-25
source_spec: `_bmad-output/implementation-artifacts/spec-five-local-apphost-boundary-deferrals.md`
archived: 2026-10-25

### DW-188: Assess the unrelated fast-uri, ip-address, and undici npm release-tooling advisories in a separate dependency increment.

origin: migrated from legacy ledger ("Deferred from: five build and hosting deferrals advisory refresh (2026-10-24)"), 2026-10-25
location: evidence/five-build-and-hosting-deferrals/20261024/npm-audit.json
source_spec: `_bmad-output/implementation-artifacts/spec-five-build-and-hosting-deferrals.md`
reason: Fresh root `npm audit --json` on 2026-10-24 exits 1 with three vulnerable packages (fast-uri and ip-address moderate; undici high), while the original braces GHSA-vfj7-8cjw-p6xm was withdrawn on 2026-10-23 and is absent. Exact advisory URLs, dependency paths and suggested fixes are retained in `../implementation-artifacts/evidence/five-build-and-hosting-deferrals/20261024/npm-audit.json`.
status: done 2026-10-26

<a id="deferred-from-five-build-and-hosting-deferrals-advisory-refresh-2026-10-24"></a>
legacy_section: Deferred from: five build and hosting deferrals advisory refresh (2026-10-24)
summary: Assess the unrelated fast-uri, ip-address, and undici npm release-tooling advisories in a separate dependency increment.
evidence: Fresh root `npm audit --json` on 2026-10-24 exits 1 with three vulnerable packages (fast-uri and ip-address moderate; undici high), while the original braces GHSA-vfj7-8cjw-p6xm was withdrawn on 2026-10-23 and is absent. Exact advisory URLs, dependency paths and suggested fixes are retained in `../implementation-artifacts/evidence/five-build-and-hosting-deferrals/20261024/npm-audit.json`. Owner: CI/CD release tooling. Review compatible updates and rerun lockfile audit/signatures through that owner; this advisory correction changes no dependency, lockfile, publish gate, or launch verdict.

resolution 2026-10-26: Affected nonbundled dependencies were updated within their existing ranges. Because current npm tarballs retain vulnerable bundled children, a dedicated integrity-pinned two-package install repairs only ip-address 10.7.5 and undici 6.29.1; root postinstall and explicit CI/release steps cover normal and ignored-script installs. Actual installed versions match both locks; final audit is zero, dependency tree is valid, and registry signatures pass. Direct tooling pins and scanners are unchanged. See [verification](../implementation-artifacts/tests/five-retry-recovery-tooling-deferrals.md).

### DW-189: Reconcile the 15 incoming EventStore fixture findings in the tracked reusable-content secret guard without weakening its checks.

origin: migrated from legacy ledger ("Deferred from: integrated upstream validation of five build and hosting deferrals (2026-10-24)"), 2026-10-25
location: tests/five-build-and-hosting-deferrals.md
source_spec: `_bmad-output/implementation-artifacts/spec-five-build-and-hosting-deferrals.md`
reason: Integrated baseline `6e927633d920eafcefa2635a124810b541264489` contains all 15 reported lines unchanged in Admin UI, PayloadProtection and Sample test fixtures. The full Server executable completed 5,757 tests with one failed guard; the owned privacy-test literal was then replaced by a generated per-test marker, and focused scanning retains only the 15 incoming lines.
status: done 2026-10-26

<a id="deferred-from-integrated-upstream-validation-of-five-build-and-hosting-deferrals-2026-10-24"></a>
legacy_section: Deferred from: integrated upstream validation of five build and hosting deferrals (2026-10-24)
summary: Reconcile the 15 incoming EventStore fixture findings in the tracked reusable-content secret guard without weakening its checks.
evidence: Integrated baseline `6e927633d920eafcefa2635a124810b541264489` contains all 15 reported lines unchanged in Admin UI, PayloadProtection and Sample test fixtures. The full Server executable completed 5,757 tests with one failed guard; the owned privacy-test literal was then replaced by a generated per-test marker, and focused scanning retains only the 15 incoming lines. Exact paths, baseline fingerprints and final broad/focused results are retained by `_bmad-output/implementation-artifacts/tests/five-build-and-hosting-deferrals.md` and its dated receipts. Owner: Hexalith.EventStore test/security maintainers. This is a pre-existing integrated-baseline verification blocker, not a passing broad gate; do not add scanner exclusions merely to suppress it.

resolution 2026-10-26: Integrated upstream 80993d367f8bcafb3e6eda97568ebf0825dd1821 already replaces all 15 selected credential-shaped literals with generated fixture values. Admin/Sample target lanes pass 7 each and policy lifecycle passes 22; the unchanged full tracked-content guard passes 1/1 in a disposable focused compilation against the normal EventStore root, including newly staged SDK sources. Full Server.Tests compilation remains blocked separately by upstream CatalogConstruction CS0234 for missing sibling Tenant routing types; no exclusions or scanner weakening were applied. See [verification](../implementation-artifacts/tests/five-retry-recovery-tooling-deferrals.md).

### DW-190: Qualify the combined fresh-v7 bootstrap read cost against its delivery deadline.

status: done 2026-10-26
origin: review of five read-model boundary deferrals, 2026-10-25
source_spec: _bmad-output/implementation-artifacts/spec-five-read-model-boundary-deferrals.md
location: src/Hexalith.Timesheets.Projections/MagicLinks/MagicLinkTokenHashCapabilityIndexProjectionHandler.cs
reason: Unverified medium latency risk: refusing direct legacy layouts adds a direct single-root and 256 bounded shard reads before selected-layout inspection. Peak concurrency/cancellation are verified, but no current deployed combined-path latency acceptance is established.
evidence: Blind review B10. Measure the combined direct and selected bootstrap path with controlled read delays and the actual delivery cancellation/deadline, then include it in current-graph runtime qualification. No timeout failure has been demonstrated and no runtime acceptance is claimed; deployment inventory and obsolete-writer fencing remain required.

resolution 2026-10-26: Local combined bootstrap qualification is complete: both paths measure all direct/selected reads and metadata, nine logical/raw/snapshot/cancellation/recovery cases pass, and current-source run-5b2g61ov completes the persisted journey/restart with identical source hashes, owned cleanup and matching shared preservation. The deployed latency remainder is explicitly retained as open DW-194; this closure grants no deployed acceptance. See [verification](../implementation-artifacts/tests/five-local-runtime-evidence-deferrals.md).

### DW-191: Verify ownership of the dashboard socket answering the local health probe.

status: done 2026-10-26
origin: review of five AppHost security/runtime deferrals, 2026-10-26
source_spec: _bmad-output/implementation-artifacts/spec-five-apphost-security-runtime-deferrals.md
location: scripts/run_isolated_magic_link_dapr.py
evidence: The previous checker validated PID/start, restored executable ancestry, process URL and direct HTTP health, but did not map the socket inode to the process. Positive kernel socket-inode ownership evidence and an actual DCP run are required.

resolution 2026-10-26: Actual current-source run-5b2g61ov binds the NuGet dashboard to two kernel listener sockets and sends /health to verified numeric loopback before/after identical PID/start/inode checks. Native IPv4/IPv6/mapped, foreign/shared listeners, changed identity and poisoned-localhost regressions pass. See [verification](../implementation-artifacts/tests/five-local-runtime-evidence-deferrals.md).

### DW-192: Bind local qualification to the evaluated MSBuild dependency roots.

status: done 2026-10-26
origin: review of five AppHost security/runtime deferrals, 2026-10-26
source_spec: _bmad-output/implementation-artifacts/spec-five-apphost-security-runtime-deferrals.md
location: scripts/run_isolated_magic_link_dapr.py
evidence: The runner resolved the default EventStore source executable while the consuming graph supported explicit root overrides. The approved local increment scopes this fixture to the evaluated default graph and refuses alternate roots before resource startup; ordinary build override support remains unchanged. Verification must compare the actual evaluated graph and hashed execution inputs with receipts.

resolution 2026-10-26: The fixture admits only its evaluated default source graph before resource creation; all eight root-setting deletion mutations are detected. Current-source qualification retains 19 graph nodes, 278 unique evaluated import fingerprints, 926 execution/restore hashes, participating repository and imported Builds identities, with identical before/after snapshots. Ordinary build root overrides are unchanged. See [verification](../implementation-artifacts/tests/five-local-runtime-evidence-deferrals.md).

### DW-193: Use direct HTTP transport for credential-bearing local journey calls.

status: done 2026-10-26
origin: review of five AppHost security/runtime deferrals, 2026-10-26
source_spec: _bmad-output/implementation-artifacts/spec-five-apphost-security-runtime-deferrals.md
location: scripts/local_aspire_magic_link_journey.py
evidence: The prior call helper used urllib.request.urlopen with workload-assertion/app-channel headers, permitting default redirects and environment proxies. The existing owned direct opener is reusable; real redirect/proxy tests and current-source journey evidence must verify the correction.

resolution 2026-10-26: Journey credential and metadata calls use the existing direct opener; real 302/307 and poisoned-proxy cases preserve status/bytes without forwarding credentials. The actual persisted current-source journey passes 1/1 with no skips and matching cleanup/preservation. See [verification](../implementation-artifacts/tests/five-local-runtime-evidence-deferrals.md).

### DW-194: Qualify deployed combined bootstrap latency against effective delivery budgets.

status: open
origin: deployed remainder of DW-190, retained by the approved five-local-runtime-evidence spec, 2026-10-26
source_spec: _bmad-output/implementation-artifacts/spec-five-local-runtime-evidence-deferrals.md
location: docs/launch-readiness.md
reason: Controlled local measurements and the manual isolated journey do not establish deployed automatic-delivery latency or the deployed client's effective timeout configuration.
evidence: [Local measurements](../implementation-artifacts/tests/five-local-runtime-evidence-deferrals.md#bootstrap-measurement-and-cancellation) cover exact direct/selected logical inventories and metadata, complete raw SDK state IO including batch reads, both bootstrap paths, the installed default ten-second reference budget, and cooperative cancellation/recovery. Owner: release/platform owner under Story 3.6. Before deployment acceptance, establish actual client options and cancellation propagation, current component/network latency across ordinary and streamed bootstrap, certified inventory, obsolete-writer fencing and automatic delivery. Keep deployed acceptance unfinished and launch FAIL until those gates pass.

- source_spec: `_bmad-output/implementation-artifacts/spec-five-local-runtime-evidence-deferrals.md`
  summary: Medium, unverified — establish whether the restored native dashboard can share its listener with a process whose descriptors cannot be inspected.
  evidence: Review B6 shows that additional inaccessible holders cannot be ruled out by the observable FD inventory. The qualified dashboard's own socket ownership is positively verified; no supported native lifecycle transferring that listener to an inaccessible holder is demonstrated. An actual restored-process handoff and socket-inode trace would settle whether the probe recipient can differ. Do not infer system-wide exclusivity from visible owners alone.

Update 2026-10-27 to the dashboard visibility/handoff follow-up: local diagnostics retain pre/post-health and post-journey native observations plus aggregate visibility limits. Real inherited/SCM_RIGHTS process regressions are synthetic lifecycle evidence only. No native transfer defect is demonstrated; inaccessible holders, unobserved transfer and exclusivity remain unresolved. See [investigation and limits](../implementation-artifacts/tests/remaining-local-deferred-followups.md#native-dashboard-investigation). This update does not close the obligation or any deployed gate. Final local run `run-pjnjhza6` retains four identical native PID/start/inode observations through the gateway restart journey, with source equality, completed cleanup and shared preservation. No transfer is demonstrated; the obligation remains open.

- source_spec: `_bmad-output/implementation-artifacts/spec-five-local-runtime-evidence-deferrals.md`
  summary: Medium — independently verify effective composed gateway HTTP timeout options and cancellation propagation into a blocked projection read.
  evidence: Review B10 confirms that current tests use the installed ten-second default with direct coordinator cancellation, while the manual journey uses its separate socket timeout. They do not constitute a composed HTTP attempt-timeout test. Reuse the actual gateway defaults and mapped projection endpoint to resolve configured options and observe cancellation reaching a blocked read; retain deployed acceptance and DW-194 separately.
 Resolution 2026-10-26: Done locally. The actual EventStore ServiceDefaults unnamed HTTP client resolves ten-second attempt/thirty-second total budgets; real sender timeouts cancel blocked mapped-route bootstrap reads while preserving pending journal and accepted owner checkpoint. Cold mapped-route retry drains the original delivery and selects the persisted index. [Verification](../implementation-artifacts/tests/five-retry-recovery-tooling-deferrals.md) retains exact commands and initial diagnostic corrections. Deployed DW-194 remains open.

- source_spec: `_bmad-output/implementation-artifacts/spec-five-retry-recovery-tooling-deferrals.md`
  summary: Qualify or extend certified abort repair beyond its bounded source-guard manifest capacity.
  evidence: Independent review B6 verifies a maximum of 4096 guards and 256 KiB serialized request data, while the existing v6 migration streams a global multi-tenant inventory with only a per-tenant 10000-owner bound. Larger inventories had no certified abort recovery before this increment and remain unsupported by the bounded repair path. Before deployment, measure the certified full shard/page inventory against those limits; a scalable chunked immutable guard manifest and restart/catch-up proof are needed to extend support. Default certification remains denied and launch remains FAIL.

Qualification update 2026-10-28 for the bounded-manifest follow-up: persisted valid v6 inventories qualify the existing local bound only. A 1191-guard request repairs and drains at exactly 262144 bytes; 262145 bytes refuses, preserving the source, corrupt metadata, witness, owner checkpoint, fence and delivery. Valid 4096- and 4097-guard inventories already exceed 256 KiB and refuse; the byte bound prevents these fixtures from independently qualifying guard-count-ceiling acceptance. The SDK limits are unchanged. Extension to larger inventories and actual deployed inventory measurement remain **open** under the platform/release owner; no closure is claimed for scalable manifests or deployed certification. See [fixtures, exact commands and limits](../implementation-artifacts/tests/remaining-repair-and-guidance-deferrals.md).

  update 2026-11-04: Current-source audit confirms that the module still constructs one complete guard array and the SDK still limits it to 4,096 guards / 262,144 bytes. The prior 1,191-guard exact-byte fixture does not qualify larger inventories or the guard-count ceiling independently. No complete certified deployed inventory or chunked SDK manifest contract is supplied. This obligation remains open; no limits, provider, source or gitlink is changed. See [five-entry audit](../implementation-artifacts/tests/five-deferred-work-audit-20261104.md).

- source_spec: `_bmad-output/implementation-artifacts/spec-remaining-deferred-work-scope.md`
  summary: Medium — retain privacy-safe failure-time dashboard ownership observations if richer handoff diagnosis is required.
  evidence: Independent review B4 confirms the existing ownership checker raises a fixed error before retaining conflicting owner/inode observations. The new positive lifecycle snapshots do not repair that pre-existing failure-time trace limitation. No native transfer is demonstrated. An actual failed native ownership observation with sanitized expected/observed PID-start/inode tracing would settle the handoff diagnosis; inaccessible holders and transfers between observations remain unresolved.

Local implementation update 2026-10-27: [Failure-time diagnostic follow-up](../implementation-artifacts/tests/remaining-local-deferred-followups.md#failure-time-ownership-diagnostic-follow-up--2026-10-27) retains partial expected numeric PID/start, listener inodes/visible holders, fixed failure stages and visibility limits before initial/post-journey refusals. Independently reviewed controlled real Python sharing/transfer and incomplete-visibility regressions verify on-disk evidence preservation and owned cleanup through execute/finally; the serialized full runner suite passes 193 tests without skips/failures/errors. Failed-health diagnostics and post-journey rediscovery refusals retain available observations without granting success. This completes the local diagnostic implementation only. The attempted native baseline refused an existing AppHost before startup; that foreign session was preserved. Actual failed native ownership tracing, inaccessible holders, unobserved native transfers and system-wide exclusivity remain **open**. No deployed acceptance or launch FAIL gate changes.

Native qualification update 2026-10-28, applying to both unnumbered dashboard follow-ups above: `DOTNET_CLI_HOME=/tmp/dotnet-cli-home SSL_CERT_FILE=/home/administrator/.aspire/dev-certs/https/B574B914F76DCDEA2E5B39D008818B6436BDD657F3619ECEB1BF89052DCFD148.crt python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --public-port 18080 --log-directory /tmp/timesheets-native-qualification-20261028/runtime` exits 0 in 282.586 seconds on Timesheets `69f3622b17de70bf3e9043f96577f2b6d1a4cbd9`, with one live persisted journey passing in 74.349 seconds without skips/errors/failures. Matching Debug/source restore selects actual native Dashboard/DCP 13.6.3; four pre/post-health observations around the journey retain PID/start `3875660/5772873` and inodes `36423797/36423798`. Source/asset equality, gateway PID/start replacement, all 22 captured exits, owned cleanup and shared preservation pass. Native samples record 38–39 inaccessible processes and 45 inaccessible descriptors, without claiming exclusivity. Serialized command `DOTNET_CLI_HOME=/tmp/dotnet-cli-home python3 -m unittest discover -s scripts -p test_isolated_magic_link_dapr.py -v` passes 193 tests, including six synthetic failure/cleanup cases. No native ownership refusal occurred, so actual failed-native diagnostic survival remains unqualified; the watcher observed no failure receipts. A separate post-run convenience inventory assertion failed without retaining the offending response; the next read-only Aspire/Dapr capture reported zero rows. Its cause remains unclassified, with no stop or repair inferred. Exact commands, package/source identities, receipts and limits are in [the dated qualification](../implementation-artifacts/tests/remaining-local-deferred-followups.md#restored-native-diagnostic-qualification--2026-10-28). Successful native observations are qualified locally; actual failed native tracing, inaccessible holders, unobserved native transfers and system-wide exclusivity remain **open**. Every numbered unresolved obligation, deployed acceptance gate and launch **FAIL** is preserved.

Final verification update 2026-10-28: both independent review layers and post-fix evidence-audit rechecks complete; ten synthetic contradictory-evidence cases reject while the unchanged native baseline passes. These are evidence-checker corrections, not native diagnostic fixes. Five default compiled suites pass; IntegrationTests exits 1 with 978 passed, one failed and five skipped (all six: 2,782 passed / one failed / five skipped). The focused failed method's five cases pass separately; the broad failure remains open below. Later external changes to 11 dependency checkout heads are preserved untouched and excluded from publication. Committed gitlinks and launch FAIL remain unchanged; all 926 native-snapshot static files/build outputs still match. Neither the native run nor existing built-asset tests qualify the later dependency source/import graph. Exact commands, results and identities remain in the dated report and receipts above.

- source_spec: `_bmad-output/implementation-artifacts/spec-native-dashboard-diagnostic-qualification.md`
  summary: Medium — investigate the broad-suite HTTP claims-accessor read-set assertion that passes in the isolated five-case method run.
  evidence: `DOTNET_CLI_HOME=/tmp/dotnet-cli-home tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net10.0/Hexalith.Timesheets.IntegrationTests -noColor` exits 1: `MagicLinkConfirmationHttpBoundaryTests.AdminStateLoadsUseTheHostsHttpClaimsAccessor(useMismatchedClaims: True, claimVariant: "standard")` fails at line 1264 because a synthetic SDK shared-epoch read is outside the expected catalog epoch/generation set. Full output also has HTTP resilience timeouts, without established causation. The same executable with `-method '*AdminStateLoadsUseTheHostsHttpClaimsAccessor' -noColor` exits 0, five passed in 2.837 seconds; all 926 native build/static hashes remain unchanged. Root cause and any production impact are unverified; establish the suite-context read origin before changing fixture/read-set expectations or authorization. This is outside native dashboard diagnostics, which passed. Owner: Timesheets integration-test maintainer. See `_bmad-output/implementation-artifacts/tests/remaining-local-deferred-followups.md#restored-native-diagnostic-qualification--2026-10-28` and `../implementation-artifacts/evidence/dashboard-native-qualification-20261028/verification.json` / `focused-claims.json`.



Resolution 2026-10-28 for the immediately preceding broad-suite HTTP claims-accessor follow-up: the local fixture audit defect is demonstrated and corrected. The original unexpected tenant-1 catalog epoch is read by SDK promoted cleanup outside HTTP; a barrier-controlled real cleanup replay on the published historical gitlinks makes the former global read-window assertion fail on that exact address. Request-scoped full store/key observations preserve the strict assertion; an actual foreign read inside HTTP is still rejected. The final bound red/green receipts identify source inputs and assemblies. Historical and current focused lanes each pass nine cases, and the current full serial IntegrationTests suite passes **981 / zero failed / five skipped** (986 total; 718.468 suite seconds). The original broad failure remains historical FAIL evidence: the separate unmodified historical full run passed 979 with five skips and did not naturally reproduce it. Exact original worker/scheduler timing was not recorded and is not reconstructed. The isolated passing deadline test emits the historical timeout-event pattern, while the cleanup replay emits no timeouts; no historical timeout-to-claims causation is claimed. See [investigation, exact commands, identities and limits](../implementation-artifacts/tests/remaining-local-deferred-followups.md#http-claims-accessor-read-isolation--2026-10-28), `../implementation-artifacts/evidence/http-claims-read-isolation-20261028/experiment-identity-chain.json` and `current-full-serial.json`. Authorization, tenant isolation, admission guards, timeouts, published gitlinks, launch **FAIL**, deployed gates and all native-dashboard visibility limits remain unchanged. The local fix is complete; original unrecorded natural timing and deployed/runtime acceptance remain limits, not passing qualifications.

- source_spec: `_bmad-output/implementation-artifacts/spec-http-claims-read-isolation.md`
  summary: Restore current main's full Debug/source solution graph after its published EventStore gitlink raises three Aspire dependency floors above root pins.
  evidence: On Timesheets `787a3d178e5d9bf135fe5138f1f8ee6b4247fa31`, EventStore `41456b6ec8b8baf8e0ac4d0ff2f5e86f7a10be16` and Builds `81ab049208678bd6616828824729c0ddac02f7d1`, `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` exits 1 with NU1109: AppHost pins Aspire.Hosting/Redis 13.6.3 and Keycloak 13.6.3-preview.1.26521.2 below upstream 13.6.4 / 13.6.4-preview.1.26523.11. The narrow IntegrationTests project graph restores/builds and passes as recorded above; that does not qualify the solution/AppHost graph. Owner: build/AppHost integration maintainer in a story naming those projects. No pin, warning gate or source/gitlink was changed to suppress this separate pre-existing blocker. Exact command/output: `../implementation-artifacts/evidence/http-claims-read-isolation-20261028/current-restore.json` and `.log.gz`.

Resolution 2026-10-28 for the immediately preceding Debug/source solution-restore follow-up: **done locally**. Independent checkout at Timesheets `740130d2db103cb7a6b96d9a399a3bf4ba5d5fc4`, EventStore `41456b6ec8b8baf8e0ac4d0ff2f5e86f7a10be16`, Builds `81ab049208678bd6616828824729c0ddac02f7d1` and all other published root gitlinks reproduces NU1109. Final root Aspire floors and AppHost SDK align at catalog 13.6.4 / Keycloak 13.6.4-preview.1.26523.11, with unchanged topology, warning gates, gitlinks and HTTP claims assertions. Matching required full-solution Debug/source restore/build pass; build has zero warnings/errors. Existing configuration-only checks pass all 67 cases without Start/Run. Six compiled suites execute individually and serially: 2,790 total / 2,785 passed / five existing skips / zero failed/errors/not-run. All nine claims-read cases pass and both source files remain byte-identical. Exact commands, graph/import/SDK identities, intermediate red/green evidence, XML and source/artifact manifests are in [the dated report](../implementation-artifacts/tests/remaining-local-deferred-followups.md#published-debugsource-restore-alignment--2026-10-28) and `../implementation-artifacts/evidence/debug-source-restore-20261028/`. Independent review corrects the intermediate patch provenance and dated documentation; Conventional Commit validation passes. Original workspace and dependency states match. Runtime preservation is observationally limited: 15/66 baseline PID/start/name identities match and 51 processes are absent; cause/timing remain unclassified, with no task-issued runtime lifecycle/state command or repair inferred. This closes only this build blocker. Historical broad FAIL, launch **FAIL**, all ten numbered open obligations, deployed gates and every native-dashboard visibility/failed-tracing limit remain unchanged; no current 13.6.4 native or deployed qualification is granted.

- source_spec: `_bmad-output/implementation-artifacts/spec-debug-source-restore-alignment.md`
  summary: Low — refresh the three synchronized managed instruction entry points' pre-existing AppHost SDK version note.
  evidence: Independent review R2 finds AppHost 13.6.1 in AGENTS.md, CLAUDE.md and .github/copilot-instructions.md, already stale against the base commit's actual 13.6.3 and now against aligned 13.6.4. Required build commands remain correct. The build workflow defers instruction-entry edits; update the managed context consistently in a separate guidance refresh without rewriting historical evidence.

Resolution 2026-10-28 for the managed-guidance refresh: **done locally**. `../../AGENTS.md`, `../../CLAUDE.md` and `.github/copilot-instructions.md` now agree as normalized text, identify the configured/catalog-aligned AppHost SDK 13.6.4, and distinguish the historical 2026-10-26 local pass from the current unqualified runtime. The retained 13.6.4 admission refusal and this increment's failed shared-state-preservation baseline remain explicit; source/package builds and configuration-only probes grant no runtime acceptance. The README's current EventStore selection is synchronized with the 3.128.4 repair API consumer pin. See [verification](../implementation-artifacts/tests/remaining-repair-and-guidance-deferrals.md). Historical failures, all remaining deployed obligations, native visibility/failed-tracing limits and launch **FAIL** are retained.



Resolution 2026-10-28 — **Release/published-package qualification of `94d0a6cd1182b6c9f3ee3392e016cab4004eb3b8` is complete**. This supplements the earlier Debug/source-only resolution without rewriting its historical limits. Source-bound CI run `40670628561` supplies successful Release full-solution restore/build, six-package consumer validation, 67 no-resource AppHost configuration checks and all six individual, serial suites: **2,790 total / 2,785 passed / five existing skips (three opt-in facts and two unconditional placeholders) / zero failures/errors/timeouts/aborted**. All nine HTTP claims cases pass unchanged. Both artifact ZIP digests are checked against GitHub metadata; actual TRX rows and non-overlapping suite intervals are independently audited. Coverage is disabled; the initial contrary inference is retained with an explicit correction. An independent checkout at the target's thirteen published root gitlinks evaluates a 16-node Release/package graph with catalog/SDK/Aspire 13.6.4 and no dependency source-project nodes. Exact requested restore and warnings-as-errors build pass locally, with zero warnings/errors. No demonstrated package/build defect warrants another pin, AppHost, topology, gitlink or assertion change. Original workspace/dependency states and build inputs/outputs match their receipts; no nested submodule or runtime resource is started. Read-only runtime samples do not establish continuity: the pre-review sample matches 4/22 baseline identities with 18 absent, cause/timing/ownership unclassified; the earlier 51/66 disappearance remains unclassified. Historical failures, launch **FAIL**, all ten numbered open obligations, deployed/native gates and prior diagnostic limits remain unchanged. Exact commands, full revisions, artifacts, results, review and preservation limits: [report](../implementation-artifacts/tests/remaining-local-deferred-followups.md#releasepublished-package-aspire-qualification--2026-10-28), `../implementation-artifacts/evidence/release-package-aspire-20261028/` and `../implementation-artifacts/spec-release-package-aspire-qualification.md`.


Local Aspire 13.6.4 qualification update, 2026-10-28: the new independent checkout at `670546c496192dfdd79be695de24200fe445488c` and its thirteen exact published root gitlinks passes fresh Debug/source restore and full warnings-as-errors build (zero warnings/errors). The unchanged supported security-smoke command exits 1 before resource creation: `Required port 3501 is occupied; no AppHost started`. Admission records no infrastructure or AppHost startup; empty-invocation owned cleanup is complete. Dapr/Aspire inventories were empty, and later read-only socket samples identify no listener or owner; the refusal cause/session is unclassified. No retry, foreign-session stop/restart/repair or guard bypass was attempted. Current 13.6.4 readiness, native dashboard PID/start/inodes/health, generated security credentials, persisted journey, gateway replacement, shared-state preservation and native exit proof remain **unqualified**. Restored package/file identities and the new Debug build do not replace runtime acceptance. The earlier native 13.6.3 successes and synthetic refusal/transfer tests retain their historical scope; both unnumbered native follow-ups remain open. Original workspace/dependency samples match; 22/547 initially visible PID/start identities are absent at a later sample and remain unclassified, alongside the prior 51/66 Debug and 18/22 Release disappearances. No continuous runtime preservation or deployed acceptance is claimed. No implementation, package pin, gitlink, HTTP claims regression, authorization, warning gate or launch verdict changed. Launch remains **FAIL**; Story 3.6, all numbered open obligations and deployed gates remain open. Exact commands, source/package identities, refusal, zero-resource cleanup, source preservation and limits: [qualification attempt](../implementation-artifacts/tests/remaining-local-deferred-followups.md#aspire-1364-local-qualification-attempt).

- source_spec: `_bmad-output/implementation-artifacts/spec-remaining-repair-and-guidance-deferrals.md`
  summary: Medium, unverified — qualify full-manifest construction memory and scan cost before enabling certified repair for a large production inventory.
  evidence: Review B4 observes complete source enumeration and guard collection before the SDK applies its 4096-guard/256-KiB request bounds. The bounded fixtures prove refusal and preservation, not an operational memory/latency budget. Default certification remains denied; scalable manifest support and deployed inventory measurement remain open. Measure a complete independently certified inventory against agreed resource budgets and determine whether bounded/streamed construction is needed without weakening completeness or integrity checks. No intolerable supported-inventory resource failure was demonstrated.

  update 2026-11-04: Current-source audit confirms complete guard collection, sorted digest serialization, SDK serialization/cloning and repeated verification before repair. The task has no agreed operational budgets or complete certified representative deployed inventory. Existing bound/refusal correctness is not memory/latency qualification. This obligation remains open; production certification stays denied. See [five-entry audit](../implementation-artifacts/tests/five-deferred-work-audit-20261104.md).

- source_spec: `_bmad-output/implementation-artifacts/spec-five-retry-recovery-tooling-deferrals.md`
  summary: Reconcile Timesheets HTTP test fixture admission with the newer EventStore source route-catalog authority without bypassing platform guards.
  evidence: On 2026-10-30 a fresh matching Debug/source solution restore/build succeeds, but both unchanged KeyedHttpRetryReconcilesOpaqueCommittedOriginalEffects cases and both new MultipleIdempotencyKeyValuesDenyWithoutSubmission cases receive 503 from /project/v2 during ProjectValidStateAsync, before retry logic. Current EventStore source has DomainRouteCatalogFilter/DomainRouteCatalogGuard; the isolated published 3.128.4 Integration graph builds and passes the same four cases. Resolve through supported route-catalog activation/fixture setup and rerun source HTTP coverage; original five-item publication is already complete.
  resolution: RR-P1 resolved locally on 2026-10-30 through supported Development prepare/ready/commit, independently observed projection inventory and committed generation headers. All four originally affected source cases pass; the latest focused set passes 32/32 with eleven catalog refusals, exact state checks and unchanged platform guards. See `../implementation-artifacts/evidence/five-retry-recovery-tooling-deferrals/resume-20261030/rr-p1/checks.json`. The unrelated current SDK secret-scan failure and real command-admission enrollment remain separate open entries; no runtime or deployed acceptance is inferred.

- source_spec: `_bmad-output/implementation-artifacts/spec-five-retry-recovery-tooling-deferrals.md`
  summary: Medium — sanitize scheduler HTTP protocol failures in the existing shared-preservation observation tooling (RP-B1/RP-E1).
  evidence: Independent review reproduced `BadStatusLine` escaping `read_only_shared_snapshot` because its catch tuple excludes `http.client.HTTPException`; malformed/truncated scheduler responses can bypass SharedObservationError and shared-observation-failure.json and retain response bytes in a traceback. This code predates the RR-P1 fixture resume. Add offline protocol-failure regressions and retain sanitized refusal receipts; no live qualification was run during this review.
  resolution 2026-11-03: Closed locally. Protocol exceptions during scheduler open and body read now enter the sanitized SharedObservationError path, retaining safe phase/category/timestamps and withholding response details from receipts and rendered tracebacks. The initial full 237-test fixture suite passes; final focused checks pass all eight injected cases, two real malformed-wire cases and response cleanup. The post-review full rerun remains blocked by canonical runtime-admission contention and is retained separately. No shared service or live qualification ran. See [verification](../implementation-artifacts/tests/five-scheduler-and-secret-findings-20261103.md).

- source_spec: `_bmad-output/implementation-artifacts/spec-five-retry-recovery-tooling-deferrals.md`
  summary: Medium — bind scheduler preservation reads to the intended endpoint without environment proxies or redirects (RP-B2).
  evidence: Existing `read_only_shared_snapshot` calls ordinary `urllib.request.urlopen` for loopback scheduler range reads, unlike `fixture_urlopen`, which explicitly disables proxies and redirects. Configured proxies/redirects can change the observed endpoint while the receipt names loopback. This code predates the RR-P1 fixture resume. Reuse the protected transport and add offline redirect/proxy refusal coverage before any later qualification; current runtime qualification and launch FAIL remain unchanged.
  resolution 2026-11-03: Closed locally. The scheduler uses the existing protected owned_http_open transport with the exact loopback range endpoint, POST body and 20-second timeout. Owned ephemeral HTTP servers prove direct success under poisoned proxy variables and refusal of 301/302/303/307/308 without contacting a proxy or redirect destination. The initial full 237-test fixture suite and final focused checks pass; the post-review full rerun is separately admission-blocked. Runtime qualification and launch FAIL remain unchanged. See [verification](../implementation-artifacts/tests/five-scheduler-and-secret-findings-20261103.md).

- source_spec: `_bmad-output/implementation-artifacts/spec-five-retry-recovery-tooling-deferrals.md`
  summary: Medium — resolve three pre-existing current-source EventStore route-catalog fixture secret-scan violations without weakening the scanner.
  evidence: Fresh unchanged `SecretsProtectionTests.TrackedReusableContent_DoesNotContainUsableSecrets` at SDK source `5945ba8b3575f76597075e460bb9a973453272ea` fails 1/1 with three path-only findings: `tests/Hexalith.EventStore.Server.Tests/Routing/CatalogBackendHttpTests.cs:51`, `CatalogRefusalDiagnosticsTests.cs:16`, and `CatalogTransportIsolationTests.cs:106`. The dependency checkout was clean before and after verification and is outside this resume's edit authorization. Original credential-fixture lanes still pass Admin UI 7, Sample UI 7, PolicyLifecycle 22; no scan exclusion or SDK change was made. Retain the current failed gate separately from historical publication evidence.
  resolution 2026-11-03: All three findings closed by current-source verification. EventStore 0e5ecebc13e8d11afe6d46b6e6de5c877c58acc7 contains inert placeholders at the three cited sites. Its matching SDK 10.0.403 Debug/source restore/build pass with zero warnings/errors; the unchanged exact reusable-content scanner passes 1/1, zero failures/skips/errors. Source/assembly identities, XML, three fixture hashes and clean unchanged dependency receipts are retained in [verification](../implementation-artifacts/tests/five-scheduler-and-secret-findings-20261103.md). No scanner exemption, dependency edit or gitlink change was needed; the earlier failure remains historical evidence.

- source_spec: `_bmad-output/implementation-artifacts/spec-five-retry-recovery-tooling-deferrals.md`
  summary: Reconcile owner-declared Timesheets command routing/idempotency admission with the newer EventStore source before claiming protected /process HTTP dispatch.
  evidence: Current `DomainRouteCatalogGuard` requires an exact command declaration and joined admission facet. Timesheets currently supplies no `IDeclaredIdempotencyIntentAdapter`; the HTTP fixture enrolls its actual named projection handlers only. The completed source Integration run therefore reports 503 before the forged-origin command reaches the processor. Source regression coverage now asserts this fail-closed HTTP refusal, unchanged gateway state and the registered keyed processor's separate original rejection; package-mode retains its historical mapped HTTP assertion. Do not manufacture a permissive command facet or infer source runtime qualification. A future owner-declared route/policy/adapter/key inventory must pass platform admission and end-to-end HTTP checks; launch remains FAIL.
  resolution 2026-11-02: Closed for the local source fixture. Four exact owner declarations, processor inventory and full-payload semantic adapters join the fixture's independently observed command targets and committed Development admissions. The protected `/process` route now returns the processor's rejection for forged intent while undeclared commands still receive 503; retry and concurrent HTTP tests verify one stored original effect. These are isolated source-fixture results, not deployed authority or current runtime acceptance. See [five-current-deferred-work verification](../implementation-artifacts/tests/five-current-deferred-work-20261102.md).

- source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-obtain-current-source-isolated-live-magic-link-proof.md`
  summary: Medium, unverified — run the pinned LaunchReadinessTests over the attempt-9 appends to `docs/launch-readiness.md` and the Story 3.6 record.
  evidence: Attempt 9 ended at a terminal runner failure. Its spec then allowed only static checks, so `tests/Hexalith.Timesheets.ArchitectureTests/bin/Debug/net10.0/Hexalith.Timesheets.ArchitectureTests -class '*LaunchReadinessTests' -noColor` did not run after the document appends. Run it once before relying on those documents. A pass settles this entry.
  resolution 2026-11-02: Closed. The specified built ArchitectureTests class ran once after the Current Assessment edit: 16 passed, zero failed/skipped/errors. The check validates the record's pinned assertions; it does not qualify the live runtime.

- source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-obtain-current-source-isolated-live-magic-link-proof.md`
  summary: Medium — the isolated runner's shared-Redis baseline is one atomic full-DB0 Lua `KEYS`/`DUMP`/`PTTL` read with a 20-second socket timeout. It cannot finish on the shared developer Redis and may block foreign clients.
  evidence: `scripts/run_isolated_magic_link_dapr.py:1340-1377`. On 2026-10-28, the preservation investigation recorded DB0 at about 829k keys and two `TimeoutError`s from this reader. Attempt 9 (evidence/3-6/20261101-current-source-live-proof-9) failed the same way: phase `redis_database`, DB0, after 20.02 seconds. Redis keeps running a script after its client disconnects, so other clients can be delayed beyond the timeout. A separately authorized design change is needed, such as a bounded, non-atomic or isolated observation. It must keep the strict preservation gate, and only an idle, smaller DB0 would allow a pass without it.
  resolution 2026-11-02: Closed for client-impact bounding. The reader checks a conservative 32-MiB server memory bound and `DBSIZE` before Lua, then repeats both atomically before `KEYS`; Lua refuses above 1,024 keys, exact 64-KiB per-key `MEMORY USAGE ... SAMPLES 0`, or a cooperative 250-ms elapsed bound checked again before success. Incomplete observations retain sanitized failure receipts and cannot pass preservation. All 205 initial offline runner tests and four focused review-fix tests pass. Owned disposable Redis probes confirmed elapsed refusal; no shared-store read ran. Large-DB qualification remains a separate open gate.

- source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-obtain-current-source-isolated-live-magic-link-proof.md`
  summary: Low — attempt 8's committed SHA256SUMS and report provenance list three runner `.log` files that `.gitignore` `*.log` kept out of the commit.
  evidence: `git ls-files evidence/3-6/20261101-current-source-live-proof-8/runner` lists no `01`–`03` logs, while its `SHA256SUMS` lines 16–18 name them. In a clean checkout, `sha256sum -c` fails. Older packets such as `20261017t142841z-deployment-authority-runtime/local-runtime/*.log` keep ignored logs too. Record the omission, or retain the logs as text, without rewriting historical receipts.
  resolution 2026-11-02: Closed as a provenance correction. The attempt-8 README names all three absent ignored logs and the exact SHA256SUMS rows that fail in a clean checkout. Its amended README also differs from the historical README row; the original committed README blob still verifies. Original hashes and manifest bytes remain untouched; the missing original bytes were not reconstructed.

- source_spec: `_bmad-output/initiative-timesheets/archive-v6/spec-3-6-obtain-current-source-isolated-live-magic-link-proof.md`
  summary: Low — the "Current Assessment" summary in `docs/launch-readiness.md` is older than live-proof attempts 7–9 and does not name the current shared-Redis baseline-timeout blocker.
  evidence: The current blocker appears only in the appended attempt dispositions near the end of the file. Each attempt authorization kept every earlier document byte unchanged, so refreshing the summary needs its own authorized, non-append edit that keeps the pinned LaunchReadinessTests text.
  resolution 2026-11-02: Closed. Current Assessment now summarizes attempts 7–9 and names the 20.02-second shared Redis DB0 baseline timeout, bounded-reader refusal and remaining gates. Story 3.6 remains in-progress and launch remains FAIL.

- source_spec: `_bmad-output/implementation-artifacts/spec-five-current-deferred-work-20261102.md`
  summary: Qualify complete preservation comparison for a large or actively changing shared Redis without blocking foreign clients.
  evidence: The bounded 2026-11-02 reader safely refuses DBs above 1,024 keys or 32 MiB of server memory before Lua and any capture it cannot certify. Attempt 9's historical DB0 observation timed out after 20.02 seconds; the earlier investigation estimated about 829k keys. This increment ran offline tests and owned disposable Redis probes only. A future qualification requires an independently approved observation design or a quiet, isolated environment with complete pre/post comparison, preserved expiry handling and sanitized receipts. Until then, current runtime and deployed shared-state acceptance remain open.
  update 2026-11-02: The private route-catalog fixture mode removes shared-Redis observation from that owned-isolation journey and binds its catalog authority to a fresh disposable Redis. The single live attempt stopped at occupied Dapr/AppHost admission before any fixture resource or write. This does not qualify large shared-Redis preservation, the new runtime path or deployed acceptance. See [attempt receipt](../implementation-artifacts/evidence/3-6/20261102-route-catalog-live-proof/README.md).

  update 2026-11-04: Current-source audit confirms the bounded 32-MiB server / 1,024-key refusal, repeated atomic guards, exact per-key memory checks and cooperative Lua time checks. The full DB0/13/14 content/expiry comparison is unchanged. No independently approved large/active observation design or quiet certified inventory is available to this task, and no shared service is read. This obligation remains open; bounded refusal does not establish complete large-store preservation. See [five-entry audit](../implementation-artifacts/tests/five-deferred-work-audit-20261104.md).

- source_spec: `_bmad-output/implementation-artifacts/spec-five-current-deferred-work-20261102.md`
  summary: Enroll the complete Timesheets owner declarations in the deployed EventStore route catalog before claiming production command admission.
  evidence: The HTTP host's current `AddEventStoreDomainService` call passes Contracts and Projections assemblies and does not call Development enrollment for the new Server command declaration source. The isolated fixture's committed admission therefore proves local routing only. Production enrollment remains a Story 3.6 authority and topology gate; a deployment must bind the exact owner source and independently observe actual receivers.
  resolution 2026-11-02: The host now enrolls Server and Projections assemblies through `AddEventStoreDevelopmentDomainCatalog`; only Projections carries a declaration source, with all four Server command policies and four named projections. Server retains the adapter source. The SDK keeps Development registration inert without private bootstrap configuration. The in-process fixture consumes the single compiled owner inventory, SDK receiver targets and all eight schema v3 operation contracts. The matching Debug/source solution build passes with zero warnings/errors, catalog HTTP checks pass 25/25, and six protected command/retry/projection checks pass. Architecture, Contracts, Server, Projections and Works full executables pass 118/118, 108/108, 746/746, 787/787 and 76/76. A first full Integration attempt was stopped after about 15 minutes without a summary. A second full Integration invocation was interrupted by SIGINT after 1,229.135 seconds; xUnit reported 782 total, one cancellation failure in the 9,998-owner rebuild case, five expected skips, zero errors and zero not run (process exit 58). Neither attempt grants a broad Integration pass. This closes local enrollment; independently bound deployed authority, inventory, continuity and shared-rebuild acceptance remain open under Story 3.6.
  update 2026-11-02: AppHost private Development composition now selects the compiled owner and actual gateway/Timesheets receivers over the isolated runner's disposable Redis. Static/focused checks pass; the single supported runtime attempt stopped at occupied Dapr/AppHost admission before profile creation or any catalog receiver/persisted observation. Local runtime and deployed catalog acceptance remain open. See [sanitized receipt](../implementation-artifacts/evidence/3-6/20261102-route-catalog-live-proof/README.md).

- source_spec: `_bmad-output/implementation-artifacts/spec-five-current-deferred-work-20261102.md`
  summary: Compose the deployed owner catalog with declarations for every installed named projection handler.
  evidence: `DevelopmentDomainRouteCatalog.Targets` refuses any installed named projection without an owner declaration. The new Server source covers only its four internal commands; the local fixture independently observes projection handlers. A future production composition must supply complete projection declarations and schema contracts before the SDK can certify it. The host has no such enrollment yet, and Story 3.6 deployed acceptance remains unfinished.
  resolution 2026-11-02: The Projections assembly's sole declaration source joins the exact four installed named handlers with all four Server command policies, canonical receiver methods and operation schemas. The composed fixture reads this complete source, calls `DevelopmentDomainRouteCatalog.Targets`, and seals schema v3; missing owner routes and altered operation schemas refuse during activation before any read-model write. This closes the local declaration/composition gap. Deployed catalog binding and acceptance remain unfinished; no production authority is inferred from Development bootstrap.

- source_spec: `_bmad-output/implementation-artifacts/spec-five-scheduler-and-secret-findings-20261103.md`
  summary: Medium — retain a sanitized shared-observation refusal when scheduler JSON exceeds the parser's nesting limit.
  evidence: Independent review and parent reproduction supply 100000 nested arrays (200001 synthetic bytes) through a mocked scheduler transport. Both baseline 34a521e9daa263612663ca5b70628d2f106d3b9a and the current runner raise bare RecursionError without shared_observation. The pre-existing json.load/catch path omits this parser exception. Preservation cannot pass, but the safe phase receipt is lost. Add a focused refusal regression and safe classification in a separate increment; no shared service was read. See evidence/five-scheduler-and-secret-findings-20261103/preexisting-json-depth-refusal.json.
  resolution 2026-11-03: The scheduler now retains the existing sanitized phase/category/timestamp refusal for RecursionError and MemoryError. A 100000-array parser fixture refuses with scheduler_range/RecursionError, closes its response, restores the deadline state and writes only the six allowlisted receipt fields; no snapshot is returned. Final review-loop focused scheduler checks pass 33/33 and the complete offline fixture suite passes 264/264; the earlier 18/249 receipts remain pre-review evidence. See [bounded scheduler verification](../implementation-artifacts/tests/bounded-scheduler-observation-20261103.md). This closes this local parser finding only; Story 3.6 and launch FAIL remain unchanged.

- source_spec: `_bmad-output/implementation-artifacts/spec-five-scheduler-and-secret-findings-20261103.md`
  summary: Medium, unverified — qualify and bound scheduler HTTP body memory and total observation duration.
  evidence: The pre-existing scheduler path passes its response directly to json.load, whose unbounded read has no byte ceiling; timeout=20 is a socket timeout, not an overall deadline. The direct-transport change preserves those existing semantics. No oversized deployed response, unacceptable supported-inventory memory cost or live trickle was demonstrated. Establish agreed complete-range byte/time budgets, then verify bounded collection and sanitized refusal using owned transports without truncating a range into passing preservation evidence. Runtime/deployed acceptance and launch FAIL remain unchanged.
  resolution 2026-11-03: Conservative local refusal ceilings now require the complete scheduler body within 4 MiB and the entire scheduler open/header/body/parse/validation/fingerprint operation within 20 seconds. Declared oversize refuses before a body read; streamed overflow retains at most one excess sentinel byte and refuses, while truncated or ambiguously framed responses cannot pass. Owned loopback fixtures verify minus-one/exact/plus-one boundaries for declared, close-delimited and chunked bodies, real trickled headers/body and stalls, active SIGINT interruption, peer closure, unchanged complete fingerprints/comparisons and safe on-disk receipts. Unsupported deadline contexts refuse before scheduler I/O and preserve caller signal/timer state. Final review-loop focused checks pass 33/33 and the complete offline suite passes 264/264. Strict bounded raw chunk framing now also refuses negative lengths, malformed separators and incomplete terminal trailers before they can supply preservation evidence. Protected SIGALRM/SIGINT/SIGTERM setup and teardown combine signal masks with bounded deferred callbacks, including delivery from unblocked workers; they complete interrupted transitions, disarm the owned timer, restore caller handlers/mask and preserve the original interruption. Worker-delivered setup deadline callbacks also refuse before scheduler I/O. Real near-limit value decoding/comparison and directly joined owned request handlers are covered; the earlier 18/249 receipts remain pre-review evidence. This closes the two local bound findings, not deployed inventory/resource qualification or runtime acceptance; no shared service was accessed. See [bounded scheduler verification](../implementation-artifacts/tests/bounded-scheduler-observation-20261103.md). Story 3.6 and launch FAIL remain unchanged.


- source_spec: `_bmad-output/implementation-artifacts/spec-bounded-scheduler-observation-20261103.md`
  summary: Medium, unverified — qualify persistent native signal API failures in scheduler deadline cleanup.
  evidence: Review round 2 observes unbounded idempotent retry loops if a native signal transition repeatedly fails before reaching its target state. No persistent failure of the supported Linux calls with the runner's valid arguments was demonstrated. Reproduce an actual supported-environment syscall failure before choosing an escalation design; do not merely stop retrying while leaving an owned timer or handler installed. The local fixture evidence does not qualify restricted or failing native signal implementations.

  update 2026-11-04: Current-source audit confirms idempotent transition and outer cleanup retries. Existing one-shot injection and real-signal fixtures do not demonstrate a supported native call persistently failing with valid arguments. A permanent Python mock would not settle that requirement, and an arbitrary retry cap could leave an owned timer or handler installed. This obligation remains open, unverified; no signal cleanup semantics change. See [five-entry audit](../implementation-artifacts/tests/five-deferred-work-audit-20261104.md).

- source_spec: `_bmad-output/implementation-artifacts/spec-bounded-scheduler-observation-20261103.md`
  summary: Medium — reject duplicate scheduler JSON object names before fingerprinting preservation evidence.
  evidence: Parent reproduction supplies a nonempty kvs followed by duplicate kvs/count names with empty/zero values; the existing JSON parser retains the final names and produces an empty fingerprint. The baseline json.load path has the same behavior, so this predates the bounded-observation increment. Add strict duplicate-name validation with a safe refusal receipt in a separate parser-hardening increment; no real scheduler response or shared service was read.

  resolution 2026-11-04: Closed locally. The scheduler JSON decoder rejects duplicate decoded object names at every level before fingerprinting, including escaped aliases that previously replaced nonempty ranges with empty ones. Seven transport-double cases verify early refusal, closed responses, restored timer/handlers/mask and the six-field private-data-free receipt. Owned declared/close-delimited/chunked HTTP cases refuse duplicates and preserve valid nonempty fingerprints. The final complete offline suite passes 266/266 with no failures/errors/skips; the earlier two deadline-test mock failures are retained and corrected by forwarding the real parser hook. See [five-entry audit](../implementation-artifacts/tests/five-deferred-work-audit-20261104.md). No shared-service observation, current runtime qualification or deployed acceptance is granted; launch FAIL remains.

## Deferred from code review of Story 6.1 (2026-11-23)

- Decide who can issue the stored per-comment finance permission. The current comment issuer copies `ExportInclusion` from the submitted value and issues projection and external-display decisions separately. It also normalizes the shared redaction field for external display. An independent finance decision needs a compatibility rule for older values and for readback of existing magic-link adjustments.
  Resolution 2026-11-24. Done. The trusted comment publication authority issues version 3 finance clearance for the exact text. Finance excludes legacy text without that clearance, and verified command retries can recover retained decisions. [Implementation and verification](../implementation-artifacts/spec-issue-finance-comment-permission.md)
- Align the receipt's current and superseded scope flags with the effective ledger filter in Stories 6.2 and 6.3. The two query flags can select superseded rows while describing the same scope as current-only.
  Resolution 2026-11-23. Story 6.3 reports the effective flags and retains the original filter flags in the receipt. Verified legacy receipts remain recoverable.
- Distinguish a reader's export veto from an empty authorized page in Story 6.3. Check resource-level disclosure loss during traversal and add fresh-row checkpoint and timestamp mismatch cases alongside the existing page-level tests.
  Resolution 2026-11-23. Story 6.3 honors the reader decision on empty pages, rejects disclosure loss and verifies row-level drift independently. [Review findings](tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-read-one-complete-ledger-snapshot-per-export-plan.md#review-findings)

## Deferred from code review of Story 6.2 (2026-11-23)

- Exercise finance receipt recovery and requester attribution through the installed workload gateway and receiver after a host restart. The local actor fixture covers retained storage and receiver decisions. [Launch readiness](../../docs/launch-readiness.md)
- Verify effective current and superseded scope flags and distinguish authorized empty pages from withheld pages during Story 6.3 review. Both local follow-ups are resolved above.

## Deferred from code review of Story 6.3 (2026-11-23)

- Qualify the installed ledger reader’s complete snapshot, correction lineage and canonical cursor progression. Verify that recreating the reader for the same ledger version preserves its snapshot ID and that the same finance request can recover its receipt. [Launch readiness](../../docs/launch-readiness.md)

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md`
  summary: Adopt `HttpContextTimesheetsTrustedContextAccessor.ResolveActorId(user)` on `POST /api/timesheets/external-contributions/` so synthetic `workload:*` subjects without `party_id` fail closed with zero EventStore submissions.
  evidence: `src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:30` still calls `FirstClaimValue(user, "party_id", ClaimTypes.NameIdentifier)`, treating synthetic `workload:*` subjects as a `PartyReference` and bypassing `TimeEntryRecordSubmissionService`'s null-actor guard (pre-existing on the untouched sibling recording route; Story 6.5 scope).

## Deferred from: code review of spec-6-4-persist-workload-authenticated-external-confirmation (2026-11-27)

- [HIGH] Deterministic `CreateMessageId` permanently blocks retries after transient `NoOp`, `TimedOut`, or `PublishFailed` (`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:115,164-214`) — keep Story 6.4 aligned with frozen Spec 6.4 Design Notes and resolve attempt-scoped retry recovery uniformly across both external recording (`TimeEntryRecordSubmissionService`) and confirmation (`TimeEntryConfirmationSubmissionService`) endpoints in Story 6.5.
- [MEDIUM] Owner-stream replay pipeline (~230 lines) duplicated between `TimeEntryConfirmationSubmissionService` and `EventStoreMagicLinkConfirmationCapabilityStateLoader` (`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:36-39,323-580`) — keep magic-link state loader untouched in Story 6.4 (Spec Never #1) and consolidate shared owner-stream replay in Story 6.5.
- [LOW] `ProcessConfirmationAsync` omits `envelope.MessageId`, `CorrelationId`, and `CausationId` validation (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:383-427`) — align processor envelope identity checks with the attempt-scoped `messageId` model settled in Story 6.5 instead of tightening a formula slated to change next story.
- Adopt `HttpContextTimesheetsTrustedContextAccessor.ResolveActorId(user)` and injected `TimeProvider` on the untouched sibling recording route `POST /api/timesheets/external-contributions/` (`src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:30,35`) — pre-existing on the Story 6.5 recording endpoint (extends the `ResolveActorId` entry above with `DateTimeOffset.UtcNow` -> `TimeProvider` alignment).

## Deferred from Story 6.4 follow-up review (2026-11-28)

- source_spec: `tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md`
  summary: Verify telemetry privacy on the installed external confirmation route, including concrete entry IDs in HTTP spans.
  evidence: The SDK tracing filter covers a fixed set of read routes. The Story 6.4 composed fixture verifies the confirmation outcome logger.
- source_spec: `tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md`
  summary: Qualify workload confirmation through the installed gateway command, status and stream APIs.
  evidence: The composed fixture uses the enrolled receiver and the real aggregate actor through an actor-backed gateway client. Native gateway and deployed restart evidence remain open.
- source_spec: `tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-persist-workload-authenticated-external-confirmation-plan.md`
  summary: Observe available status while the shared submission helper is still waiting for an acknowledgement.
  evidence: The shared helper waits for the submit response before polling. A response that stays pending can consume the deadline, and a later request can still recover a committed event.

## Deferred from: code review of spec-6-4-persist-workload-authenticated-external-confirmation (2026-11-28)

- [HIGH] Deterministic `CreateMessageId` wedges retries after retained terminal `TimedOut`, `PublishFailed`, or `NoOp` status, including `ProcessConfirmationAsync` returning `DomainResult.NoOp()` on transient `StaleProjection`/`UnavailableSiblingAuthority` denials (`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:115,166-214`, `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:414-427`) — extends the 2026-11-27 Story 6.5 deferral with the transient actor-authority `NoOp` trigger.
- [MEDIUM] Owner-stream replay pipeline (~250 lines) duplicated from `EventStoreMagicLinkConfirmationCapabilityStateLoader` with hardcoded limits and redundant pre-submit guard call on unrecorded/wrong-contributor streams (`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:36-39,132-160,355-637`) — consolidate shared owner-stream replay and pre-authorization checks in Story 6.5 without modifying magic-link loader in Story 6.4.
- [LOW] Non-retryable preflight status read in pre-existing shared `MagicLinkDurableSubmissionService.SubmitAndReadStatusWithPreflightAsync` (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:33,608-615`) — pre-existing untouched shared helper; harden transient preflight retries alongside Story 6.5.
- [LOW] Missing envelope `MessageId`/`CorrelationId`/`CausationId` checks in `ProcessConfirmationAsync` and missing null guards on pre-existing `TimeEntryState` capability `Apply` overloads (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:383-413`, `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryState.cs:121-148`) — align with Story 6.5 attempt-scoped `messageId` and replay consolidation.
- [LOW] Sibling recording route `POST /api/timesheets/external-contributions/` still passes `DateTimeOffset.UtcNow` instead of injected `TimeProvider` (`src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:40`) — pre-existing on Story 6.5 recording route.

## Deferred from Story 6.5 review

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md`
  summary: Qualify recording retry after a change to the tenant's initial approval policy.
  evidence: The existing recording service derives the expected batch size from the current policy. Story 6.5 exercises replay with the same policy and a later clock.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md`
  summary: Qualify the compatibility rules for recording a comment before a publication policy change and retrying afterward.
  evidence: The pre-existing comparison can reject a replay when the current authority or publication version differs from the recorded one.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md`
  summary: Verify and protect transport diagnostics on the installed recording gateway.
  evidence: The SDK's workload status URL contains tenant and message identifiers. Story 6.5 qualifies the recording outcome logger and public response in a composed host. The SDK's transport diagnostics require separate live verification.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md`
  summary: Verify actor envelope compatibility for historical recordings acknowledged through Completed status.
  evidence: The existing Completed path binds the command's deterministic identity and stored event lineage. An additional envelope subject check requires evidence for historical actor and gateway identities.

## Deferred from code review of spec-6-5-bound-external-recording-readback-and-report-uncertainty (2026-11-28)

- Establish the supported restart retry window when the status store is empty. EventStore's terminal actor idempotency expires after a configurable period of 24 hours by default. Verify recovery at the boundary or document the supported window.
- Extend the installed gateway and telemetry evidence above. The composed client's synthetic domainless `Received` row and status translation do not exercise the installed gateway controllers, SDK transport, or span and log fields emitted during recovery.
- Extend the historical Completed receipt check above. Before requiring the stored event subject, qualify historical gateway identities and test a mismatched `UserId` alongside a matching command lineage.
- Give status probes a bounded share of the overall polling budget. The pre-existing lookup can use the full deadline during preflight or after stream verification, leaving no opportunity to observe a later healthy status response.

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Verify AppHost split-owner preparation and catalog admission with the Timesheets HTTP declaration assembly in the isolated Story 3.6 runtime lane.
  evidence: Configuration-only guards exit before preparation. A disposable SDK probe verified the selected split-owner artifacts before resource startup with 10 routes, 10 operations, 6 policies, and 10 receiver methods. The baseline fixture refused occupied Dapr inventory before starting any Timesheets resources, so full runtime admission remains open.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Investigate timing sensitivity in the Server's terminal-status read count test.
  evidence: On an unchanged Server test assembly, the 100 ms Rejected case observed one status read during the final broad rerun. The earlier full Server run passed all 1,052 tests, and the one focused retry passed Rejected, PublishFailed, and TimedOut.

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-wire-one-project-capture-to-ledger-workflow-plan.md`
  summary: Qualify startup and rebuild for a Story 6.8 tenant with existing Time Entry owner histories.
  evidence: A live suffix following an unrecognized legacy prefix requires an opening ledger generation built from the full history. Verify that cutover retains the earlier lineage and that the selected tenant fits the configured SDK shared rebuild candidate size. Story 6.9 owns representative volume measurements.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-wire-one-project-capture-to-ledger-workflow-plan.md`
  summary: Define retry admission after an authoritative provider refusal.
  evidence: EventStore records a zero-event result as terminal for that message ID. The host distinguishes indeterminate observation and supports replay of completed effects. Re-admission after a known refusal requires a fresh request identity until the EventStore retry contract provides a supported transition.

## Deferred from: code review of spec-6-5-bound-external-recording-readback-and-report-uncertainty (2026-11-28)

- [HIGH] Unpublished (`PublishFailed`) recordings return `202 Accepted` / `committed` after restart when status is lost (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:729`, `src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs:116`) — Published EventStore 5.6.0 lacks exact-replay Completed status repair; remove `tryRecoverCommit` once `Hexalith.Builds` pins EventStore > 5.6.0.
- [MEDIUM] Verify stored envelope `UserId` subject binding on `Completed` receipt readback (`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs:353`) — pre-existing on the `Completed`-sequence readback path; requires qualifying historical event-envelope identities first (extends existing Story 6.5 deferral).
- [LOW] Bound individual status probes within the operation budget in `SubmitAndReadStatusWithPreflightAsync` (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:669`) — pre-existing in shared `SubmitAndReadStatusWithPreflightAsync` used by both confirmation and recording (extends existing Story 6.5 deferral).

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-bound-external-recording-readback-and-report-uncertainty-plan.md`
  summary: Validate service date and billable state at the direct external recording receiver.
  evidence: An authorized direct `CommitTimeEntryRecord` dispatch can bypass the external HTTP service guard. The existing aggregate can emit a default date or an undefined billable value that the evidence projection rejects. The approved Story 6.5 scope keeps the direct receiver behavior intact.

## Deferred from: code review of spec-6-5-bound-external-recording-readback-and-report-uncertainty (2026-11-28, `973653e..2204928`)

- [HIGH] Unpublished (`PublishFailed`) recordings return `202 Accepted` / `committed` after restart when status is lost (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:729`) — carried forward; published EventStore 5.6.0 lacks exact-replay `Completed` status repair; remove `tryRecoverCommit` once `Hexalith.Builds` pins EventStore > 5.6.0.
- [MEDIUM] Post-restart recovery passes `wasPresentAtPreflight: false` (`existingCommand: false`), rejecting retained v2-comment recordings across a v2-to-v3 upgrade (`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs:165,190,405`) — extends existing cross-version comment-publication compatibility deferral; flipping `existingCommand` unconditionally on missing-status recovery would weaken fresh-commit v3 validation.
- [MEDIUM] Primary `Completed`-sequence readback omits `stored.UserId` actor verification (`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs:335-382`) — carried forward; pre-existing on the `Completed` path and requires qualifying historical gateway/actor `UserId` envelopes first.
- [MEDIUM] Unverified `StoredTimeEntryApproved` and `StoredTimeEntryApprovedCorrected` deserialization in `TimeEntryConfirmationSubmissionService` (`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs:593-596,626-627`) — introduced by Story 6.7 (`5e2cf95`) overlapping this file, not Story 6.5; track under Story 6.7 review.
- [MEDIUM] Unverified `CreateIntent` behavior for the four `CommitProjectTimeEntry*` idempotency adapters (`src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs:74-75`) — introduced by Story 6.7 (`5e2cf95`) overlapping this file, not Story 6.5; track under Story 6.7 review.
- [LOW] Status lookups in `SubmitAndReadStatusWithPreflightAsync` lack per-probe timeouts (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:669,727,735`) — carried forward; pre-existing in shared helper used by confirmation and recording.
- [LOW] Catch-all around `SubmitWorkloadCommandAsync` swallows synchronous non-retryable rejections and serialization errors, polling empty status until timeout (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:692-713`) — pre-existing in shared `SubmitAndReadStatusWithPreflightAsync` (before `973653e`); still fails closed (`403` / `indeterminate-commit`).
- [LOW] `TimesheetsRouteCatalogDeclarations.Routes`, `Operations`, and `ReceiverMethods` recompute schemas/collections on every access (`src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs:50-62`) — introduced by Stories 6.6/6.7 (`67eca81`/`5e2cf95`) overlapping this file; startup-only cost, track under Story 6.6/6.7 review.

## Deferred from: code review of spec-6-6-support-independent-and-composed-route-discovery (2026-11-28)

- [MEDIUM] AppHost split-owner declaration assembly selection (`"Hexalith.Timesheets.dll"` paired with `"Hexalith.Timesheets.Server.dll"` in `src/Hexalith.Timesheets.AppHost/Program.cs:259-260`) is unverified in normal CI/local test suites — configuration-only guards exit before `PrepareEventStoreDevelopmentOwnerAsync`, so a regression back to `"Hexalith.Timesheets.Projections.dll"` passes normal CI and fails only at AppHost startup (`ValidateSplitAdapters`); deferred to Story 3.6's isolated Dapr/Aspire runtime lane (extends existing Story 6.6 deferral without violating the single-line AppHost boundary).

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Fix `ApprovedTimeLedgerQueryHandler` rejecting gateway-populated `QueryEnvelope.EntityId` equal to `AggregateId` (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ApprovedTimeLedgerQueryHandler.cs:29` and `references/Hexalith.EventStore/src/Hexalith.EventStore/Controllers/QueriesController.cs:328-332`; the gateway defaults omitted `EntityId` to `AggregateId` while the handler rejects any non-null `EntityId` with `Forbidden`.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Harden `ApprovedTimeLedgerQueryHandler` against duplicate JSON properties, non-null `QueryEnvelope.Paging.Offset`, and conflicting payload vs. envelope paging fields (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ApprovedTimeLedgerQueryHandler.cs:38,46-49`; payload deserializes with `JsonSerializerOptions.Web`, ignores `paging.Offset`, and silently overwrites conflicting `PageSize`/`Cursor`.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Require explicit `isRestricted`/`isErased` JSON fields and `ProjectionBacked`/`Current` metadata in `ProjectWorkflowSiblingQueries.ReadPartyAsync` (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets/Runtime/ProjectWorkflow/ProjectWorkflowSiblingQueries.cs:55-62,94-106`; omitted booleans default to `false` and `Metadata == null` or `ProjectionLifecycleState.Unknown` are admitted.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Scope `ProjectWorkflowEvidencePolicy` to the configured workflow tenant and context instead of applying its `EvidencePolicy` host-wide (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets/Runtime/ProjectWorkflow/ProjectWorkflowEvidencePolicy.cs:15-18`; non-Project-workflow and non-`ProjectionRead` requests delegate directly to `new TimesheetsEvidencePolicyEvaluator(options.EvidencePolicy)` without verifying `options.IsConfigured` or `options.TenantId`.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Guard default `ServiceDate`, undefined `BillableState`, and non-Employee correction `ContributorCategory` in `ProjectTimeEntryEventStoreReceiver` before committing (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets.Server/TimeEntries/ProjectTimeEntryEventStoreReceiver.cs:94-100`; invalid values can commit owner events that `TimeEntryEvidenceProjectionHandler.ValidateEvidence` rejects and parks in the shared ledger.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Allow `ProjectTimeEntryEventStoreReceiver` to approve already-submitted Time Entries whose Activity Type is no longer active/available for new capture (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets.Server/TimeEntries/ProjectTimeEntryEventStoreReceiver.cs:111-117`; active/capture catalog checks run unconditionally for `ApproveTimeEntry` as well as capture/submission/correction.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Parse JSON bodies inside `ProjectWorkflowEndpoints` handlers after `CreateContext` and `Cache-Control: no-store` with `AllowDuplicateProperties = false` and value-object error handling (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets/Endpoints/ProjectWorkflowEndpoints.cs:22-34`; minimal-API parameter binding parses bodies before identity checks or `no-store`, accepts duplicate properties, and can return HTTP 500 on blank value-object constructor `ArgumentException`.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Clone `snapshot.Owners` before updating in `ApprovedTimeLedgerProjectionHandler.FoldCatchUpAsync` and handle `ProjectionSuffixReplayRequiredException` explicitly (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets.Projections/ApprovedTimeLedger/ApprovedTimeLedgerProjectionHandler.cs:109-118`; line 112 mutates `selected.Value.Owners` in place and `IsInvalidEvidence` does not catch `ProjectionSuffixReplayRequiredException`.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Handle unrecognized sequence-1 events preceding a sequence-2 `TimeEntryRecorded` for an absent owner in `ApprovedTimeLedgerProjectionHandler.FoldCatchUpAsync` (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets.Projections/ApprovedTimeLedger/ApprovedTimeLedgerProjectionHandler.cs:95-106`; calling `_evidence.Fold` on a single sequence-2 event when `owner is null` rejects the non-1 prefix and parks the delivery.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Fix superseded Project row handling and `CanUseForExport` certification on unscoped reads in `ProjectionBackedApprovedTimeLedgerReader`, and add direct unit tests for unapproved/Work filtering and cross-tenant lineage checks (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ProjectionBackedApprovedTimeLedgerReader.cs:49,81-100,122`; non-Project entries are skipped before checking `SupersededFromApprovedCorrection`, `CanUseForExport = true` is set even when non-Project entries are omitted, and no unit tests cover lines 49 or 81-100.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Verify `CorrelationId` on acknowledgement and status, enable transient retry handling, and add unit tests for `ProjectTimeEntryWorkflowSubmission` (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets.Server/TimeEntries/ProjectTimeEntryWorkflowSubmission.cs:63-77`; `SubmitAndReadStatusAsync` runs with default `enforceRecordingStatus = false` and status checks omit `status.CorrelationId == messageId`.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Harden `GatewayProjectWorkflowReferences` against `TenantReader` non-read/`Unknown` operations and add tests for `TenantReader`, restricted/erased/inactive/stale Party, contributor-scoped ledger reads, cross-contributor refusal, and `OriginalActorId != UserId` refusal (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets/Runtime/ProjectWorkflow/GatewayProjectWorkflowReferences.cs:31-36,54-55`, `ProjectWorkflowLedgerReader.cs:61-63`, `ProjectWorkflowEvidencePolicy.cs:20-25`, and `tests/Hexalith.Timesheets.IntegrationTests/ProjectWorkflowHostTests.cs`.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Add test coverage for `CommitProjectTimeEntry*` `CreateIntent` adapters, `StoredTimeEntryApproved`/`StoredTimeEntryApprovedCorrected` deserialization/unwrapping/replay, and null-wrapper guards in `TimeEntryState.Apply` (Story 6.7 `5e2cf95`).
  evidence: Verified across `TimesheetsRouteCatalogDeclarations.cs:74-75`, `TimeEntryConfirmationSubmissionService.cs:593-596,626-627`, `EventStoreMagicLinkConfirmationCapabilityStateLoader.cs:823-826,863-864`, `TimeEntryStoredEventNormalizer.cs:24-25`, and `TimeEntryState.cs:169-172`.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Prevent `tryRecoverCommit` from reporting committed when `SubmitWorkloadCommandAsync` returns `ResultPayloadOmissionReason.PublishFailed` with absent status (Story 6.5 `2204928`/`5af6ab2`).
  evidence: Verified at `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:700-706` and `SubmitCommandResponse.cs:19`; `canRecover` checks only `accepted.CorrelationId == messageId` without excluding `ResultPayloadOmissionReason.PublishFailed`.

## Deferred from: code review of spec-6-6-support-independent-and-composed-route-discovery (2026-11-29)

- [MEDIUM] AppHost split-owner artifact selection (`src/Hexalith.Timesheets.AppHost/Program.cs:259-260`) remains unverified, and the only recorded `PrepareEventStoreDevelopmentOwnerAsync` probe (10 routes, 10 operations, 6 policies, 10 receiver methods) predates Story 6.7's 16-route inventory (10 commands, 5 projections, 1 `query` route) — carried; when Story 3.6's isolated Dapr/Aspire lane runs, verify the current inventory, including the `query` receiver, through `ValidateSplitAdapters` and `BuildCatalog` (extends the existing Story 6.6 deferral).
- [MEDIUM] `CreateIntent` is never exercised for the four `CommitProjectTimeEntry*` idempotency adapters (`src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs:74-75`) — carried; introduced by Story 6.7 (`5e2cf95`), not Story 6.6; track under the existing Story 6.7 test-coverage deferral.

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Align `POST /{timeEntryId}/confirm` in `ExternalContributionEndpoints` with `POST /` so identity resolution, media-type checks, and `AllowDuplicateProperties = false` run before JSON body binding (Story 6.5 `5af6ab2`).
  evidence: Verified at `src/Hexalith.Timesheets/Endpoints/ExternalContributionEndpoints.cs:87-100`; `POST /{timeEntryId}/confirm` still binds `JsonElement? body` via minimal-API parameter binding before identity checks and retains `.Accepts<ConfirmExternalTimeEntry>("application/json")`, allowing duplicate top-level JSON keys to collapse before `StrictBodyJsonOptions` runs and synthetic-415 routing before identity checks.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-support-independent-and-composed-route-discovery-plan.md`
  summary: Guard null element inside single-element `request.Events` in `ApprovedTimeLedgerProjectionHandler.FoldCatchUpAsync` so malformed null entries park instead of escaping `IsInvalidEvidence` with `NullReferenceException` (Story 6.7 `5e2cf95`).
  evidence: Verified at `src/Hexalith.Timesheets.Projections/ApprovedTimeLedger/ApprovedTimeLedgerProjectionHandler.cs:73-74`; `request.Events is not [var single]` matches `[null]`, throwing `NullReferenceException` on `single.SequenceNumber`, which `IsInvalidEvidence` does not catch.

## Deferred from: code review of spec-6-6-support-independent-and-composed-route-discovery (2026-11-29, third pass)

- [MEDIUM] `CreateIntent` is still never exercised for the four `CommitProjectTimeEntry*` idempotency adapters (`src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs:74-75`); dropping `Actor` or `Tenant` from their intent would pass every test — carried; introduced by Story 6.7 (`5e2cf95`), which is in `review` and owns the existing test-coverage deferral.

## Deferred from: code review of spec-6-7-wire-one-project-capture-to-ledger-workflow (2026-11-29)

- [MEDIUM] Shared durable submission swallows non-retryable gateway submit refusals (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs:708-713`). A 4xx from `SubmitWorkloadCommandAsync` is treated as an unknown commit outcome. Polling then ends at the deadline with no status, so the Project workflow returns 503 with `Retry-After` on every same-key retry — deferred: pre-existing behaviour of the shared magic-link submission service; changing it affects every durable submission flow.
- [MEDIUM, unverified] Party and Project gateway results are filtered with a deny-list of lifecycle states (`src/Hexalith.Timesheets/Runtime/ProjectWorkflow/ProjectWorkflowSiblingQueries.cs:94-106`). `ReadAsync` admits `null` metadata and `Unknown` lifecycle, while the Tenants membership query requires `ProjectionBacked` + `Current` — deferred: settle by capturing the provenance and lifecycle metadata that the real Parties `party-detail` and Projects `get-project` gateway responses carry (Party payload freshness is already required).
- [MEDIUM, unverified] Sibling query fan-out inside the Project receiver's actor turn has no latency measurement (`src/Hexalith.Timesheets.Server/TimeEntries/ProjectTimeEntryEventStoreReceiver.cs:74-117`). Each command makes about seven sibling gateway calls, each with a 5-second timeout, plus a catalog read and two ledger readiness reads, and nothing is cached — deferred: settle by measuring receiver latency against EventStore's actor and command timeout in Story 6.8 qualification.

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-wire-one-project-capture-to-ledger-workflow-plan.md`
  summary: Qualify ledger freshness and recovery after an owner event commits but its publication never reaches the tenant ledger journal.
  evidence: A terminal publication failure can leave the selected prior generation readable until authoritative rebuild. Story 6.8 owns deployed delivery continuity and rebuild evidence.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-wire-one-project-capture-to-ledger-workflow-plan.md`
  summary: Return a controlled HTTP response for an unsupported JSON charset on external recording requests.
  evidence: A disposable ASP.NET probe reproduced HTTP 500 with the prior framework binder and the existing manual binder. External recording media handling belongs to Story 6.5.

## Deferred from: code review of spec-6-7-wire-one-project-capture-to-ledger-workflow (2026-11-29, second pass)

- [MEDIUM] `ApprovedTimeLedgerQueryHandler.ExecuteAsync` (`src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ApprovedTimeLedgerQueryHandler.cs:55-57`) returns `QueryResult.FromPayload(...)` with `projectionType: null` and `metadata: null`, omitting SDK provenance (`ProjectionBacked`), lifecycle (`Current`), and `QueryPagingMetadata` headers for gateway callers — deferred: pre-existing from `5e2cf95`; surfacing EventStore `QueryResponseMetadata` requires plumbing `SharedProjectionReadResult` metadata through `ApprovedTimeLedgerQueryService` / `ApprovedTimeLedgerQueryResult` (clients currently read `ApprovedTimeLedgerReadModel.NextCursor` and `ProjectionFreshness` from the payload).

## Deferred from: code review of spec-6-7-wire-one-project-capture-to-ledger-workflow (2026-12-01, src/ chunk)

- [MEDIUM] No host assertion that `Timesheets:LiveDaprFixture:Enabled` and `Timesheets:ProjectWorkflow:Enabled` together keep the Project workflow access guard (`src/Hexalith.Timesheets/Program.cs:49-51`) — deferred: production Platform binding forces LiveDaprFixture false, and current test hosts never enable both flags.
- [MEDIUM] `FoldCatchUpAsync` returns `[]` when the first owner event `Decode`s to null, so a later recognized suffix parks and omits the owner (`src/Hexalith.Timesheets.Projections/ApprovedTimeLedger/ApprovedTimeLedgerProjectionHandler.cs:97-106`) — deferred: pre-existing live-cutover/legacy-prefix gap already owned by Story 6.8.
- [MEDIUM, unverified] `ReadProjectAsync` does not require `ProjectionBacked` + `Current` metadata the way Party and Tenant membership reads do (`src/Hexalith.Timesheets/Runtime/ProjectWorkflow/ProjectWorkflowSiblingQueries.cs:92-116`) — deferred: carried; settle from production-equivalent Projects `get-project` provenance (existing 2026-11-29 maybe-false).

## Deferred from: Story 6.7 follow-up implementation review (2026-11-29)

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-wire-one-project-capture-to-ledger-workflow-plan.md`
  summary: Qualify individual evidence size and aggregate tenant volume against the deployed ledger mutation limit in Story 6.8.
  evidence: Existing owner contracts allow nonblank approval decision IDs without a length bound. Encoded ledger evidence shares one 256 KiB mutation slot, including on rebuild.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-wire-one-project-capture-to-ledger-workflow-plan.md`
  summary: Measure composed ledger page latency and sibling authority calls at representative volume in Story 6.8.
  evidence: The query service evaluates the current and historical authorization scopes for every row, including distinct lineage scopes. The local host journey uses controlled sibling responses.
- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-wire-one-project-capture-to-ledger-workflow-plan.md`
  summary: Qualify EventStore catalog target selection and automatic owner-event delivery to the ledger in Story 6.8.
  evidence: The local workflow passes actor events explicitly to the mapped SDK projection route. The deployed gateway and publication path need end-to-end proof.

- source_spec: `_bmad-output/implementation-artifacts/spec-project-workflow-sdk-qualification.md`
  summary: Establish deployed `/process` admission and stateful second-tenant refusal evidence under the release catalog.
  evidence: A blanket opaque denial can occur before the receiver. The CLI supplies no retained owner state to its SDK mutation probes. The composed tests exercise the receiver with retained owner state and compare owner events. The deployed release owner still needs receiver admission and EventStore persistence evidence.
- source_spec: `_bmad-output/implementation-artifacts/spec-project-workflow-sdk-qualification.md`
  summary: Retain authoritative EventStore generation promotion evidence for deployed hook-driven rebuilds.
  evidence: The ledger snapshot ID includes the generation, selected ETag, and ledger position. Ordinary delivery can change the ID. The release owner pairs hook results with the EventStore promotion receipt.

- source_spec: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-reduce-repeated-ledger-folds-while-preserving-evidence-plan.md`
  summary: Qualify the supplied-history ledger fold at the reporting owner's representative tenant volume and budgets.
  evidence: The opt-in lane measures the approved 60/240/960-entry comparison. Representative qualification needs the owner's entry count and median elapsed-time and calling-thread allocation limits before it can enforce a performance gate.

Resolution 2026-12-07 for the immediately preceding Story 6.9 follow-up: **done for the supplied-history fold**. The reporting owner approved the 960-entry fixture and both 50-row page limits. The paired run passed at 3.2278 ms and 3,236,544 bytes, with golden row, lineage, and CSV parity on both builds. Production-reader and deployed performance remain separate. [Qualification evidence](../../docs/performance-evidence.md#representative-workload-and-budgets)

## Epic 6 deferred work dispositions (2026-11-29)

These entries assign IDs to the November 28–29 review findings below their Epic 6 parent. Carried findings share the same entry. Status reflects the verified scope of each finding.

### DW-195: Recover workload confirmation after a retained terminal outcome

origin: Story 6.4 code reviews, 2026-11-27 and 2026-11-28
location: src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs
severity: high
reason: EventStore retains terminal outcomes for the deterministic command identity, including zero-event decisions made when required authority was temporarily unavailable.
status: done 2026-12-25

resolution: [Story 3.12 local acceptance](tickets/epic-external-contributor-confirmation/tickets/story-retry-confirmation-after-a-retained-terminal-decision-plan.md#local-acceptance-decision) verified the [published workload retry contract and matching source](#confirmation-retry-verification-on-2026-12-25). The retained predecessor has no event. A single authorized successor can confirm the same intent after temporary authority loss. Ambiguous legacy no-ops, definitive denials and stale proof stay closed.

### DW-196: Preserve publication failure after external recording status loss

origin: Story 6.5 code reviews, 2026-11-28
location: src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs
severity: high
reason: An exact stored batch proves persistence. After status loss its presence does not distinguish published recording from retained PublishFailed.
status: done 2026-12-20

resolution: [3.11 local acceptance](tickets/epic-external-contributor-confirmation/tickets/bug-recording-succeeds-without-verified-publication-plan.md#local-acceptance-decision) requires matching Completed plus exact evidence. The gateway follow-up below tracks the newer scoped fallback separately.

### DW-197: Share authoritative Time Entry owner replay

origin: Story 6.4 code reviews, 2026-11-27 and 2026-11-28
location: src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryConfirmationSubmissionService.cs
severity: medium
reason: Confirmation and capability loading duplicated stream validation, event decoding, and owner folding.
status: done 2026-11-29

resolution: Commit 65d72b2190ada6e91dea6231ef0fb78cc1aca889 shares the replay and preserves each caller's evidence policy and deadline. The focused confirmation and capability loader suites passed 250 cases.

### DW-198: Recover retained v2 external recording comments after status loss

origin: Story 6.5 code review, 2026-11-28
location: src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs
severity: medium
reason: Missing-status recovery treated the command as new, which required a current publication version.
status: done 2026-12-24

resolution: [3.13 local acceptance](tickets/epic-external-contributor-confirmation/tickets/bug-restart-rejects-retained-v2-recording-comments-plan.md#local-acceptance-decision) covers both approval states. Recovery verifies the original actor-bound batch before dispatch and after completion. Conflicting history or permanently missing status remains indeterminate.

### DW-199: Verify historical actor identity on Completed external recording receipts

origin: Story 6.5 code reviews, 2026-11-28
location: src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs
severity: medium
reason: The Completed path binds the deterministic command identity and stored lineage. An additional stored UserId requirement needs the supported historical envelope identities.
status: open

disposition: Blocked on historical workload gateway and actor evidence. The current fixtures do not qualify deployed historical subject values.

2026-12-25 triage. The [sequenced completion path](../../src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs#L184) checks the batch and lineage. The [owner scan](../../src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryRecordSubmissionService.cs#L297) also checks the stored `UserId`. For each supported gateway version, request a sanitized account of how the authenticated subject, intended Party and stored actor relate. Compare Draft and auto-submitted batches with matching, absent or conflicting subjects on each event, holding lineage fixed. Keep current checks until the owner certifies which historical forms are valid.

### DW-200: Exercise stored approval wrappers and Project command adapter evidence

origin: Story 6.6 and 6.7 code reviews, 2026-11-28 and 2026-11-29
location: src/Hexalith.Timesheets.Server/TimeEntries/TimeEntryState.cs
severity: medium
reason: The review identified missing tests around Project intent adapters and stored approval wrapper decoding, replay and null input.
status: done 2026-11-29

resolution: Commit 2b87d3f68c6c8e11c7a8d3284559f09bc23c3f11 adds null guards and covers stored approval and correction in both owner-stream consumers. Eighteen focused Server cases and two existing projection cases passed. The carried adapter-only finding was already resolved by eb37be2f13490469b5e72dedaeeab029459192f8. The existing exact intent test passed.

### DW-201: Verify split-owner AppHost admission for the current catalog

origin: Story 6.6 code reviews, 2026-11-28 and 2026-11-29
location: src/Hexalith.Timesheets.AppHost/Program.cs
severity: medium
reason: The disposable split-owner probe predates the 16-route Story 6.7 inventory and the current isolated runtime lane must validate the complete catalog.
status: done 2026-12-26

disposition: Blocked at idle preflight on 2026-12-25. The earlier [catalog tests](../../tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs) passed all 17 cases in Debug/source and Release/package with EventStore 7.6.0. The [fresh Debug/source check](../implementation-artifacts/evidence/6-6/20261225-dw-201-split-owner-admission/README.md) passed the same 17 cases, the AppHost configuration guards and seven runner tests. SDK preparation matched 12 Server adapters and all 18 operations and receiver methods, including both period commands, the approved-time ledger query and five projections.

With Aspire CLI 17.0.1, the following commands each exited 1 with `An AppHost is already running; no AppHost started`. Both [run records](../implementation-artifacts/evidence/6-6/20261225-dw-201-split-owner-admission/verification.json) show zero Dapr applications and one AppHost. Neither attempt created infrastructure or tried to start the fixture. Both finalizers completed. No existing host was stopped.

- `python3 scripts/run_isolated_magic_link_dapr.py --security-smoke --log-directory "$logs/security-smoke"`
- `python3 scripts/run_isolated_magic_link_dapr.py --route-catalog --log-directory "$logs/route-catalog"`

The [02:43 UTC retry](../implementation-artifacts/evidence/6-6/20261225T024354Z-dw-201-idle-preflight/dw-201-result.md) stopped at different guards. The security smoke found eight Dapr applications. The separate catalog run found no Dapr applications and one other AppHost. Both exited 1 before startup. The SDK again prepared all 18 routes offline. Check the pinned Dapr 1.18.7 runtime before retrying. The default 1.19.3 binary failed the original profile's offline prerequisite check.

The [13:22 UTC retry](../implementation-artifacts/evidence/6-6/20261225T132223Z-dw-201-pinned-transport/README.md) used private Aspire CLI 17.0.1, Dapr runtime 1.18.7 and Dapr CLI 1.18.2 on the current AppHost SDK 17.0.2 graph. The original transport prerequisites passed offline. The SDK prepared all 18 routes. Security smoke completed its finalizer before route catalog ran. Each command above exited 1 after finding zero Dapr applications and one other AppHost. Neither started resources or stopped a host. Both finalizers reported zero containers removed.

The [earlier ownership check](../implementation-artifacts/evidence/6-6/20261225T132223Z-dw-201-pinned-transport/README.md#separate-security-smoke-prerequisite) required two absent NuGet packages. The [CLI bundle fix and 15:13 UTC retry](../implementation-artifacts/evidence/6-6/20261225T151350Z-dw-201-bundle-ownership/README.md) verified the SDK-selected DCP and dashboard files for CLI 17.0.1 and 17.0.2 with simulated processes. All 277 runner tests passed. Both commands above used CLI 17.0.1 and exited 1 at the existing AppHost guard. Both finalizers completed without starting or stopping resources. Live process and listener ownership remain unverified.

Story 6.11 (PR #6, merged as `78b5ef7`, with review patches in `f7ad804`) subsequently updated the `QueryApprovedTimeLedger` catalog declaration to `QueryKind=projection` and `ProjectionType=approved-time-ledger`.

The [2026-12-26 idle-infrastructure run](../implementation-artifacts/evidence/6-6/20261226T142433Z-dw-201-idle-admission/README.md) repeated Debug/source restore and `-warnaserror` build (0 warnings, 0 errors), 67 AppHost guards, 17 focused `RouteCatalog` cases, 277 runner tests, and disposable split-owner preparation on base `ab1084f` with EventStore `da3f8ac97`. The prepared owner matched both local Debug assembly hashes, all 12 command IDs, all 18 route IDs, 18 receiver methods, all 18 prior operation digests, and Story 6.11's updated `QueryApprovedTimeLedger` declaration (`QueryKind=projection`, `ProjectionType=approved-time-ledger`, `RequiresDelegatedContext=true`, declaration digest `cbe1debbfbb0fafa7cfd5ddad69ff365ce9ff52e29d0d3134da61ac32b988f8b`).

After diagnosing and fixing an EventStore 7.6.0 `GlobalAdministratorHelper` 403 refusal in `scripts/run_isolated_magic_link_dapr.py` (`activate_fixture_writer_protocol` now emits native boolean `"global_admin": true` without a `"role"` alias, verified by `scripts/test_isolated_magic_link_dapr.py`), both isolated modes ran serially on idle infrastructure with Aspire CLI 17.0.2 (and pinned Dapr 1.18.2 / 1.18.7 plus `TMPDIR=/var/tmp` outside `/tmp/.git` for `--route-catalog`):

- `--security-smoke` (`run-ou0rtog6`, exit 1): passed idle preflight (`admitted: true`), then refused safely before build or startup during `redis_database` DB0 observation because shared `dapr_redis` DB0 held 96,297 keys and 145,531,128 bytes (~138.79 MiB), exceeding the runner's local preservation safety bounds (1,024 keys / 33,554,432 bytes). Cleanup completed with 0 containers removed. Live CLI-bundle process/listener ownership, generated Keycloak credential handoff, and shared Redis/scheduler preservation remain **unverified**.
- `--route-catalog` (`run-7bd3n3bd`, exit 1): passed idle preflight (`admitted: true`) and verified live split-owner AppHost admission, SDK binding (`sdk_binding_verified: true`, digest `572900cf...`), and both EventStore (12 admission policies, 18 declarations/operations, 36 technical actions) and Timesheets (18 declarations/targets/operations, matching Debug/source executable owner digests) serving at schema v3, generation 1, epoch 1 (`root_digest` `8f956791...`) before and after the journey attempt. Owned Dapr 1.18.7 mTLS transport, HTTP 200 writer protocol activation, gateway readiness (`aggregate_actor_registered: true`), identical `source-before`/`source-after`, and complete owned cleanup (`complete: true`, 1 Redis container removed, 18 recorded processes gone, owned transport processes exited and temporary trust removed) all passed. The live journey `MagicLinkLiveDaprTests` failed 1/1 at `POST /admin/operational-index-metadata` (opaque HTTP 503 empty body; static inspection of `DomainRouteCatalogGuard` and `scripts/local_aspire_magic_link_journey.py` confirms missing schema v3 `eventstore:surface == "service"` and `X-Hexalith-Route-Catalog-*` peer-binding headers; unattributed `--tail 100` `timesheets` 403 log scan categories `workload_credential_denied` and `workload_operation_not_granted` are recorded separately). Because the journey exited before `aspire resource eventstore restart`, **gateway replacement (`identity_replaced: false`), post-restart catalog continuity, and the persisted magic-link journey remain unverified**.

The [2026-12-26 isolated `--route-catalog` pass](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/README.md) confirmed that EventStore 7.6.0 (`da3f8ac97`) already supports `"eventstore:surface": "service"` and `X-Hexalith-Route-Catalog-{Root,Epoch,Binding}` peer binding without an upstream SDK change or production host/guard edits. Three Development-only local fixture updates were implemented and unit-tested without modifying `src/Hexalith.Timesheets`, `Server`, `Projections`, `ReadModels`, `ServiceDefaults`, or `references/Hexalith.EventStore`:

1. Wired `"eventstore:surface": "service"` and validated run-private `committed_catalog_peer_headers()` (applied only on `/v1.0/invoke/` calls, and re-verified on the restarted `Hexalith.EventStore` process) in `scripts/local_aspire_magic_link_journey.py` with 4 new unit tests in `scripts/test_isolated_magic_link_dapr.py`.
2. With explicit human approval after intermediate run `run-moldnxvh` cleared metadata/catalog/non-fixture checks and hit EventStore 7.6.0's Dapr 1.18 trie refusal (`RouteCatalogDaprGrant.Allows`) on single-wildcard `api/v1/commands/status/workload/*` for two-segment `/{tenant}/{messageId}` lookups, updated the closed Development-only `--route-catalog` fixture policy to `api/v1/commands/status/workload/**` in `src/Hexalith.Timesheets.AppHost/Program.cs` (`ValidatePrivateCatalogInput`), `scripts/run_isolated_magic_link_dapr.py`, and `scripts/CatalogBindingVerifier.cs` (with a single-wildcard refusal test in `scripts/test_isolated_magic_link_dapr.py`).
3. Added a bounded 10s (`200ms` poll) sidecar-drain retry loop inside Debug/source-only `src/Hexalith.Timesheets.AppHost/IsolatedCatalogTransport.cs` (`DisposeAsync`) after `run-3to44cy9` and `run-c5htqrf4` passed `MagicLinkLiveDaprTests` 1/1 and gateway replacement but hit EventStore's `DevelopmentRouteCatalogTransport.DisposeAsync()` zero-wait sidecar check `107–137ms` after DCP signaled `daprd` asynchronously (retaining fail-closed refusal if any sidecar remains running past 10s).

On the rebuilt Debug/source graph (0 warnings/errors, 67/67 AppHost guards, 95/95 `ArchitectureTests`, 17/17 focused `RouteCatalog` cases, 281/281 runner tests), both isolated modes ran serially on idle infrastructure with Aspire CLI 17.0.2 (aligned `AspireCliBundlePath`, `TMPDIR=/var/tmp`, and pinned Dapr 1.18.2 / 1.18.7 for `--route-catalog`):

- `--route-catalog` (`run-dindwddu`, **exit 0**): passed live split-owner admission, SDK binding (`sdk_binding_verified: true`, digest `5948f169...`), owned Dapr 1.18.7 mTLS transport, HTTP 200 writer protocol activation, gateway readiness (`aggregate_actor_registered: true`), the full persisted `MagicLinkLiveDaprTests` journey (**1/1 passed in `46.210s`**), gateway replacement (`aspire resource eventstore restart` -> `identity_replaced: true`, `same_dcp_parent: true`, `old_identity_exited: true`), matching pre- and post-restart serving readbacks at schema v3 / generation 1 / epoch 1 (`root_digest` `8f956791...`, 12 EventStore admission policies, 36 technical actions, 18 Timesheets declarations/targets/operations), identical `source-before`/`source-after`, and complete owned cleanup (`complete: true`, 1 Redis container removed, all 19 recorded processes gone, zero remaining bound resources, owned transport processes exited and temporary trust removed).
- `--security-smoke` (`run-wrnxibzv`, exit 1): passed idle preflight (`admitted: true`), then refused safely before build or startup during `redis_database` DB0 observation because shared `dapr_redis` DB0 held 97,426 keys and 147,406,536 bytes (~140.58 MiB; DB13=0, DB14=0), exceeding the runner's local preservation safety bounds (1,024 keys / 33,554,432 bytes). Cleanup completed (`complete: true`, 0 containers removed). Live CLI-bundle process/listener ownership, generated Keycloak credential handoff, and shared Redis/scheduler preservation remain **unverified**.

Close DW-201 once `--security-smoke` completes on a shared Redis/scheduler within the safety bounds and proves live CLI-bundle ownership, Keycloak credential handoff, and shared-service preservation (the `--route-catalog` persisted journey, gateway replacement, pre/post-restart serving readbacks, and owned cleanup criterion is satisfied by `run-dindwddu`).

**Resolution (2026-12-26, local):** The [2026-12-26 isolated `--security-smoke` pass](../implementation-artifacts/evidence/6-6/20261226T181030Z-dw-201-security-smoke-pass/README.md) satisfied the remaining DW-201 criterion after human-approved pruning of stale test-run keys and 4 oversized pubsub streams in shared `dapr_redis` DB0 (`97,426` → `195` keys, `140.58 MiB` → `1.12 MiB`, preserving the remaining `195` DB0 dev keys and `4` DB1 keys). Diagnostic run `run-j1_dmxib` (exit 17) proved EventStore 7.6.0's unconditional `RouteCatalogReadinessCheck` fails non-catalog `eventstore`/`timesheets` `/ready` (`503`) while Keycloak `26.8` reached healthy (`17.9s`), writer bootstrap returned `200`, and shared preservation passed (`matches: true`). With explicit human approval (Option 1), scoped `--security-smoke` in `scripts/run_isolated_magic_link_dapr.py` and `scripts/test_isolated_magic_link_dapr.py` (leaving `src/Hexalith.Timesheets.AppHost/Program.cs` and all production hosts/guards untouched) to verify Keycloak readiness, live Aspire `17.0.2` CLI-bundle ownership, dashboard socket `/health` before and after checks (`observation_stage: "after_security_smoke_before_cleanup"`), generated credential/claim handoff, source immutability, cleanup, and shared preservation without waiting on non-catalog `/ready` or re-running `MagicLinkLiveDaprTests` (already proven by `run-dindwddu`). After diagnostic run `run-4otrxsn3` (exit 1) passed live CLI-bundle ownership, initial dashboard `/health`, cleanup, and shared preservation and identified Aspire `17.0.2`'s Keycloak HTTPS dev cert in `$HOME/.aspnet/dev-certs/trust`, final run `run-6qrl6zij` (**exit 0**, with `SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/usr/lib/ssl/certs"` preserving `CERT_REQUIRED` + `check_hostname=True`) verified live Aspire `17.0.2` CLI-bundle DCP (`2999288`)/controller (`2999325`)/dashboard (`2999523`, 13 DCP processes, 0 exited workers), dashboard HTTPS `/health` `200` with unchanged kernel socket ownership (`same_observed_listener_identity: true`), Keycloak `26.8` loopback-only HTTPS (`8180`→`8443`, `24.0s`) generated credential and realm-claim handoff (`realm: "hexalith"`, `audience: "hexalith-eventstore"`, tenant/domain/permission claims match), byte-identical `source-before`/`source-after` (`aa786ef6...`), complete owned cleanup (`containers_removed: 3`, Keycloak removed, `21/21` recorded processes gone), and shared `dapr_redis` + `dapr_scheduler` preservation (`matches: true`, DB0 `195/195`, DB13 `0/0`, DB14 `0/0`, scheduler `3,141/3,141` rev `4036938`). Fresh offline checks passed (`0` build warnings/errors, 67/67 AppHost guards, 95/95 `ArchitectureTests`, 17/17 focused `RouteCatalog` cases, 281/281 runner tests). **DW-201 is done locally.** Keep the Platform 4.14 staging and deployment hold, blocked in-progress Stories 3.6, 3.7, and 6.8, independent gates, and launch **FAIL**.

### DW-202: Stop status polling on definitive gateway submit refusals

origin: Story 6.5 and Story 6.7 code reviews, 2026-11-28 and 2026-11-29
location: src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs
severity: medium
reason: Definitive submit refusals were treated as unknown commit results and polled until timeout.
status: done 2026-11-29

resolution: Commit 0438efd3307e4300f045b0b8426ace9690b09bce preserves same-identity observation for transport ambiguity and maps definitive refusals to the existing opaque outcomes. All 280 affected Server cases and the focused composed Project route case passed. Review follow-up a3006b9b953cf7a6e6760bda0d43019f564b8078 covers HTTP 405 and confirms the external confirmation refusal outcome.

### DW-203: Qualify deployed Party and Project query provenance

origin: Story 6.7 code review, 2026-11-29
location: src/Hexalith.Timesheets/Runtime/ProjectWorkflow/ProjectWorkflowSiblingQueries.cs
severity: medium
reason: The review calls for authoritative metadata evidence from deployed Party detail and Project detail responses.
status: open

disposition: Blocked on production-equivalent gateway evidence. DW-206 verifies and requires the Party metadata supported by the pinned contract. The pinned Projects singleton handler returns its evidence in the payload with no authoritative SDK lifecycle metadata.

### DW-204: Measure Project receiver authority latency

origin: Story 6.7 code review, 2026-11-29
location: src/Hexalith.Timesheets.Server/TimeEntries/ProjectTimeEntryEventStoreReceiver.cs
severity: medium
reason: Story 6.8 owns end-to-end measurement of sibling lookups and ledger readiness against EventStore actor and command budgets.
status: open

disposition: Blocked on the production-equivalent providers and a measurable deployed actor budget.

### DW-205: Carry approved ledger lifecycle and paging through the SDK gateway

origin: Story 6.7 second-pass code review, 2026-11-29
location: src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ApprovedTimeLedgerQueryHandler.cs
severity: medium
reason: The SDK result omits projection provenance, lifecycle and paging metadata.
status: done 2026-12-25

resolution: [Story 6.11 local acceptance](tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-return-ledger-freshness-and-paging-to-authorized-sdk-callers-result.md#local-acceptance-decision) closed DW-205 locally on 2026-12-25 via PR #6 (implementation `da7c305`, merged as `78b5ef7`) and standalone code review patches landed on `main` (`f7ad804`) with zero deferred findings.

- [TimesheetsRouteCatalogDeclarations](../../src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs) declares `QueryApprovedTimeLedger` as `QueryKind=projection` and `ProjectionType=approved-time-ledger` on the existing delegated route while preserving all 18 route identities and keeping public ingress closed.
- [ProjectionBackedApprovedTimeLedgerReader](../../src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ProjectionBackedApprovedTimeLedgerReader.cs) and [ApprovedTimeLedgerQueryHandler](../../src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ApprovedTimeLedgerQueryHandler.cs) share page-size limits and `QueryPolicyLimits.MaxCursorLength` validation, attach `QueryResponseMetadata` (`ProjectionBacked`, `Current`, `ProjectionVersion = ExportSnapshotId`) and `QueryPagingMetadata` only for disclosed fresh pages with snapshot evidence, omit HTTP cache validators (`ETag`/304), re-evaluate caller scope and comment publication policy per read, and return opaque refusals on failure.
- Both Debug/source and Release/package builds passed with zero warnings and errors. All six Debug suites passed 4,179 tests (8 existing infrastructure and performance skips), alongside 67 AppHost configuration checks, six package validations, seven package consumers, composed catalog and signed Project workflow integration tests, post-review human/SDK cursor-length parity tests, and nine independent EventStore controller and catalog checks against EventStore 7.6.0 (`QueriesController` untagged read and mismatched projection refusal).
- Local evidence only. Repeat [DW-201](#dw-201-verify-split-owner-apphost-admission-for-the-current-catalog) split-owner preparation after the updated `QueryApprovedTimeLedger` catalog declaration. Keep live AppHost admission, Platform 4.14 staging hold, blocked in-progress Stories 3.6, 3.7 and 6.8, in-progress Epic 5 and launch **FAIL** unchanged.

### DW-206: Require current projection-backed Party detail for Project authority

origin: Story 6.6 code review of Story 6.7 behavior, 2026-11-28
location: src/Hexalith.Timesheets/Runtime/ProjectWorkflow/ProjectWorkflowSiblingQueries.cs
severity: medium
reason: The reader already required explicit restriction and erasure flags but accepted evidence without confirmed SDK provenance and lifecycle.
status: done 2026-11-29

resolution: Commit cc7919204d4e7003d09bcda30d899cabbf3b9440 requires ProjectionBacked and Current and follows the pinned Parties v4.0.2 response contract. Thirty-nine composed cases passed, including six new metadata refusal cases and the successful Project journey.

### DW-207: Honor explicit PublishFailed result omission on recording submissions

origin: Story 6.6 code review of Story 6.5 behavior, 2026-11-28
location: src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs
severity: medium
reason: An acknowledgement can report a publication failure even when command status is unavailable.
status: done 2026-12-19

resolution: Commit 97c1fabb02cf2b1d72c61999cc153bf071d226c1 (PR #3, merged as 3fe8ab53158b183a9b5152209c071e6fcbc5c948) honors explicit `ResultPayloadOmissionReason.PublishFailed` on external recording submissions by withholding success immediately (opaque HTTP 403 and one `indeterminate-commit` log) and restricts missing-status owner recovery to omitted or `InFlight` omission reasons. All 175 recording Server cases, 52 composed recording Integration cases, the full six-suite local run, and compiled AppHost guards passed. DW-196 and DW-198 remain open separately.

### DW-208: Reject ambiguous paging input on the SDK ledger query

origin: Story 6.6 code review of Story 6.7 behavior, 2026-11-28
location: src/Hexalith.Timesheets.Server/ApprovedTimeLedger/ApprovedTimeLedgerQueryHandler.cs
severity: medium
reason: Duplicate JSON, explicit offset zero, and conflicting paging inputs were accepted.
status: done 2026-11-29

resolution: Commit c4c9223c473d8a5d95493519834257b48afb261c rejects duplicates, explicit offsets and conflicting concrete paging values. The composed SDK query lifecycle passed with payload-only, envelope-only and matching dual continuations.

### DW-209: Reject duplicate JSON in the human Project workflow

origin: Story 6.6 code review of Story 6.7 behavior, 2026-11-28
location: src/Hexalith.Timesheets/Endpoints/ProjectWorkflowEndpoints.cs
severity: medium
reason: The existing handler resolved identity and set no-store before deserialization and handled constructor exceptions. It still accepted duplicate JSON properties.
status: done 2026-11-29

resolution: Commit 2485ed32b6e18700d041ac006fbb294c50475ce0 validates JSON after identity resolution and preserves required-body discovery on all five routes. Thirteen initial focused integration cases passed. Review follow-up e8df102311cfa7ee9881190ace622994a7d80ef2 retains the application/json media declaration for all five routes.

### DW-210: Validate external recording values at the direct receiver

origin: Story 6.5 review, 2026-11-28
location: src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs
severity: medium
reason: Direct dispatch could bypass the HTTP service's checks for a default service date and undefined billable state.
status: done 2026-11-29

resolution: Commit 8c7a7c4401ff87b0b8b3581db584d7ac9ceae9b5 adds the direct receiver checks. All 91 processor tests passed, including the five new invalid and valid value cases.

### Already resolved before this batch

- Gateway ledger EntityId matching, enrolled workflow evidence-policy scope, and null catch-up entries were addressed in eb37be2f13490469b5e72dedaeeab029459192f8.
- Historical approval can proceed after Activity Type deactivation in e5823f7b41a84c49c8e9026cc180b4f539231fd0. The receiver also validates service dates, billable state and supported correction contributor categories.
- The Project adapter intent check was already present. DW-200 records the remaining stored-wrapper work separately from that carried check.

### DW-211: Preserve authoritative HTTP status on EventStore submit exceptions

origin: Epic 6 deferred batch edge-case review, 2026-11-29
location: references/Hexalith.EventStore/src/Hexalith.EventStore.Client/Gateway/EventStoreGatewayClient.cs
severity: medium
reason: The pinned gateway client uses ProblemDetails status in place of the wire status. A conflicting 4xx body on a 5xx transport response can obscure the distinction between a definitive refusal and an unknown submission.
status: open

disposition: The SDK exception does not expose both values. Qualify conflicts and require wire status at the platform boundary before applying an independent check in Timesheets.

2026-12-25 EventStore handoff. The [gateway client](../../references/Hexalith.EventStore/src/Hexalith.EventStore.Client/Gateway/EventStoreGatewayClient.cs#L958) replaces the HTTP status with a numeric ProblemDetails status. Exercise the real client against controlled responses in both directions (HTTP 503 with body 403 and HTTP 403 with body 503), plus matching, absent and malformed bodies. Preserve wire status and retry hints. Once the corrected SDK is available, check [Timesheets submission handling](../../src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs#L561) for prompt definitive refusal without retry hints, bounded observation on uncertainty and unchanged opaque responses. Keep transport parsing in EventStore.

### DW-212: Qualify completeness and metadata of proposed capability owner replay

origin: Epic 6 deferred batch code review, 2026-11-29
location: src/Hexalith.Timesheets.Server/MagicLinks/EventStoreMagicLinkConfirmationCapabilityStateLoader.cs
severity: medium
reason: A proposed entry treats MissingStream as absence even after an earlier page established a stream. Historical duplicate equality also omits global position and payload version.
status: done 2026-12-24

resolution: [3.14 local acceptance](tickets/epic-external-contributor-confirmation/tickets/bug-magic-link-replay-accepts-inconsistent-history-plan.md#local-acceptance-decision) covers interrupted reads, conflicting duplicates, legacy version compatibility, cancellation and opaque refusals on all four routes.

### DW-213: Validate direct recording submission timestamps

origin: Epic 6 deferred batch code review, 2026-11-29
location: src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs
severity: medium
reason: The recording receiver rejects non-UTC timestamps but accepts the default value, which automatic submission can persist. The HTTP recording service rejects default timestamps and projection validation requires a nondefault timestamp on a submitted event.
status: done 2026-12-19

resolution: Commit 54a21103ec9e2b0f6782434e4f2e07ac32f31145 rejects `default` `SubmittedAtUtc` (alongside nonzero offsets) in `MagicLinkEventStoreDomainProcessor.ProcessRecordAsync` before catalog access or recording under both Draft and Submitted policies, emitting only `MagicLinkCommitRejected` with zero owner events while preserving exact UTC timestamps and lineage on valid recordings. Review follow-up commit 25e89abd0008097e534f6a67d9d0020e6d75eb07 adds permanent cross-boundary processor-to-projection replay tests (`DirectRecordingProjectionReplayTests`, 12 passed), strengthens pre-catalog/authorization short-circuit, Draft actor/stale, negative/min-offset, null-state, missing-JSON-field, and submission-metadata checks in `MagicLinkEventStoreDomainProcessorTests` (115 passed), and strengthens `ExternalSource`, `TimeEntryId`, `Contributor`, Draft-only replay, and existing-entry rejection invariance checks in `TimeEntryEvidenceProjectionHandlerTests` (90 passed). The three [direct-command follow-ups](#deferred-from-code-review-of-bug-direct-recording-accepts-a-default-submission-timestamp-plan-2026-12-19) are now done. Deployed acceptance remains open.

### DW-214: Classify definitive refusals during magic-link issue and use

origin: Epic 6 deferred batch code review, 2026-11-29
location: src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkDurableSubmissionService.cs
severity: medium
reason: The separate issue and use observer can still poll until timeout after an immediate definitive gateway refusal. It also allows status observation while an acknowledgement is outstanding.
status: done 2026-12-19

resolution: Commit 4f8756a4eeae3244f4d2463f188983b5494fbb30 (PR #4, merged as 18378491ecd7853d54a07ae6db897692de4ec3f2) shares the DW-202 definitive submit-refusal predicate inside `MagicLinkDurableSubmissionService.SubmitAndObserveStatusAsync` for immediate and raced submit completions, cancels outstanding submit, probe, and delay transport work when observation ends, and adds pre-dispatch deadline/caller cancellation checks while preserving concurrent observation for pending/ambiguous acknowledgements, exact readback, keyed retry idempotency, and opaque HTTP 403 responses. All 173 `MagicLinkDurableSubmissionServiceTests` cases, the 3 in-process HTTP refusal parity cases (`DefinitiveSubmitRefusalReturnsOpaqueForbiddenWithoutPollingOrDisclosure`), the full six-suite local run, and compiled AppHost guards passed. DW-211 and the deployed acceptance gates remain open separately.

### Batch verification

The final Debug source-reference restore and full solution build at e511e1197f35e952b36d1f933ed9299d9e92c8d3 passed with zero warnings or errors. All six xUnit projects completed with 3,414 passing tests, eight declared skips and zero failures or errors. The compiled AppHost configuration and construction probes passed. The real isolated Dapr run stopped at shared Redis preservation before starting resources.

The first broad test attempt exposed a wall-clock deadline assertion and a streamed projection bootstrap timeout. Commit c27c6d0e83721e0df62553594861291612e73198 uses controlled time for the original submission deadline. Commit 55148a11b03523007aab82b3aad438be88ee3b85 isolates the bootstrap latency tests. Both ordinary and streamed bootstrap passed against the unchanged 10-second budget on the final rerun.

The two Python suites passed 52 and 321 tests respectively.


## Deferred from: code review of story-recover-interrupted-period-submissions-and-reviews-plan (2026-12-06)

- Resolved 2026-12-20 in `8caff1b`. The synchronized entry points now match the [18-route inventory](../../docs/ci-cd.md).

## Deferred from: Story 6.9 qualification review (2026-12-08)

- source_plan: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-reduce-repeated-ledger-folds-while-preserving-evidence-plan.md`
  summary: Reconcile the historical terminal-only ledger matrix with the current cross-tenant fail-closed behavior.
  evidence: The original fold returned an empty page for terminal-only input even when foreign. Later Story 6.7 hardening at `dfe0b3f876cbccc24477e26ba2fdaa06010f29d0` validates every supplied envelope and payload, and `LedgerRejectsForeignTenantTerminalOnlyHistory` pins the stricter behavior. Preserve that guard while clarifying the historical qualification contract.
  status: resolved 2026-12-19
  resolution: The empty-page expectation applies only to empty or valid same-tenant terminal-only history. Foreign envelopes, foreign payloads and contradictory deliveries fail closed before filtering. The [ledger projection tests](../../tests/Hexalith.Timesheets.Projections.Tests/ApprovedTimeLedgerProjectionTests.cs#L590) passed all 59 cases. The original performance comparison and acceptance stand.

## Deferred from: Story 6.2 finance receipt review (2026-12-19)

- source_plan: `_bmad-output/initiative-timesheets/tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-require-a-durable-audit-before-delivering-finance-output-plan.md`
  summary: Reject malformed UTF-16 in redacted finance rows before computing the v1 JSON digest.
  evidence: A disposable variant of RecoveredReceiptBindsRedactedCorrectionRowsAndSnapshotIndependentlyOfCsv returned different historical correction reasons ending in U+D800 and U+DC00 on the same request. The in-memory reader supplied unpaired surrogates, JSON replaced both with U+FFFD, and the CSV omitted the reason. The two exports matched one persisted receipt. This behavior predates the receipt validation changes.
  status: resolved 2026-12-19
  resolution: Generation rejects lone surrogates in the redacted rows before either digest or recorder call. The [Story 6.2 regression](tickets/epic-qualify-project-time-and-finance-evidence/tickets/story-require-a-durable-audit-before-delivering-finance-output-plan.md#redacted-row-utf-16) checks both malformed reasons against an empty owner and a committed receipt for literal U+FFFD.

## Deferred from: code review of bug-direct-recording-accepts-a-default-submission-timestamp-plan (2026-12-19)

- **High** — `TimeEntry.ValidateSubmission` (`src/Hexalith.Timesheets.Server/TimeEntries/TimeEntry.cs:704-707`) checks only `submittedAtUtc.Offset != TimeSpan.Zero` and omits `submittedAtUtc == default` (unlike `ValidateExternalConfirmation` at line 1023). Any direct caller of `TimeEntry.Handle(SubmitTimeEntriesForApproval, ...)`, `TimeEntrySubmissionCommandService.SubmitAsync`, or `ExternalContributionCommandService.SubmitAsync` can emit a `TimeEntrySubmitted` event with `SubmittedAtUtc == default` that `TimeEntryEvidenceProjectionHandler.ValidateEvidence` (`line 794`) rejects, blocking projection replay. Pre-existing omission outside commit `54a2110` and Ticket 3.8's `ProcessRecordAsync` receiver scope. Tracked in [backlog bug 1](../backlog/bug-time-entry-submission-accepts-a-default-utc-timestamp.md) — **done 2026-12-19**: commit `1ca1edb11978779ce1161db66f9e3b3d83b2a011` (PR #5, merged as `ab447b547f8598ac670e830d8072062f3fc2f6ca`) rejects `default` `submittedAtUtc` alongside nonzero offsets in `TimeEntry.ValidateSubmission` with regression tests across `TimeEntryAggregateTests`, `TimeEntryAuthorizationTests`, and `ExternalContributionCommandServiceTests`.
- **High** — Sibling magic-link direct-command handlers in `MagicLinkEventStoreDomainProcessor` (`ProcessUseAsync` at line 210, `ProcessIssueAsync` at line 516, `ProcessTransitionAsync` at line 576) and downstream validators (`MagicLinkConfirmationCapability.cs:306,340,380`, `TimeEntry.cs:1138`) check only `.Offset != TimeSpan.Zero` and omit `== default`. Direct EventStore dispatch of `CommitMagicLinkIssue`, `CommitMagicLinkUse` (`Adjust`), or `CommitMagicLinkTransition` (`Revoke`) with `default` timestamps persists events that `MagicLinkConfirmationCapabilityProjectionHandler.cs:1278-1299` and `TimeEntryEvidenceProjectionHandler.cs:804` reject, blocking projection replay. Pre-existing omission outside commit `54a2110` and Ticket 3.8's direct-recording scope. Tracked in [backlog bug 2](../backlog/bug-magic-link-direct-commands-accept-default-timestamps.md) — **done 2026-12-20**. Commit `dc3ab59a38560ee27b13246d552cda0a717ea043` rejects default timestamps before state replay or dependency calls and in the capability and Time Entry validators. Both review patches were applied and verified. All 242 focused tests passed, including actorless expiry and positive and negative UTC offsets.
- **Medium** — `MagicLinkEventStoreDomainProcessor.ProcessRecordAsync` (`src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkEventStoreDomainProcessor.cs:341`, shared with sibling `ProcessUseAsync`/`ProcessExportAsync`/`ProcessIssueAsync`/`ProcessTransitionAsync`) deserializes payloads with permissive `_jsonOptions` instead of `_strictJsonOptions` (`AllowDuplicateProperties = false`, `RespectRequiredConstructorParameters = true`), allowing duplicate JSON properties (last-wins) and omitted required constructor parameters rather than failing closed like `ProcessConfirmationAsync` (`line 425`) and `ProjectTimeEntryEventStoreReceiver` (`lines 36-40`). Pre-existing outside Ticket 3.8's timestamp fix. Tracked in [backlog bug 3](../backlog/bug-magic-link-processor-uses-permissive-json-deserialization.md) — **done 2026-12-20**. Commit `64e5cbab56550e1259c38afabc7cce541e85ae43` rejects duplicate properties, missing required arguments, malformed property names and null roots across all five commands before replay, catalog reads or authorization. Ordinary commands return only `MagicLinkCommitRejected` and finance returns an eventless `NoOp`. Explicit nulls remain valid for optional fields. The [local review](../backlog/bug-magic-link-processor-uses-permissive-json-deserialization-plan.md#code-review) confirmed all five patches. All 163 processor and 31 approved export integration tests passed. The Debug source build had zero warnings or errors. Across six suites, 3,935 tests passed, eight were skipped and none failed. All 64 AppHost configuration checks passed. Deployment gates and the **FAIL** launch verdict remain unchanged.

## External recording gateway compatibility review (2026-12-20)

- source_plan: `_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-recording-succeeds-without-verified-publication-plan.md`
  summary: A published duplicate can remain stuck at a domain-scoped Received status after gateway fallback on EventStore main (medium, confirmed locally).
  evidence: The separate dependency sync selected EventStore 7.5.0. SubmitCommandHandler writes a scoped Received after routing if status and payload are absent. AggregateActor.CommandRecovery repairs a cached success without a sequence only for absent status or a matching domainless Received. Exercise the gateway with failed status repair, then repeat the same request and observe whether Completed can return. Timesheets must withhold success while publication remains uncertain.
  verification: The [3.11 handler probe](tickets/epic-external-contributor-confirmation/tickets/bug-recording-succeeds-without-verified-publication-plan.md#gateway-evidence) and [3.13 compatibility checks](tickets/epic-external-contributor-confirmation/tickets/bug-restart-rejects-retained-v2-recording-comments-plan.md#eventstore-compatibility) distinguish released packages from main. EventStore 7.5.0 and 7.5.1 write a domainless row and repair on the next duplicate. Source `cb6cbff5d500877441a0c81dfa14101547162496` writes a scoped row. While visible, it suppresses dispatch and both attempts remain indeterminate. EventStore owns any change to scoped repair. Keep the Timesheets completion gate.

- source_plan: `_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/bug-recording-succeeds-without-verified-publication-plan.md`
  summary: Align the Parties Commons version with the consuming EventStore catalog so the standard Debug source restore succeeds.
  evidence: After dependency sync `c77bfde55cb01ddf4979c65589ea472234d9face`, `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false` exits 1 with NU1109 in Parties.Contracts. Parties pins Commons.UniqueIds 3.0.8 and EventStore.Contracts 7.5.0 requires at least 3.0.9. Passing the root catalog value with `-p:HexalithCommonsVersion=3.0.9` restores the graph.
  resolution: Resolved locally on 2026-12-20. [Source version forwarding](../../Timesheets.SourceVersions.targets) now carries both evaluated versions through solution and project restore and build. Fresh Debug builds of the solution and HTTP host passed without overrides. Parties resolved EventStore.Contracts 7.5.0 and Commons.UniqueIds 3.0.9. The architecture tests cover explicit overrides and partial catalogs.

## Split-owner admission review (2026-12-25)

- source_plan: `_bmad-output/initiative-timesheets/plan-dw-201-split-owner-apphost-admission.md`
  summary: Establish DCP and dashboard provenance for the CLI bundle while preserving the security smoke's ownership checks.
  evidence: The [offline ownership check](../implementation-artifacts/evidence/6-6/20261225T132223Z-dw-201-pinned-transport/ownership.json) found zero matches for both package prefixes previously required by [runtime_host_identity](../../scripts/run_isolated_magic_link_dapr.py#L654). The guard refused before process enumeration. Verify the actual executables, process ancestry and dashboard listener before and after the journey.
  resolution: [Bundle selection and binary verification](../implementation-artifacts/evidence/6-6/20261225T151350Z-dw-201-bundle-ownership/README.md) passed locally. DW-201 retains the live process and listener checks.

- source_plan: `_bmad-output/initiative-timesheets/plan-dw-201-split-owner-apphost-admission.md`
  summary: Align the SDK prerequisites for CI and performance runs with the repository pin.
  evidence: [CI setup](../../docs/ci-cd.md#dependency-and-test-modes) and [performance setup](../../docs/performance-evidence.md#how-to-run-the-performance-lanes) previously named 11.0.100. [global.json](../../global.json) selects 11.0.101 with latestPatch. An installation with only 11.0.100 cannot run the documented checks.
  resolution: Both setup sections now refer to the SDK selected by global.json. Historical measurements retain their original versions.

## Isolated route-catalog teardown review (2026-12-26)

- source_plan: `_bmad-output/initiative-timesheets/plan-dw-201-split-owner-apphost-admission.md`
  summary: Add a bounded sidecar-exit drain wait to EventStore 7.6.0 `DevelopmentRouteCatalogTransport.DisposeAsync()` before failing closed on active owned `daprd` sidecars.
  evidence: In `references/Hexalith.EventStore/src/Hexalith.EventStore.Aspire/DevelopmentRouteCatalogTransport.cs` (lines 305–318), `DisposeAsync()` inspects `_sidecars` with `ProcessStart` once with zero wait immediately after `DistributedApplication.DisposeAsync()` signals `daprd` asynchronously through DCP, throwing `"Owned native sidecars still run; retaining Development trust and control plane."` while sidecars are still exiting on `SIGTERM` (observed at `107–137ms` after `app.DisposeAsync()` in `run-3to44cy9` and `run-c5htqrf4`; see [DW-201 route-catalog pass evidence](../implementation-artifacts/evidence/6-6/20261226T154751Z-dw-201-route-catalog-pass/README.md)). Timesheets currently shields this locally with a bounded 10s (`200ms` poll) retry in [IsolatedCatalogTransport.DisposeAsync](../../src/Hexalith.Timesheets.AppHost/IsolatedCatalogTransport.cs#L41-L60) that preserves fail-closed refusal if any sidecar outlives the window, verified end-to-end in `run-dindwddu` (`cleanup.complete: true`). EventStore owns any upstream bounded drain wait in `DevelopmentRouteCatalogTransport.DisposeAsync()`.
  status: open (upstream EventStore 7.6.0; local shield verified in `run-dindwddu`)
