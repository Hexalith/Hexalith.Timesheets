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
<!-- Verified 2026-12-04 against a40dde014ec083084358e6751a7729d0e5b5beb7. Managed by bmad-project-context; edits inside this block are replaced on refresh. Keep anything you want preserved outside the markers. -->

## timesheets

Hexalith Timesheets is a tenant-scoped effort-evidence module on .NET 11 / C# / Dapr / Aspire 17: time capture, approval, confirmation, reporting, and finance export. Persistence and hosting start from `hexalith-llm-instructions.md` and `hexalith-state-instructions.md`. Planning lives in `_bmad-output/planning-artifacts/`. Boundaries are in `docs/boundary-decision-record.md`; the overall launch verdict in `docs/launch-readiness.md` is **FAIL** while deployed acceptance remains unfinished.

## Policy

- Stay infrastructure-agnostic behind Dapr and `Hexalith.EventStore` abstractions; never persist Timesheets domain state through SQL, EF, Redis, Dapr `SaveStateAsync`/`GetStateAsync`, local JSON, or direct projection mutation — add write paths through `Hexalith.EventStore`.
- Do not reimplement capabilities owned by other Hexalith modules (`EventStore`, `Memories`, `FrontComposer`, `Tenants`, `Parties`, `Projects`, `Works`); consume or extend the owning module and keep Timesheets code minimal and pragmatic.
- Store sibling Tenant, Party, Project, and Work identifiers only; never copy their owned data into events or read models.
- Treat JWT claims and caller-submitted context as evidence; authorize through server-side gates.
- Do not add a Timesheets UI project; supply contracts and FrontComposer metadata while a consuming FrontComposer host owns rendered Fluent UI V5 behavior and browser/WCAG evidence.
- Keep `Hexalith.Timesheets.AppHost` and `Hexalith.Timesheets.ServiceDefaults` (architecture tests require them); do not delete them, add topology or a second host, or edit them unless a story names those projects.
- Verify Dapr, .NET, and Aspire APIs against official Dapr docs (`https://docs.dapr.io/`) and Microsoft Learn (`https://learn.microsoft.com/`).

## Where things are

- Aggregates and command services: `src/Hexalith.Timesheets.Server` (`src/Hexalith.Timesheets` is the unpacked HTTP host and the only project permitted to reference sibling `Projects`/`Parties`/`Tenants` Contracts).
- Shared read-model helpers and stored event wrappers: `src/Hexalith.Timesheets.ReadModels` (consumed by `Server` and `Projections`; `Server` preserves CLR namespaces via type forwarding).
- Rebuildable projections: `src/Hexalith.Timesheets.Projections`
- Works ports and opt-in DI: `src/Hexalith.Timesheets.Works`
- `references/Hexalith.Works` is the sole default checkout; MSBuild preserves explicit `HexalithWorksRoot`, otherwise resolves `references/Hexalith.Works` first and `../Hexalith.Works` second. Treat it as read-only and never initialize a repo-root `Hexalith.Works` checkout.
- Opt-in Project capture-to-ledger workflow and Story 6.8 qualification: `docs/project-capture-to-ledger.md`
- Packaging, 7-consumer validation, and Timesheets 3.0.0 route-discovery split: `docs/ci-cd.md`
- Launch classifications, approval sources, and gates: `docs/launch-readiness.md`
- Historical performance measurements, Story 6.9 fold benchmarks, and wire-path waiver: `docs/performance-evidence.md`

## Running and verifying

- Use the SDK in `global.json` (`11.0.100`, `rollForward: latestPatch`), AppHost SDK `17.0.0` (keep `Directory.Packages.props` `Update="Aspire.*"` aligned at `17.0.0`), `AspireUseCliBundle=true`, and Aspire CLI `17.0.0`.
- Restore and build `Hexalith.Timesheets.slnx` in matching Debug/source-reference mode (`Directory.Build.props` defaults to `Release` and `HXT0002` rejects mixed graphs): `dotnet restore Hexalith.Timesheets.slnx -p:Configuration=Debug -p:UseHexalithProjectReferences=true -m:1 /nr:false`, then `dotnet build Hexalith.Timesheets.slnx --configuration Debug --no-restore -p:UseHexalithProjectReferences=true -warnaserror -m:1 /nr:false`.
- CI workflows under `.github/workflows/` use Release/published packages; never mix restore/build graphs. Works source edges receive the evaluated consuming EventStore version automatically — no version workaround is needed.
- Prefix `DOTNET_CLI_HOME=/tmp/dotnet-cli-home` in restricted environments. Run all six built xUnit v3 executables individually under `tests/<Project>/bin/Debug/net11.0/<Project>`, including `Hexalith.Timesheets.Works.Tests` (or `dotnet test --project <project.csproj> --configuration Debug --no-build -p:UseHexalithProjectReferences=true` per project under Microsoft.Testing.Platform).
- After Debug/source builds, run compiled AppHost probes with `DOTNET_CLI_HOME=/tmp/dotnet-cli-home python3 scripts/check_magic_link_apphost_guards.py --configuration-only` (CI runs `--configuration Release`).
- Performance lanes require `TIMESHEETS_PERF=1`; the isolated local Dapr journey requires `TIMESHEETS_LIVE_DAPR=1` and `TMPDIR` outside any `.git` tree (e.g., `TMPDIR=/var/tmp`) when running `scripts/run_isolated_magic_link_dapr.py`. Default skips grant no runtime acceptance.

## Conventions that differ from defaults

- Keep authorization, tenant/reference validation, policy, and unavailable projection/reporting defaults in `AddTimesheetsServerKernel` fail-closed (`DenyAll*` / `Unavailable*`). The kernel registers the concrete EventStore magic-link loader, gateway, read-model store, and finance audit recorder (`EventStoreApprovedTimeExportAuditRecorder`); the default Dapr store needs `DaprClient` from `AddEventStoreDomainService`, while standalone tests can pre-register `IEventStoreGatewayClient`, `IReadModelStore`, and `IReadModelBatchStore` (see `RuntimeRegistrationTests.ServerKernelResolvesConcreteMagicLinkLoaderWithoutLoaderOverride`). Bind Works validation or planned effort via `AddTimesheetsWorksReferenceValidation` / `AddTimesheetsWorksPlannedEffortReporting` with an `IWorksQueryChannel` registered.
- Keep `Projections` and `ReadModels` independent of `Server`, and keep aggregates pure (`Handle`/`Apply`) with all I/O in services and the host.
- Route discovery is split in Timesheets 3.0.0: `TimesheetsProjectionRouteCatalogDeclarations.Commands` intentionally returns `[]` without an `[Obsolete]` warning. Discover both `Server` (`TimesheetsRouteCatalogDeclarations`) and `Projections`, or discover a composed host (`TimesheetsHostRouteCatalogDeclarations`) alone — never both a composed host and an owner assembly.
- Reserve `finance-export-<ULID>` streams exclusively for immutable finance export receipts; refusals on those streams must return `DomainResult.NoOp()`, never rejection events.

## Known pitfalls

- Do not stage `references/` submodule gitlinks unless the change owns that pointer.
- The HTTP host registers the projection assembly and EventStore processing (10 commands, 5 named projections, and `QueryApprovedTimeLedger`), and missing state fails closed. Earlier 2026-10-18/2026-10-26 local runs are historical; the current Aspire 17.0.0 local runtime remains unqualified after the 2026-11-22 metadata `ERR_DIRECT_INVOKE` (HTTP 500) failure, and deployed acceptance remains unfinished across Stories 3.6, 3.7, and 6.8 (see `docs/launch-readiness.md`). Source/package builds, configuration-only probes, and local in-process proof grant no runtime or deployed acceptance; do not restore the obsolete unwired-index diagnosis.

<!-- /bmad:context -->
