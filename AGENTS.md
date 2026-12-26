# AI Assistant Instructions

This is a location-independent baseline. Its normalized text is intentionally
shared by Codex, Claude, and GitHub Copilot entry points in the superproject
and its root-declared submodules. It contains shared safeguards only; repository
documentation and configuration remain authoritative for repository-specific
rules.

## Required Hexalith LLM Baseline

Before working in a Hexalith repository, locate, read, and follow
`hexalith-llm-instructions.md`.

- If the current repository contains that file at its root, read that copy.
- Otherwise, use `git rev-parse --show-superproject-working-tree` to locate an
  enclosing superproject. When it returns no path, use the current repository
  root as the workspace. Then read
  `<workspace>/references/Hexalith.AI.Tools/hexalith-llm-instructions.md`.
- Before using that workspace copy, confirm its root `.gitmodules` declares
  `references/Hexalith.AI.Tools` as a root submodule.
- Do not initialize or update a nested submodule to locate this file. If no
  permitted location exists, stop and report the missing baseline as a blocker.

## Working in a Repository

- Work from the repository that owns the change.
- Before changing code, configuration, data, or documentation, inspect the
  relevant tracked repository guidance and configuration, including build files,
  `.editorconfig`, `.gitattributes`, tests, and architecture documentation.
- Preserve user changes. Do not revert, overwrite, clean, stage, commit, push,
  branch, or update dependencies unless the task explicitly requires it.
- Validate changes with the narrowest relevant checks and report any blocker
  with the exact command and result.

## Agent Skills

- A repository-local agent skill is a `SKILL.md` manifest and its supporting
  files.
- Never discover, load, or execute an agent skill located in a repository's
  `references/` directory. This restriction does not prevent reading ordinary
  source files or documentation in that directory when the task requires it.
- If a requested skill is available only from `references/`, explain that it is
  unavailable and use an allowed alternative.

## Git and Submodules

- Before Git work, inspect the current repository's branch, working tree,
  remotes, and recent history.
- Use Conventional Commits whenever a commit is requested. Never bypass commit
  validation.
- In an umbrella workspace, initialize or update only dependencies declared by
  the top-level workspace `.gitmodules` file.
- Never initialize or update a submodule's nested submodules unless the user
  explicitly requests that nested work. Never use recursive or remote submodule
  updates by default.
- If nested submodules were initialized accidentally, deinitialize them before
  continuing.

## Shared Entry Points

- Keep `AGENTS.md`, `CLAUDE.md`, and `.github/copilot-instructions.md`
  synchronized as normalized text when intentionally updating this shared
  baseline.
- Keep repository-specific instructions in the managed `bmad:context` block
  below, not in the shared baseline text above the markers.

<!-- bmad:context -->
<!-- Verified 2026-12-20 against 17d8e29111664c101d3669d717f0c9178683e08b. Managed by bmad-project-context. Refresh replaces edits inside this block. Keep anything you want preserved outside the markers. -->

## timesheets

Hexalith Timesheets records tenant-scoped effort evidence for capture, approval, confirmation, reporting and finance export on .NET 11, C#, Dapr and Aspire 17. Start with `hexalith-llm-instructions.md`, `hexalith-state-instructions.md` and `docs/boundary-decision-record.md` for persistence, hosting and ownership. Under `_bmad-output/initiative-timesheets/`, use `initiative-timesheets.md`, `architecture/architecture.md`, `tickets/tickets.toml` and `deferred-work.md` for current planning. The launch verdict in `docs/launch-readiness.md` remains **FAIL**.

## Policy

- Keep infrastructure behind Dapr and `Hexalith.EventStore`. Write domain state only through EventStore. Never use SQL, EF, Redis, Dapr `SaveStateAsync`/`GetStateAsync`, local JSON or direct projection mutation for domain persistence.
- Consume or extend the owning module (`EventStore`, `Memories`, `FrontComposer`, `Tenants`, `Parties`, `Projects`, `Works`). Keep Timesheets code minimal and avoid duplicating sibling capabilities.
- Store only sibling Tenant, Party, Project and Work identifiers. Never copy sibling-owned data into events or read models.
- Treat JWT claims and caller context as evidence. Authorize through server-side gates.
- Supply contracts and FrontComposer metadata. Leave Fluent UI V5 rendering and browser/WCAG evidence to a consuming FrontComposer host. Never add a Timesheets UI project.
- Preserve `Hexalith.Timesheets.AppHost` and `Hexalith.Timesheets.ServiceDefaults` as required by architecture tests. Edit them only when a story names them. Never add topology or a second host.
- Verify Dapr, .NET and Aspire APIs against official Dapr docs (`https://docs.dapr.io/`) and Microsoft Learn (`https://learn.microsoft.com/`).

## Where things are

- Use `_bmad-output/backlog/` for standalone bugs and `_bmad-output/implementation-artifacts/evidence/` for retained evidence. Treat `_bmad-output/initiative-timesheets/archive-v6/` as historical.
- Put aggregates and command services in `src/Hexalith.Timesheets.Server`. Only the unpackaged HTTP host `src/Hexalith.Timesheets` may reference Projects, Parties and Tenants Contracts.
- Share read-model helpers and stored event wrappers through `src/Hexalith.Timesheets.ReadModels`. Keep rebuildable projections in `src/Hexalith.Timesheets.Projections` and preserve Server type forwarding and CLR namespaces.
- Use `src/Hexalith.Timesheets.Works` for Works ports and opt-in DI. Respect explicit `HexalithWorksRoot`, then `references/Hexalith.Works`, then `../Hexalith.Works`. Keep the sole default checkout `references/Hexalith.Works` read-only. Never initialize a repository-root `Hexalith.Works`.
- Read `docs/project-capture-to-ledger.md` for the opt-in Project workflow and Story 6.8, `docs/ci-cd.md` for packaging, seven-consumer validation and route discovery, and `docs/performance-evidence.md` for historical measurements, Story 6.9 fold benchmarks and the wire-path waiver.

## Running and verifying

- Use `global.json` (.NET SDK `11.0.101`, `latestPatch`), `Aspire.AppHost.Sdk/17.0.2`, `AspireUseCliBundle=true` and a matching Aspire CLI. Keep `Directory.Packages.props` Aspire overrides standalone-only at `17.0.2` except `Aspire.Hosting.Keycloak` at `17.0.2-preview.1.26615.6`. Preserve caller-supplied catalogs.
- Restore with `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false`, then run `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`.
- Match restore and build modes. `Directory.Build.props` defaults to Release and `HXT0002` rejects mixed graphs. Keep `.github/workflows/` on Release with published packages. Let MSBuild forward the consuming EventStore version to Works source references automatically.
- Prefix commands with `DOTNET_CLI_HOME=/tmp/dotnet-cli-home` in restricted environments. Run all six xUnit v3 executables individually at `tests/<Project>/bin/Debug/net11.0/<Project>`, including `Hexalith.Timesheets.Works.Tests`, or use Microsoft.Testing.Platform per project with `dotnet test --project <project.csproj> --configuration Debug --no-build -p:UseHexalithProjectReferences=true`.
- After Debug/source builds run `DOTNET_CLI_HOME=/tmp/dotnet-cli-home python3 scripts/check_magic_link_apphost_guards.py --configuration-only`. CI adds `--configuration Release`.
- Set `TIMESHEETS_PERF=1` for performance lanes. Run `python3 scripts/run_isolated_magic_link_dapr.py --route-catalog` (or `--security-smoke` with `SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/usr/lib/ssl/certs"`) with idle infrastructure and `TMPDIR` outside any Git tree. The runner sets `TIMESHEETS_LIVE_DAPR=1`. Default skips grant no runtime acceptance.

## Conventions that differ from defaults

- Keep authorization, tenant/reference validation, policy and unavailable projection/reporting defaults fail-closed in `AddTimesheetsServerKernel` (`DenyAll*` / `Unavailable*`). Preserve the concrete EventStore magic-link loader, gateway, read-model store and `EventStoreApprovedTimeExportAuditRecorder`.
- Supply `DaprClient` through `AddEventStoreDomainService` for the default store. Standalone tests can pre-register `IEventStoreGatewayClient`, `IReadModelStore` and `IReadModelBatchStore` as in `RuntimeRegistrationTests.ServerKernelResolvesConcreteMagicLinkLoaderWithoutLoaderOverride`.
- Register `IWorksQueryChannel` when opting into `AddTimesheetsWorksReferenceValidation` or `AddTimesheetsWorksPlannedEffortReporting`.
- Keep Projections and ReadModels independent of Server. Keep aggregates pure (`Handle`/`Apply`) and I/O in services and the host.
- Preserve all 18 internal EventStore routes. Server (`TimesheetsRouteCatalogDeclarations`) owns 12 commands including `AdmitTimesheetPeriodOperation` and `CommitTimesheetPeriodEffect`, plus `QueryApprovedTimeLedger`. Projections owns five named projections. Since Timesheets 3.0.0, `TimesheetsProjectionRouteCatalogDeclarations.Commands` returns `[]` without `[Obsolete]`.
- Discover Server and Projections together or `TimesheetsHostRouteCatalogDeclarations` alone. Never mix composed and owner assemblies.
- Reserve `finance-export-<ULID>` streams for immutable finance export receipts. Return `DomainResult.NoOp()` on refusal and never append rejection events there.

## Known pitfalls

- Stage `references/` gitlinks only when the change owns that pointer.
- Keep the HTTP host's projection registration and EventStore processing intact. Missing state fails closed. Do not revive the obsolete unwired-index diagnosis.
- Treat the 2026-10-18 and 2026-10-26 local passes as historical. The 2026-11-22 metadata POST failed with HTTP 500 `ERR_DIRECT_INVOKE` on Aspire 17.0.0. The current runtime remains unqualified. Source/package builds, configuration probes and in-process tests grant no runtime or deployed acceptance.
- Keep Platform 4.14 staging and deployment on hold. Keep Stories 3.6, 3.7 and 6.8 blocked and in progress. Require Release approval tied to the installed image digest and target. Project approval excludes all four FR14 magic-link routes.
- Follow `docs/deployed-magic-link-qualification-handoff.md` for separate magic-link authority and ingress approval, certified inventory and histories, automatic delivery and timing, restart continuity, shared rebuild and refusal privacy across ingress, sidecar and application.
- Keep Project ingress closed pending approved `project-staging`, catalog and ingress controls, Tenant and Legal approvals, separate restart and rebuild authority, ledger parity, comment suppression and unchanged second-tenant state. Preserve all launch classifications and independent gates in `docs/launch-readiness.md`, including installed finance delivery, tenant policy, legal hold and product UAT.

<!-- /bmad:context -->
