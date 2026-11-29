---
title: 'Support independent and composed route discovery'
type: 'feature'
created: '2026-11-28'
status: 'in-progress'
baseline_commit: 'e28c715ce90da75e86e55f1b0eefb1c955cbfc8b'
route: 'dispatch'
review_loop_iteration: 0
context:
  - '{project-root}/_bmad-output/implementation-artifacts/epic-6-context.md'
---

<frozen-after-approval reason="human-owned intent — do not modify unless human renegotiates">

## Intent

**Problem:** `Hexalith.Timesheets.Projections` holds the sole `[assembly: RouteCatalogDeclarationSource]` and reflectively loads `Hexalith.Timesheets.Server` in `TimesheetsProjectionRouteCatalogDeclarations` to merge Server commands and operations. A Projections-only NuGet consumer fails with `FileNotFoundException`, `Server` lacks a discovery attribute, and the package-validation lane lacks a composed `Server` + `Projections` consumer.

**Approach:** Give `Projections` (4 named projections, zero `Server` loading) and `Server` (6 commands) independent `[assembly: RouteCatalogDeclarationSource]` declarations, place single-assembly composed discovery on the `Hexalith.Timesheets` HTTP host, point `AppHost` split-owner preparation to `"Hexalith.Timesheets.dll"`, preserve complete owner admission, and validate both isolated and composed packed consumers in the package-validation lane.

## Boundaries & Constraints

**Always:**
- Keep `Contracts` infrastructure-free, `ReadModels` independent of `Server`/`DomainService`, and `Projections` free of any compile-time or runtime load of `Hexalith.Timesheets.Server`.
- Preserve all 26 `TypeForwardedTo` forwards in `Server`, public CLR identities, stored JSON shapes, and `TenantActivityTypeCatalogReadModelAddress`.
- Enroll `[assembly: RouteCatalogDeclarationSource]` on `Server` (6 commands) and `Projections` (4 named projections) so multi-assembly and composed-host discovery return 10 unique routes, 10 operations, and 10 receiver methods (6 `process`, 4 `project/v2`), failing closed on missing or duplicate entries.
- **Migration & versioning decision (SemVer major `3.0.0`):** Narrow `TimesheetsProjectionRouteCatalogDeclarations` (`Routes`, `Operations`, `ReceiverMethods`) to the 4 named projections and keep `Commands` returning an empty list (`[]`) with migration XML docs (no `[Obsolete]`), preserving EventStore Aspire's reflection contract without CS0618 errors under `-warnaserror`; document the v3.0.0 breaking migration from combined v2.x members to independent `[Server, Projections]` or host-composed discovery.
- **AppHost authorization:** Update only the declaration DLL basename in `src/Hexalith.Timesheets.AppHost/Program.cs:260` from `"Hexalith.Timesheets.Projections.dll"` to `"Hexalith.Timesheets.dll"` (zero topology, resource, or package changes).
- Keep one C# type per `.cs` file, XML docs on public/internal members, and zero warnings under `-warnaserror`.

**Never:**
- Load `Hexalith.Timesheets.Server` via reflection or `AssemblyLoadContext` from `Hexalith.Timesheets.Projections`.
- Add packages to `tools/release-packages.json`, add a host or UI project, alter AppHost topology, touch `ServiceDefaults` or `.github/workflows/`, or weaken fail-closed defaults or package provenance/audit checks.

## I/O & Edge-Case Matrix

| Scenario | Input / State | Expected Output / Behavior | Error Handling |
|----------|--------------|---------------------------|----------------|
| Projections-only consumer | Packed `Hexalith.Timesheets.Projections` only | Enumerates 4 projections (`Projections`, `Routes`, `Operations`, `ReceiverMethods`, `CompiledRouteCatalogDeclarations`) and empty `Commands`; `Server` never loaded | Non-zero exit if `Server` loads or count/handlers mismatch |
| Server-only consumer | Packed `Hexalith.Timesheets.Server` only | Enumerates 6 commands including Epic 6 additions via `[RouteCatalogDeclarationSource]` and `ReceiverMethods` (`process`) | Non-zero exit if count != 6 or commands missing |
| Composed consumer | Packed `Server` + `Projections` together | Discovers 10 unique routes, 10 operations, 10 receiver methods (6 `process`, 4 `project/v2`) matching all installed commands and `IAsyncDomainProjectionHandler`s | Non-zero exit on missing, extra, or duplicate declaration |
| Composed HTTP host | `Hexalith.Timesheets` (`[Server, Projections]` + `TimesheetsHostRouteCatalogDeclarations`) | 10-route observation, `DevelopmentDomainRouteCatalog.Targets`, and single-assembly composed admission succeed without duplicates | `RouteCatalogUnavailableException` / `RouteCatalogValidationException` |

</frozen-after-approval>

## Code Map

- `src/Hexalith.Timesheets.Projections/TimesheetsProjectionRouteCatalogDeclarations.cs` (`L14-68`) -- Remove `ReadServerOwner<T>` and `AssemblyLoadContext`/`Reflection` Server load; return projections-only `Routes`, `Operations`, `ReceiverMethods`, and empty `Commands` (`[]`) with v3.0.0 migration XML docs.
- `src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs` (`L12-72`) & `TimesheetsRouteCatalogAdapters.cs` (`L3-13`) -- Add `[assembly: RouteCatalogDeclarationSource(typeof(TimesheetsRouteCatalogDeclarations))]`; fix stale "four" XML doc.
- `src/Hexalith.Timesheets/Runtime/TimesheetsHostRouteCatalogDeclarations.cs` (new) -- Single-assembly composed `[assembly: RouteCatalogDeclarationSource]` aggregating `Server` + `Projections` with duplicate-route guards.
- `src/Hexalith.Timesheets/Program.cs` (`L38-44`) & `src/Hexalith.Timesheets.AppHost/Program.cs` (`L259-261`) -- Keep `[Server, Projections]` host catalog wiring; change `AppHost/Program.cs:260` declaration DLL from `"Hexalith.Timesheets.Projections.dll"` to `"Hexalith.Timesheets.dll"`.
- `scripts/validate-consumer-package-references.py`, `tools/package-consumers/{Projections,Server}.cs`, `scripts/tests/test_product_packages.py` -- Expand isolated `Projections` (4 projections, empty `Commands`, zero `Server` load) & `Server` (6 commands, fix stale `!= 5`) consumers; add composed `Server` + `Projections` consumer and Python unit tests.
- `tests/Hexalith.Timesheets.{Projections,Server}.Tests/` & `tests/Hexalith.Timesheets.IntegrationTests/{MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs,MagicLinkConfirmationHttpBoundaryTests.Retry.cs,HttpRouteCatalogFixture.cs}` -- Standalone package discovery tests + composed host admission & duplicate/missing checks.
- `docs/ci-cd.md` -- Record v3.0.0 migration/versioning guidance and composed consumer validation.
- **Keep unchanged:** `Contracts`, `ReadModels`, `Server/Compatibility/ReadModelTypeForwards.cs`, `ServiceDefaults`, `tools/release-packages.json`, `.github/workflows/`.

## Tasks & Acceptance

**Execution:**
- [x] `src/Hexalith.Timesheets.Projections/TimesheetsProjectionRouteCatalogDeclarations.cs` -- Drop `ReadServerOwner<T>`, return projections-only `Routes`, `Operations`, `ReceiverMethods`, and empty `Commands` (`[]`) with v3.0.0 migration XML docs -- Enables standalone `Projections` discovery.
- [x] `src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs` & `TimesheetsRouteCatalogAdapters.cs` -- Add `[assembly: RouteCatalogDeclarationSource]` on `Server` and fix adapter XML doc -- Enables independent `Server` discovery.
- [x] `src/Hexalith.Timesheets/Runtime/TimesheetsHostRouteCatalogDeclarations.cs` & `src/Hexalith.Timesheets.AppHost/Program.cs` -- Add composed host declaration source with duplicate guards and point `AppHost/Program.cs:260` to `"Hexalith.Timesheets.dll"` -- Preserves composed host & Aspire admission.
- [x] `scripts/validate-consumer-package-references.py`, `tools/package-consumers/{Projections,Server}.cs`, & `scripts/tests/test_product_packages.py` -- Validate standalone `Projections` (no `Server` load), standalone `Server` (6 commands), and composed `Server` + `Projections` (10 unique routes/operations/receiver methods) plus unit tests -- Covers package-validation lane ACs.
- [x] `tests/Hexalith.Timesheets.{Projections,Server}.Tests/` & `tests/Hexalith.Timesheets.IntegrationTests/` -- Add standalone package discovery tests and update route-catalog/retry/fixture tests for dual-assembly + composed-host discovery -- Locks AD-8 behavior.
- [x] `docs/ci-cd.md` -- Document v3.0.0 migration/versioning for `TimesheetsProjectionRouteCatalogDeclarations` and composed validation -- Captures upgrade contract.

**Acceptance Criteria:**
- Given packed candidate packages in `scripts/validate-consumer-package-references.py`, when the isolated `Projections` consumer runs without `Server`, then it enumerates all 4 named projections (`Routes`, `Operations`, `ReceiverMethods`, `CompiledRouteCatalogDeclarations`) with empty `Commands` and zero `Server` load, and v3.0.0 migration/versioning for combined members and attribute ownership is documented.
- Given a second clean NuGet consumer installing candidate `Server` + `Projections`, when it discovers routes, operations, and receiver methods, then all 6 installed commands and 4 named projections match exactly once and any missing or duplicate declaration fails.
- Given the composed `Hexalith.Timesheets` host, when Development route-catalog bootstrap, `HttpRouteCatalogFixture`, and composed host checks run, then complete 10-route owner admission is preserved without duplicates.

### Review Findings

- [x] [Review][Patch] Tighten `TimesheetsHostRouteCatalogDeclarations.RequireComplete` beyond count-only `Commands.Count + Projections.Count` (partially updated to `Server.Routes.Count + Projections.Count` in Story 6.7 `5e2cf95`) to validate exact `RouteId` set equality against both owners' `Routes` (`medium`, `blind-hunter+edge-case-hunter`) [src/Hexalith.Timesheets/Runtime/TimesheetsHostRouteCatalogDeclarations.cs:49-57]
- [x] [Review][Patch] Assert per-assembly `[RouteCatalogDeclarationSourceAttribute]`, empty `TimesheetsProjectionRouteCatalogDeclarations.Commands` (catching conditional `Server` loads when `Server` is installed), and `RouteCatalogAdapterSourceAttribute` / `TimesheetsRouteCatalogAdapters.Create()` in the packed composed consumer (`medium`, `blind-hunter+edge-case-hunter`) [tools/package-consumers/Composed.cs:22-63]
- [x] [Review][Patch] Bind each command `RouteId` to its exact payload type, verify command operation schema digests, check `RouteCatalogAdapterSourceAttribute` / `TimesheetsRouteCatalogAdapters.Create()`, and verify `Hexalith.Timesheets.Projections` isolation in the isolated `Server` consumer (`medium`, `blind-hunter+edge-case-hunter`) [tools/package-consumers/Server.cs:22-41]
- [x] [Review][Patch] Bind each projection `RouteId` / `ProjectionType` to its exact handler type, verify projection operation schema digests, and use `StringComparison.OrdinalIgnoreCase` for `Server` assembly-name checks in the isolated `Projections` consumer (`medium`, `blind-hunter+edge-case-hunter`) [tools/package-consumers/Projections.cs:20-60]
- [x] [Review][Patch] Enforce symmetric candidate-package leak checks in `verify_restored_candidates` (e.g., disallow `Projections` in isolated `Server` and `Server`/`Projections` in `Contracts`/`Client`/`ReadModels`) and test generated `Program.cs` contents in `ConsumerRestoreTests` (`medium`, `blind-hunter+edge-case-hunter`) [scripts/validate-consumer-package-references.py:44-46]
- [x] [Review][Patch] Tighten standalone discovery unit tests to check `(RouteId, ProjectionType, HandlerType)` tuples, operation schema digests, and `Server` `Commands` / `TimesheetsRouteCatalogAdapters.Create()` (`medium`, `blind-hunter+edge-case-hunter`) [tests/Hexalith.Timesheets.Projections.Tests/ProjectionRouteCatalogDiscoveryTests.cs:35-45]
- [x] [Review][Patch] Strengthen integration route-catalog tests: strip command `Targets` and `AdmissionPolicies` in `"missing-server-owner"` (or prove refusal of a consistent projections-only observation) and add pairwise `[owner, hostAssembly]` duplicate and `[owners[1]]` Projections-only missing-owner checks (`medium`, `blind-hunter`) [tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs:54-228]
- [x] [Review][Patch] Improve the Timesheets 3.0.0 route discovery migration guide for external NuGet consumers: move maintainer commit instructions out of the consumer lead, warn that `TimesheetsProjectionRouteCatalogDeclarations.Commands` silently returns `[]` with no `[Obsolete]` compiler warning, and add before/after discovery guidance for `Commands` and `ReceiverMethods` (`medium`, `blind-hunter`) [docs/ci-cd.md:153-176]
- [x] [Review][Patch] Assert `route.Domain == "timesheets"` inside `VerifyBinding` in the packed composed consumer (`low`, `blind-hunter+edge-case-hunter`; `RouteCatalogValidator.ValidateDeclaration` and `ValidateOperationContract` are already invoked by `CompiledRouteCatalogDeclarations`) [tools/package-consumers/Composed.cs:78-93]
- [x] [Review][Patch] Replace the wildcard `_` arm for `"wrong-schema"` in `ObservationTransform` with an explicit `"wrong-schema"` case and throw `ArgumentOutOfRangeException` on unknown scenario names (`low`, `edge-case-hunter`) [tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs:60]
- [x] [Review][Defer] AppHost split-owner declaration assembly selection (`"Hexalith.Timesheets.dll"`) is unverified in normal CI/local test suites (`medium`, `verification-gap+blind-hunter`) [src/Hexalith.Timesheets.AppHost/Program.cs:259-260] — deferred: exercising `PrepareEventStoreDevelopmentOwnerAsync` without violating Story 6.6's single-line AppHost boundary requires Story 3.6's isolated Dapr/Aspire runtime lane (tracked in `deferred-work.md`).

#### Rejected

- `low` (`blind-hunter`): `TimesheetsHostRouteCatalogDeclarations` direct static forwarding of `Commands`/`ReceiverMethods` and startup-only recomputation of `Routes`/`Operations` — `ValidateSplitAdapters` and `RequireComplete` already enforce consistency, `ToDictionary()` creates a fresh instance per read (no shared mutation), and caching or reflective forwarding adds complexity for negligible startup-only cost.
- `low` (`blind-hunter`): `write_consumer` snippet lookup by directory name and appending top-level statements after local functions — valid C# for all current snippets (no type declarations), appended version check touches only already-loaded assemblies, and restructuring adds complexity for an unlikely everyday issue.
- `low` (`blind-hunter`): Spec frontmatter `status: 'done'` vs `sprint-status.yaml` `review` — rejected per review triage rule (findings whose fix is to edit the spec under review are rejected; sprint status is synced at review completion).
- `low` (`edge-case-hunter`): `verify_restored_candidates` empty `package_ids` tuple — unreachable from any caller (`main()` always supplies 1-tuples from `load_manifest()` or 2-tuple `COMPOSED_PACKAGES`), so adding a defensive branch adds complexity for an unreachable internal input.
- `false` (`edge-case-hunter`): `write_consumer` empty or dotless `package_ids` — disproven because `main()` only passes manifest-validated `Hexalith.Timesheets.*` IDs and `COMPOSED_PACKAGES`, and a dotless ID already fails loudly with `IndexError`.

### Review Findings — Re-review 2026-11-29 (`e28c715..b8fbbb7`, Story 6.6 paths)

- [ ] [Review][Patch] Tell package-consumer hosts how to obtain single-assembly composed discovery: the guide's Aspire split-owner instruction names `Hexalith.Timesheets.dll`, which exists only in this repository's unpacked HTTP host, and no packed assembly carries the complete inventory, so an external host naming `Projections.dll` (empty `Commands`) or `Server.dll` (no projections) is refused by `ValidateSplitAdapters` or a single-declaration reader; document declaring the host's own composed `[assembly: RouteCatalogDeclarationSource]` (the `TimesheetsHostRouteCatalogDeclarations` pattern) or discovering both owner assemblies (`medium`, `blind-hunter+edge-case-hunter`) [docs/ci-cd.md:193-197]
- [ ] [Review][Patch] Cover `main()` orchestration with a unit test asserting the six manifest consumers plus `("Composed", COMPOSED_PACKAGES)` each pass through write, restore, verify, build, and run; deleting the `consumers.append` line currently leaves every Python test and the CI lane green (`medium`, `blind-hunter+verification-gap`) [scripts/validate-consumer-package-references.py:154-166]
- [ ] [Review][Patch] Complete the before/after migration list with direct `TimesheetsProjectionRouteCatalogDeclarations.Routes` / `.Operations` replacements (`TimesheetsRouteCatalogDeclarations.Routes` / `.Operations` or the composed host members) and note that 3.0.0 receiver methods include `query` alongside `process` and `project/v2` (`low`, `blind-hunter+acceptance-auditor`) [docs/ci-cd.md:173-191]
- [ ] [Review][Patch] Correct the `[Obsolete]` rationale: EventStore reads `Commands` through `GetProperty("Commands")`, which `[Obsolete]` does not affect; the member must exist because `ValidateSplitAdapters` and catalog readers require a `Commands` inventory on every declaration source (`low`, `blind-hunter`) [docs/ci-cd.md:160-167]
- [ ] [Review][Patch] Assert the `missing-server-owner` refusal category (`RouteCatalogUnavailableException.Category`, expected `RouteCatalogRefusalReason.Inventory`) so the case proves the projections-only candidate disagrees with the untransformed live host inventory rather than any of the many authority refusals (`low`, `blind-hunter+acceptance-auditor`) [tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs:77-80]
- [ ] [Review][Patch] Delete the stale maintainer release note from the consumer-linked migration section; `67eca81` already carries the `!` marker and `BREAKING CHANGE` footer that drive the 3.0.0 release (`low`, `blind-hunter`) [docs/ci-cd.md:199-201]
- [x] [Review][Defer] AppHost split-owner artifact selection remains unverified, and the only recorded `PrepareEventStoreDevelopmentOwnerAsync` probe (10 routes, 10 operations, 6 policies, 10 receivers) predates Story 6.7's 16-route inventory and `query` receiver (`medium`, `verification-gap+blind-hunter+acceptance-auditor`) [src/Hexalith.Timesheets.AppHost/Program.cs:259-260] — deferred: carried; requires Story 3.6's isolated Dapr/Aspire lane, which must verify the current 16-route inventory.
- [x] [Review][Defer] `CreateIntent` is never exercised for the four `CommitProjectTimeEntry*` adapters (`medium`, `verification-gap`) [src/Hexalith.Timesheets.Server/Runtime/TimesheetsRouteCatalogDeclarations.cs:74-75] — deferred: carried; introduced by Story 6.7 (`5e2cf95`), not Story 6.6.

#### Rejected

- `false` (`blind-hunter`): Server `ReceiverMethods` chooses `query` by object identity, so a second query would silently get `process` — `RouteContractDeclaration` is a record compared by value, and `DevelopmentDomainRouteCatalog` derives `query` independently from installed handlers, so a wrong mapping fails the fixture receiver check and `ComposedCatalogRequiresEveryInstalledOwnerAndMatchingReceiver` loudly.
- `low` (`blind-hunter+acceptance-auditor`): `TimesheetsHostRouteCatalogDeclarations` incomplete/duplicate/receiver-drift guards lack failing-case tests — the static `_owners` need a new test seam to reach those branches, and attribute removal is already caught by the per-assembly discovery tests.
- `low` (`blind-hunter`): `SURFACES`, `ALLOWED_CANDIDATE_DEPENDENCIES`, and `HOST_ONLY_CONTRACTS` can drift from the project graph — a new manifest package fails loudly with `KeyError`, a new candidate edge fails the leak check, and deriving the tables from project files adds complexity for an unlikely change.
- `false`/`low` (`blind-hunter`): Leak diagnostics became less specific — the previous message also printed only the requested package ID; the untested leak combinations exercise table data through already-covered generic set logic.
- `low` (`blind-hunter`): Inventory counts (16/10/5) are hard-coded in the fixture and route-catalog tests — the counts are deliberate pins that fail loudly with an obvious one-line update.
- `false`/`low` (`blind-hunter`): Boundary decision record and architecture link were not updated — `architecture.md` still links the Projections file, which is now exactly the projection inventory, and its rule already states the composed-enrollment requirement; no named reader is misled by the missing boundary-record entry.
- `low` (`acceptance-auditor`): Frozen intent and acceptance counts (10 routes, 6 commands, 4 projections) no longer match the 16-route inventory after Story 6.7 — rejected per triage rule because the fix edits the spec under review; renegotiating the frozen counts remains a human decision.

## Implementation Notes

- Projections and Server now provide their own declarations. The HTTP host composes their inventories for single-assembly discovery, and the existing Development registration continues to supply both owner assemblies.
- The package lane executes the checked-in consumer sources with exact local candidates. The composed consumer verifies command payloads, projection handlers, operation IDs, and receiver bindings.
- The workspace advanced independently to `abb272b258296fa5fcfbf9e1f585e34a96f02eb4` during implementation. Final verification includes that EventStore package-compatibility commit.

## Spec Change Log

## Review Triage Log

| Layer | Finding | Verdict | Route | Evidence |
| --- | --- | --- | --- | --- |
| Blind | AppHost split-owner load is outside configuration-only checks | medium | defer | The probe exits before owner preparation. The private runtime fixture covers this path under Story 3.6. |
| Blind | Configured host test supplies its own owner array | medium | patch | The bootstrap callback could omit an owner while the original test still reads both assemblies. |
| Blind | Direct host Operations access lacks the completeness guard | medium | patch | The SDK can return matching operations and routes for the discovered subset when an owner attribute is absent. |
| Blind | Packed composed consumer admits swapped handler bindings | medium | patch | Independent comparisons of handler names and route IDs preserve both sets after a swap. |
| Blind | Packed composed consumer admits an incorrect operation schema | medium | patch | A valid operation digest can still describe a different payload unless the consumer compares its expected schema. |
| Blind | Final assembly census can miss a transient Server load | low | patch | An assembly loaded and released by a collectible context can disappear before the final census. |
| Blind | Migration guide omits coordinated package upgrade | medium | patch | A mixed v2/v3 discovery pair can hide the commands or declare them twice. |
| Blind | Packed README lacks a migration link | low | patch | The README is the packaged entry point and the guidance lives in the repository documentation. |
| Blind | Review diff includes the independent 6.5 commit | false | reject | The full diff is anchored to the workflow's recorded starting revision. Git attributes both hunks to the separate compatibility commit, and neither is part of the story's working changes. |
| Edge case | Composed consumer compares handler sets and operation IDs independently | medium | patch | Swapping handlers or a rehashed schema leaves those sets unchanged. |
| Edge case | Configured bootstrap could omit an owner | medium | patch | The original test stops before executing the registered observer. |
| Verification | Normal checks skip real split-owner preparation | medium | defer | The private Dapr runner is the supported end-to-end lane, and occupied Dapr inventory prevented its baseline from starting. |
| Verification | Tests do not verify the configured Program's owner enrollment | medium | patch | The fixture replaces the observer, and the configuration probe constructs its own owner list. |
| Blind | `ProjectWorkflowSiblingQueries.ReadPartyAsync` omits explicit `isRestricted`/`isErased` and `ProjectionBacked`/`Current` metadata checks | high | defer | Verified at `ProjectWorkflowSiblingQueries.cs:55-62,94-106`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `ProjectTimeEntryEventStoreReceiver` permits default `ServiceDate`, undefined `BillableState`, and invalid correction `ContributorCategory` | medium | defer | Verified at `ProjectTimeEntryEventStoreReceiver.cs:94-100`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `ProjectWorkflowEndpoints` runs minimal-API model binding before `CreateContext` and `Cache-Control: no-store` and accepts duplicate JSON properties | medium | defer | Verified at `ProjectWorkflowEndpoints.cs:22-34`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `ApprovedTimeLedgerProjectionHandler.FoldCatchUpAsync` mutates `snapshot.Owners` in place and leaves `ProjectionSuffixReplayRequiredException` unhandled | medium | defer | Verified at `ApprovedTimeLedgerProjectionHandler.cs:109-118`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `ProjectWorkflowEvidencePolicy` applies the enrolled tenant's `EvidencePolicy` host-wide outside the configured workflow tenant/context | high | defer | Verified at `ProjectWorkflowEvidencePolicy.cs:15-18`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `ApprovedTimeLedgerQueryHandler` ignores `query.Paging.Offset`, silently overrides conflicting payload paging, and allows duplicate JSON properties | medium | defer | Verified at `ApprovedTimeLedgerQueryHandler.cs:38,46-49`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `ProjectionBackedApprovedTimeLedgerReader` skips non-Project entries before checking superseded Project rows and certifies `CanUseForExport = true` on filtered unscoped reads | medium | defer | Verified at `ProjectionBackedApprovedTimeLedgerReader.cs:86-90,122`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `ProjectTimeEntryWorkflowSubmission` omits `CorrelationId` verification, disables transient retries, and lacks unit tests | medium | defer | Verified at `ProjectTimeEntryWorkflowSubmission.cs:63-77`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `ProjectTimeEntryEventStoreReceiver` blocks `ApproveTimeEntry` when the recorded Activity Type is retired from new capture | medium | defer | Verified at `ProjectTimeEntryEventStoreReceiver.cs:111-117`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | Standalone discovery checks omit concrete handler exhaustiveness and `ConfiguredHostEnrollsCompleteOwnerInSdkDevelopmentBootstrap` omits `AdmissionPolicies` | medium | patch | Verified in `tools/package-consumers/Server.cs`, `CommandRouteCatalogDiscoveryTests.cs`, `ProjectionRouteCatalogDiscoveryTests.cs`, and `MagicLinkConfirmationHttpBoundaryTests.RouteCatalog.cs:151-166`; patched with exhaustiveness and adapter/`AdmissionPolicies` assertions. |
| Blind | Missing test coverage for `CommitProjectTimeEntry*` `CreateIntent`, `StoredTimeEntryApproved*` deserialization, and `TimeEntryState.Apply` null-wrapper guards | medium | defer | Verified in `TimesheetsRouteCatalogDeclarations.cs:74-75`, `TimeEntryState.cs:169-172`, and tests; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `ProjectWorkflowHostTests` omits contributor-scoped ledger reads, cross-contributor denial, `TenantReader` write refusal, `Work`-filter denial, and `OriginalActorId != UserId` refusal | medium | defer | Verified across `ProjectWorkflowHostTests.cs`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Blind | `verify_restored_candidates` uses case-sensitive `package_id + "/" + version` lookup while other checks use `.casefold()`, and version check runs after unsubscribing `AssemblyLoad` | low | patch | Case-sensitive lookup verified at `scripts/validate-consumer-package-references.py:54` and patched to case-insensitive with unit test; appended version check touches only already-loaded `SURFACES` types. |
| Blind | Stale command-only XML summary on `TimesheetsRouteCatalogDeclarations` and unguarded `Commands` pass-through in `TimesheetsHostRouteCatalogDeclarations` | low | patch | Stale XML summary verified at `TimesheetsRouteCatalogDeclarations.cs:20` and patched; `TimesheetsProjectionRouteCatalogDeclarations.Commands` is compile-time empty and already tested in unit and packed consumers. |
| Edge case | `ApprovedTimeLedgerQueryHandler.cs:29` rejects non-null `QueryEnvelope.EntityId` set by `QueriesController.cs:330` when callers omit `EntityId` | high | defer | Verified against `QueriesController.cs:328-332` and `ApprovedTimeLedgerQueryHandler.cs:29`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Edge case | `ApprovedTimeLedgerQueryHandler.cs:46-49` silently ignores non-null `QueryEnvelope.Paging.Offset` | medium | defer | Verified at `ApprovedTimeLedgerQueryHandler.cs:46-49`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Edge case | `ApprovedTimeLedgerProjectionHandler.cs:109-118` leaves `ProjectionSuffixReplayRequiredException` unhandled from `AppendSelectedSuffix` | medium | defer | Verified at `ApprovedTimeLedgerProjectionHandler.cs:109-118`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Edge case | `ApprovedTimeLedgerProjectionHandler.cs:95-106` parks valid sequence-2 `TimeEntryRecorded` when sequence 1 was an unrecognized event | medium | defer | Verified at `ApprovedTimeLedgerProjectionHandler.cs:95-106`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Edge case | `ProjectTimeEntryEventStoreReceiver.cs:94-100` admits default `ServiceDate`, undefined `BillableState`, or non-Employee correction category | medium | defer | Verified at `ProjectTimeEntryEventStoreReceiver.cs:94-100`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Edge case | `ProjectTimeEntryWorkflowSubmission.cs:65-77` accepts status matching `MessageId` with mismatched `CorrelationId` | medium | defer | Verified at `ProjectTimeEntryWorkflowSubmission.cs:65-77`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Edge case | `ProjectWorkflowEndpoints.cs:22-34` throws unhandled `ArgumentException` (HTTP 500 without `no-store`) on blank value-object strings during minimal-API binding | medium | defer | Verified at `ProjectWorkflowEndpoints.cs:22-34`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Edge case | `ProjectWorkflowSiblingQueries.cs:55-62` admits `PartyDetail` with omitted `isRestricted`/`isErased` or `Unknown`/missing metadata lifecycle | high | defer | Verified at `ProjectWorkflowSiblingQueries.cs:55-62,94-106`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Edge case | `GatewayProjectWorkflowReferences.cs:31-36` allows `TenantReader` for non-`Command` sensitive operations and admits `TimesheetsOperation.Unknown` | medium | defer | Verified at `GatewayProjectWorkflowReferences.cs:31-36`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Edge case | `MagicLinkDurableSubmissionService.cs:700-706` allows `tryRecoverCommit` after `ResultPayloadOmissionReason.PublishFailed` | medium | defer | Verified at `MagicLinkDurableSubmissionService.cs:700-706` and `SubmitCommandResponse.cs:19`; introduced in Story 6.5 (`2204928`/`5af6ab2`), not Story 6.6. |
| Verification | AppHost split-owner declaration assembly selection (`"Hexalith.Timesheets.dll"`) is unverified in normal CI and local test suites | medium | defer | carried: The probe exits before owner preparation; private runtime qualification remains in Story 3.6. |
| Verification | `CreateIntent` behavior for the four `CommitProjectTimeEntry*` idempotency adapters is untested | medium | defer | Pre-verified gap in `TimesheetsRouteCatalogDeclarations.cs:74-75` and `MagicLinkConfirmationHttpBoundaryTests.Retry.cs`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Verification | `StoredTimeEntryApproved` and `StoredTimeEntryApprovedCorrected` deserialization, unwrapping, and corrected-state replay are untested across Server and Projections consumers | medium | defer | Pre-verified gap across `TimeEntryConfirmationSubmissionService`, `EventStoreMagicLinkConfirmationCapabilityStateLoader`, `TimeEntryStoredEventNormalizer`, and `TimeEntryState`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Verification | Contributor-scoped ledger reads and non-approver cross-contributor refusal are untested | medium | defer | Pre-verified gap in `ProjectWorkflowLedgerReader.cs:61-63` and `ProjectWorkflowEvidencePolicy.cs:20-25`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Verification | `TenantReader` command refusal and restricted/erased/inactive/stale Party refusal in `GatewayProjectWorkflowReferences` are untested | medium | defer | Pre-verified gap in `GatewayProjectWorkflowReferences.cs:33,54-55` and `ProjectWorkflowSiblingTransport.cs`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |
| Verification | Unapproved/non-Project filtering, `Work` filter rejection, and cross-tenant lineage checks in `ProjectionBackedApprovedTimeLedgerReader` are untested | medium | defer | Pre-verified gap in `ProjectionBackedApprovedTimeLedgerReader.cs:49,81-100`; introduced in Story 6.7 (`5e2cf95`), not Story 6.6. |

## Verification

**Commands:**
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false && DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false` -- exit 0, zero warnings
- Run all 6 built Debug xUnit v3 executables under `tests/<Project>/bin/Debug/net11.0/<Project>` -- exit 0, zero failures
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Release -p:UseHexalithProjectReferences=false -m:1 /nr:false && DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build Hexalith.Timesheets.slnx --configuration Release --no-restore -p:UseHexalithProjectReferences=false -warnaserror -m:1 /nr:false` -- exit 0, zero warnings
- `run-with-temp bash -ec 'python3 scripts/pack-release-packages.py "$TMPDIR/nupkgs" 0.0.0-ci-test && python3 scripts/validate-nuget-packages.py "$TMPDIR/nupkgs" && python3 scripts/validate-consumer-package-references.py "$TMPDIR/nupkgs"'` -- exit 0 (six isolated consumers and the composed consumer passed)
- `python3 -m unittest discover -s scripts/tests -v` & `python3 scripts/check_magic_link_apphost_guards.py --configuration-only --configuration Release` -- exit 0

**Results:**

- Final Debug/source and Release/package solution restore and build passed with zero warnings and errors. The Debug build used a disposable checkout after the shared workspace produced mismatched `Hexalith.Commons.UniqueIds` assembly versions.
- Package archives, all six isolated consumers, and the composed consumer passed at `0.0.0-ci-test`. The Projections consumer observed zero Server loads. The composed consumer matched all ten route bindings and operation schema digests, with six `process` and four `project/v2` receivers.
- The focused Projections and Server discovery cases passed. The configured HTTP bootstrap, composed discovery, missing-owner, and wrong-schema checks passed in final Debug and Release builds.
- All 33 Python tests and the Release configuration-only AppHost guards passed. A disposable SDK probe also executed `PrepareEventStoreDevelopmentOwnerAsync` using the checked-in AppHost artifact names. It verified 10 routes, 10 operations, 6 policies, and 10 receiver methods before resource start.
- Full Debug Architecture, Contracts, Server, Works, and Projections suites completed with 95, 109, 1,052, 76, and 802 passing tests respectively. Projections test assembly bytes matched after the final build. The Server rerun had one existing 100 ms timing failure, and its one focused retry passed all three cases.
- The final full Debug Integration suite passed 1,103 tests with five expected skips and zero failures. Across all six suites on the verified Debug snapshot, 3,237 tests passed.
- A separate recording fix advanced the checkout to `7069f3d7b441c26e86793da3ffff7dc8d0334cc6`. After restoring the non-overlapping story changes, the Release solution build, all seven packed consumers, and 118 focused route discovery and recording tests passed on that revision.
- The live AppHost baseline command `run-with-temp python3 scripts/run_isolated_magic_link_dapr.py --public-port 18086` exited 1 because a Dapr application was already running or inventory was unsafe. It started no AppHost. Private runtime and deployed admission remain in Story 3.6.
- Post-review patch verification (2026-11-28/29): Debug/source and Release/package builds passed with zero warnings/errors (`-warnaserror`); all 6 full Debug xUnit v3 suites passed (3,309 passed, 5 expected skips, 0 failures: ArchitectureTests 95, Contracts.Tests 109, Works.Tests 76, Server.Tests 1,080, Projections.Tests 802, IntegrationTests 1,147 passed / 5 skipped); NuGet pack/validate and all 7 consumers (`0.0.0-ci-test`), 36/36 Python tests (`scripts/tests`), and Release AppHost configuration-only guards all passed.
