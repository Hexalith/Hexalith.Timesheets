---
ticket: 7
status: in-progress
type: "feature"
title: "Prove Magic-Link No-Disclosure at the HTTP Boundary"
v6_key: "3-7-prove-magic-link-no-disclosure-at-the-http-boundary"
baseline_revision: "740cc54eac65235fb6ee71537c534754efc6a7b7"
blocked_at: "2026-12-19"
blocked_reason: "Platform staging is on hold. Release must separately authorize the four magic-link routes on the installed target. Compare refusals and sanitized ingress, sidecar and application diagnostics. The Project profile excludes these routes."
---

# Story 3.7: Prove Magic-Link No-Disclosure at the HTTP Boundary

Archived build-record status: in-progress

**November 21 handoff.** Timesheets and Platform still need deployed evidence for the four external routes. Compare public refusals through the designated ingress and check corresponding ingress, sidecar and application diagnostics using synthetic links. Record sanitized observations for each boundary in the launch register. [Current story criteria](../../../archive-v6/epics.md#story-37-prove-magic-link-no-disclosure-at-the-http-boundary)

<!-- Note: Validation is optional. Run validate-create-story for quality check before dev-story. -->

## Story

As a security reviewer,
I want executable HTTP-boundary tests for magic-link invalid states,
so that service-level no-disclosure behavior is proven at the routes external contributors actually hit.

## Acceptance Criteria

1. Given the invalid-state matrix (malformed, unknown, expired, used, revoked, unauthorized, cross-tenant, wrong-recipient, wrong-action, stale-catalog, repeated-token), when the external magic-link routes are exercised **through an in-process HTTP host** — `GET /api/timesheets/magic-links/confirm?t=…`, `POST /api/timesheets/magic-links/confirm/submit?t=…`, `GET /api/timesheets/magic-links/adjust?t=…`, `POST /api/timesheets/magic-links/adjust/submit?t=…` — then every case returns an **equivalent** neutral failure: HTTP **403**, content type **`application/problem+json`**, ProblemDetails `title` = `"This link is expired or unavailable."`, `detail` = `"Request a new confirmation link from the sender."`, equivalent body shape and headers.
2. Given any invalid-state HTTP response from AC1, when its serialized body and headers are inspected, then it reveals **no** tenant, Project, Work, Party, Time Entry, duration, comment, Activity Type, approval state, token existence, expiry reason, or capability state — and contains no token value, derived hash, decoded material, route-specific reason text, `errors` collection, or the unused `RecoveryPath` field.
3. Given a usable token state injected via a test-double loader, when a valid external request is made through the same host, then it produces the **distinguishable** success response (`200 OK` display body / `202 Accepted` submit) — proving the failure-equivalence in AC1 is non-vacuous (the host *can* succeed; all invalid states still collapse to the single 403).
4. Given invalid-link telemetry or diagnostics are emitted, when authorized logs/audit records are inspected, then only correlation ID, timestamp, safe outcome category, and permitted scoped/hash references are present, and token values, decoded material, comments, command bodies, personal data, target names, and raw EventStore envelopes are absent — proven by test and kept green by the diagnostics-privacy fitness lane.
5. Given abuse detection or rate limiting applies (or repeated invalid attempts occur), when a repeated/throttled invalid request is made, then the response remains **externally indistinguishable** from any other invalid-link response (byte-equivalent 403 ProblemDetails, no distinguishing status/headers/body/length) and operational diagnostics remain privacy-safe.
6. Given the change is complete, when the in-scope solution is built and tested, then it compiles clean under `-warnaserror`, all affected test lanes pass, and the existing fitness invariants stay green — exactly one `private static IResult Denied()` and one `Results.Problem(` in the endpoint file, `DiagnosticsPrivacyTests`, and `DependencyDirectionTests` all still pass.

**Current acceptance note (2026-10-10):** In-process valid GET display returns `200` and valid confirm/adjust POST returns `202` only after a `Completed` EventStore status and exact stored-batch readback. Invalid or uncertain outcomes return the shared opaque `403`. The local actor test proves rejection replay and single-use state after recreation. AC3 has in-process acceptance evidence; live Dapr-backed acceptance remains an open release gate. Historical evidence below remains dated evidence.

## Tasks / Subtasks

- [x] Add the in-process HTTP host test capability to the IntegrationTests project (AC: 1, 3, 6)
  - [x] Add `Microsoft.AspNetCore.Mvc.Testing` as a `<PackageVersion>` in `Directory.Packages.props` (central package management — **no inline `<PackageReference Version>`**). Pin to the ASP.NET Core line already used in the repo: **`10.0.9`** (mirrors the EventStore sibling's `Directory.Packages.props` entry). This package transitively brings `Microsoft.AspNetCore.TestHost`.
  - [x] In `tests/Hexalith.Timesheets.IntegrationTests/Hexalith.Timesheets.IntegrationTests.csproj` add a `<PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" />` and a `<ProjectReference Include="..\..\src\Hexalith.Timesheets\Hexalith.Timesheets.csproj" />` (the **web host** project — currently the IntegrationTests project references only Contracts/Projections/Server). This is the first reference from a test project to the host.
  - [x] Make `Program` reachable for `WebApplicationFactory<Program>`: add `public partial class Program { }` to the end of `src/Hexalith.Timesheets/Program.cs` (top-level statements otherwise generate an inaccessible `internal Program`). Prefer this over `InternalsVisibleTo`. This is the **only** production-file edit expected; it changes no runtime behavior.
- [x] Build the HTTP-boundary no-disclosure equivalence test (AC: 1, 2, 3; current in-process valid POST acceptance proven 2026-10-10)
  - [x] Add `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.cs` (suggested name). Stand up a `WebApplicationFactory<Program>` and, in `ConfigureTestServices`, **replace only the data-source seams** so invalid states can be driven deterministically without EventStore/Dapr: register a scripted fake `IMagicLinkConfirmationCapabilityStateLoader` (model it on `UnavailableMagicLinkConfirmationCapabilityStateLoader` + the `MagicLinkCapabilityState.Apply(...)` event-building used in `MagicLinkConfirmationCapabilityWorkflowE2ETests`) and an allowing `ITimesheetsAccessGuard` for the valid contrast. Use `RemoveAll<T>()`-then-add (the kernel uses `TryAdd*`, so the app's registration wins unless removed first). **Do not** weaken or replace any production DI default outside the test host.
  - [x] Drive the full invalid-state matrix over a real `HttpClient` from the factory: **malformed, unknown, expired, used, revoked, unauthorized, cross-tenant, wrong-recipient, wrong-action, stale-catalog, repeated-token** — across all four external routes (`GET/POST confirm`, `GET/POST adjust`). The token is always the `?t=` query value; the **POST submit routes additionally carry a JSON command body** (`ConfirmTimeThroughMagicLink` / `AdjustTimeThroughMagicLink`) — send both (e.g. `client.PostAsJsonAsync($"…/confirm/submit?t={token}", command)`). Mirror the existing service-level matrix shape (the `cases` tuple `foreach` at `MagicLinkConfirmationCapabilityWorkflowE2ETests` lines ~393-402) but assert at HTTP: `response.StatusCode == 403`, `Content-Type == application/problem+json`, and the **same** ProblemDetails `title`/`detail` for every case.
  - [x] Assert **equivalence**, not just per-case correctness: capture each invalid response's `(status, content-type, normalized body, header set)` and assert all invalid cases are mutually equal (e.g. compare against the first case). Normalize any per-request `traceId`/`extensions` injected by default `ProblemDetails` options before comparing, but assert that beyond status/title/detail nothing state-bearing differs.
  - [x] Assert sensitive-field absence on the actual serialized HTTP body (AC2): read `await response.Content.ReadAsStringAsync()` and `ShouldNotContain` the token value, derived hash, `comment`, `token` (Case.Insensitive), party/project/work display names, Activity Type names, durations, approval state, `RecoveryPath`, and any route-specific reason text (reuse the `AssertJsonOmitsCallerAuthority` exemplar in `HostMetadataEndpointTests.cs` lines ~209-233 and the workflow tests' `ShouldNotContain(..., Case.Insensitive)` idiom).
  - [x] Historical 2026-06-22 contrast (AC3): with the scripted loader returning a fresh, usable capability + Time Entry state and the allowing access guard, `GET /confirm` and `GET /adjust` returned `200 OK` with the display body and `POST …/submit` returned `202 Accepted`. This records the original passing test behavior, not current POST acceptance.
  - [x] Current in-process valid POST success contrast (AC3): public submit routes return `202 Accepted` only after EventStore `Completed` plus exact two-event stored-batch readback. Concurrent and replayed use admits one terminal batch; local actor persistence and recreation are covered. Live Dapr-backed acceptance remains a release gate.
  - [x] Cover the two boundary branches that have **no** service-level analogue: the empty/whitespace `t` early-`Denied()` path, and the `{capabilityId}` path-vs-body mismatch `Denied()` on the admin revoke/expire routes (if admin routes are exercised, inject claims via a `TestAuthHandler`/`AddAuthentication().AddScheme(...)` so the trusted `tenant_id`/`party_id` claims are present; otherwise keep scope to the four external routes and note the admin branches as covered structurally by the existing fitness test). — **Empty/whitespace `t` covered executably** by `Empty_magic_link_token_uses_the_same_opaque_boundary_denial`. Admin `{capabilityId}` mismatch kept to **structural** coverage (Open Question #4 default: focus on the four external routes); see Completion Notes.
- [x] Prove privacy-safe diagnostics for invalid links (AC: 4) — see Open Question #2 for the implement-vs-defer decision
  - [x] **Default (recommended):** emit a single privacy-safe structured event at the invalid-link boundary using source-generated `LoggerMessage` that carries **only** correlation ID, timestamp, and `MagicLinkInvalidLinkOutcomeCategory` (plus a permitted scoped/hash reference if one is already available) — keeping the enum **Server-internal** (it must stay out of `Contracts` and out of every external response). Assert via test that the captured log record contains only the allowed fields and none of the forbidden material. Then **extend** `tests/Hexalith.Timesheets.ArchitectureTests/FitnessTests/DiagnosticsPrivacyTests.cs` so the new logging passes its `SensitiveLoggingTerms` scan (line ~7) — verify the category names and any new log message text do **not** collide with a sensitive term (e.g. avoid words like `token`/`comment` in the message template) — and add an assertion that the outcome-category enum is recorded for diagnostics but never serialized to the external surface.
  - [x] **If wiring telemetry pulls in heavy infra or is rejected in review:** instead assert the current invalid-link path emits no sensitive diagnostics and record telemetry-category wiring as an explicit **deferral with rationale** (retro-sanctioned: "waived/deferred with rationale" is allowed; silent omission is not). Do not leave AC4 unaddressed either way. — **Not needed:** the default (telemetry wiring) was implemented; no infra friction, so no deferral.
- [x] Address rate-limit / abuse indistinguishability (AC: 5) — see Open Question #3
  - [x] **Default (recommended):** prove that **repeated** invalid attempts to the same route return byte-identical 403 ProblemDetails (the architecture defines no rate-limiter; introducing one is net-new). Add an assertion that N repeated invalid requests yield equivalent responses with no cumulative state leak and no distinguishing header (e.g. no `Retry-After`/`X-RateLimit-*` that would reveal throttling).
  - [x] **If a rate limiter is introduced** (only on explicit confirmation): the throttled response MUST be shaped identically to `Denied()` (same 403 `application/problem+json` body, no 429, no distinguishing headers) and diagnostics must record only safe outcome categories (`RateLimited`/`RepeatedAttempt`). — **Not introduced** (Open Question #3 default; no explicit confirmation requested). No limiter added.
- [x] Keep the system working end-to-end and verify (AC: 6)
  - [x] Confirm the existing magic-link fitness invariants still pass unchanged: `Magic_link_external_routes_share_one_denial_helper` (exactly one `Denied()` + one `Results.Problem(`), `Magic_link_endpoint_denial_copy_is_opaque`, `Host_maps_narrow_magic_link_confirmation_routes_without_authority_body_fields`, plus `DependencyDirectionTests` and `DiagnosticsPrivacyTests`.
  - [x] `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -m:1 /nr:false`
  - [x] `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build Hexalith.Timesheets.slnx --no-restore -warnaserror -m:1 /nr:false` (expect 0 warnings, 0 errors for in-scope projects; the transitive `Hexalith.PolymorphicSerializations` submodule has 18 pre-existing errors unrelated to this story and is not a member of the `.slnx` — build in-scope projects standalone if the solution build is noisy). — Built the affected projects standalone (`IntegrationTests` + `ArchitectureTests`, which transitively build the host and all in-scope `src` projects): **0 warnings, 0 errors** each.
  - [x] Run the affected lanes individually (do **not** run solution-level `dotnet test`): `Hexalith.Timesheets.IntegrationTests` and `Hexalith.Timesheets.ArchitectureTests` (run others only if touched). If `dotnet test` fails with `System.Net.Sockets.SocketException (13): Permission denied` (VSTest listener in this sandbox), run the built xUnit v3 executable directly (e.g. `DOTNET_CLI_HOME=/tmp/dotnet-cli-home tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net10.0/Hexalith.Timesheets.IntegrationTests`) and record the reason in Debug Log References. The `TestServer` transport is in-memory (no real socket), so the HTTP-boundary tests are expected to run under the direct executable — verify this explicitly. — Ran both lanes via the direct xUnit v3 executable; the in-memory `TestServer` HTTP-boundary tests ran and passed under it (verified).
  - [x] Report **exact, real** test counts (the delta added) in Completion Notes and list **every** changed file (incl. `Directory.Packages.props`, the IntegrationTests `.csproj`, `Program.cs`, the new test file, and any `DiagnosticsPrivacyTests` edit) in the File List.

## Dev Notes

### Source Documents Loaded

- Loaded `{epics_content}` from `_bmad-output/initiative-timesheets/archive-v6/epics.md` (Story 3.7 lines 1277-1300; all Epic 3 stories 3.1-3.6 for cross-story context; FR14 line 63; NFR6 line 95; NFR12 line 107; NFR13 line 109; UX-DR31/DR32 lines 213-215; NFR coverage map lines 259-271).
- Loaded `{architecture_content}` from `_bmad-output/initiative-timesheets/architecture/architecture.md` (Magic-Link Confirmation model; Error Handling Patterns; Observability; API Naming/Response Formats; Test Organization/Framework; Component/API Boundaries; Readiness repair 2026-06-20).
- Loaded previous-story intelligence from `3-6-…`, `3-5-…`, `3-4-…`, `3-3-…`, `3-1-…` story files, `3-6-test-summary.md`, `../../../archive-v6/epic-3-retro-2026-06-19.md`, and `../../../archive-v6/epic-1-retro-2026-06-22.md`.
- Read live source: the magic-link endpoints, `Program.cs`, the server kernel DI, the command service, the denial model + outcome-category enum, the state-loader seam, both existing magic-link test files, the IntegrationTests `.csproj`, and the EventStore sibling's `AdminOpenApiWebApplicationFactory` (reference pattern only).
- Standards: `Hexalith.AI.Tools/CLAUDE.md` (testing, C#, CPM, commits) and `hexalith-llm-instructions.md`.

### Epic And Story Context

- Epic 3 ("External Contributor Confirmation") delivers API-only external submission and **no-disclosure Magic-Link Confirmation**. Stories 3.1-3.6 built the behavior; **Story 3.7 is the proof story** — it lifts the existing service-level no-disclosure guarantees to the actual HTTP routes external contributors hit. [Source: `epics.md#Epic-3` lines 1059-1061; `#Story-3-7` lines 1277-1300]
- This is the planned home of two tracked Epic 3 follow-ups, explicitly rehomed here (not Epic 5): the HTTP-boundary equivalence test and the invalid-link telemetry outcome categories. [Source: `../../../archive-v6/epic-3-retro-2026-06-19.md` Action Items; `../../../archive-v6/epic-1-retro-2026-06-22.md`; `3-6-…md` Completion Notes; `3-6-test-summary.md` "HTTP-boundary `WebApplicationFactory` proof is owned by Story 3.7"]
- Story 3.6 (the hard prerequisite) is `done`. Requirements realized here: **FR14** (single-use scoped expiring magic links; invalid/expired/used reveal nothing), **NFR6** (no-disclosure), **NFR12** (privacy-safe logging). **NFR13** (WCAG/FrontComposer) is a traceability tag only — see Scope Boundaries. [Source: `epics.md#Story-3-7` line 1279]

### Scope Boundaries (read before writing code)

- **In scope:** executable HTTP-boundary tests that prove the four external magic-link routes return an equivalent neutral 403 ProblemDetails for the full invalid-state matrix; sensitive-field absence on the real HTTP body; a non-vacuous success contrast via a test-double loader; privacy-safe invalid-link diagnostics (AC4 default = wire the existing outcome-category enum into a single safe log + extend the privacy fitness test); repeated-attempt indistinguishability (AC5). Plus the minimal infra to make in-process HTTP tests possible (CPM package, host ProjectReference, `public partial class Program`).
- **Out of scope:** **Do NOT** change the no-disclosure mechanism, the `Denied()` helper, the denial copy, the routes, the command service decision logic, or any fail-closed default. The behavior is built and stable — this story **asserts** it, it does not redesign it. **Do NOT** scaffold a Blazor/FrontComposer UI: there is no Timesheets UI project; the external failure is a ProblemDetails JSON response, so NFR13's WCAG/component aspect stays deferred (consistent with Epic 3 retro Key Learning #6 and the Story 3.4 follow-up). **Do NOT** wire the live token-hash projection/runtime topology (that is a later runtime story) — fake the loader instead. **Do NOT** introduce a rate limiter unless explicitly confirmed (Open Question #3).
- **Do NOT** modify any sibling submodule (`Hexalith.EventStore`, `Hexalith.FrontComposer`, `Hexalith.Tenants`, `Hexalith.Parties`, `Hexalith.Projects`, `Hexalith.Conversations`) — the EventStore `AdminOpenApiWebApplicationFactory` is a **read-only reference pattern**.

### Current Code State To Extend (verified against source)

The no-disclosure surface is fully built. Assert against it exactly:

- **Routes** — `src/Hexalith.Timesheets/Endpoints/MagicLinks/MagicLinkConfirmationCapabilityEndpoints.cs`, entry `MapTimesheetsMagicLinkConfirmationCapabilityEndpoints(this IEndpointRouteBuilder)`:
  - Internal (claims-gated, group `/api/timesheets/magic-links/confirmation-capabilities`): `POST /` (issue → 202 `MagicLinkIssueResponse`), `POST /{capabilityId}/revoke` (202), `POST /{capabilityId}/expire` (202).
  - **External (the no-disclosure boundary, token via `?t=` query):** `GET /api/timesheets/magic-links/confirm` (200 `MagicLinkConfirmationDisplayResponse` | 403), `POST /api/timesheets/magic-links/confirm/submit` (202 | 403), `GET /api/timesheets/magic-links/adjust` (200 `MagicLinkAdjustmentDisplayResponse` | 403), `POST /api/timesheets/magic-links/adjust/submit` (202 | 403).
- **Neutral failure (the single artifact under test)** — one shared helper at lines 263-267:
  ```csharp
  private static IResult Denied()
      => Results.Problem(
          title: MagicLinkInvalidLinkDenial.Default.Title,
          detail: MagicLinkInvalidLinkDenial.Default.Detail,
          statusCode: StatusCodes.Status403Forbidden);
  ```
  → HTTP **403**, `application/problem+json`, RFC 7807 body. Display routes return `Denied()` when the service returns `null`; submit routes when `result.WasDispatched == false`; both also `Denied()` on blank `t`. [Source: endpoint lines 121-258]
- **Denial copy** — `src/Hexalith.Timesheets.Contracts/Models/MagicLinks/MagicLinkInvalidLinkDenial.cs` declares `public const string DefaultTitle = "This link is expired or unavailable.";` and `public const string DefaultDetail = "Request a new confirmation link from the sender.";` with `Default = new(DefaultTitle, DefaultDetail, DefaultDetail)` (so `Default.Title`/`Default.Detail` resolve to those constants — grep for `DefaultTitle`/`DefaultDetail`, not for a `Title =` assignment). The record's third positional field `RecoveryPath` duplicates `Detail` and is **not emitted** — assert it is absent from the body (opportunistic close of Story 3.5 follow-up #4).
- **Outcome categories (internal audit only)** — `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkInvalidLinkOutcomeCategory.cs` enum: `Unknown, Malformed, UnknownCapability, HashMismatch, Expired, Revoked, Used, TenantMismatch, WrongRecipient, WrongAction, WrongScope, StaleCatalog, Unauthorized, RateLimited, RepeatedAttempt`. **Defined but never yet recorded in telemetry** — AC4 default wires it for the first time (Server-internal only). [Source: Story 3.5 follow-up #3; Epic 3 retro Observability]
- **The seam to fake** — `IMagicLinkConfirmationCapabilityStateLoader` (`LoadTokenStateAsync(t, ct) → MagicLinkEndpointTokenState(CapabilityState, TimeEntryState, ActivityTypeCatalog)`, `LoadCapabilityAsync`, `LoadActivityTypeCatalogAsync`). Default registration is `EventStoreMagicLinkConfirmationCapabilityStateLoader` (Scoped, `ServiceCollectionExtensions` line 47). `UnavailableMagicLinkConfirmationCapabilityStateLoader` is a ready-made fail-closed model. [Source: `MagicLinkEndpointTokenState.cs`, `ServiceCollectionExtensions.cs`]
- **Host composition** — `src/Hexalith.Timesheets/Program.cs` (top-level): `AddTimesheetsServiceDefaults()`, `AddTimesheetsServerKernel()`, `AddHttpContextAccessor()`, `Replace(... HttpContextTimesheetsTrustedContextAccessor)`, `AddSingleton(TimeProvider.System)`, then maps default + external-contribution + magic-link endpoints. No `AddEventStoreDomainService()` — the host boots without Dapr/EventStore, so `WebApplicationFactory<Program>` is viable.

### In-Process HTTP Host — How To Build It (this is the net-new capability)

There is **no** `WebApplicationFactory`/`TestServer`/`HttpClient` anywhere in the Timesheets test tree today. The existing `MagicLinkConfirmationCapabilityEndpointTests` are **source-text** assertions (`File.ReadAllText` + `ShouldContain`); the workflow E2E tests call the **service methods directly**. Neither exercises HTTP, routing, claims, or `Results.Problem` serialization. Story 3.7 is the first true over-the-wire test. [Source: both magic-link test files; `3-6-test-summary.md`]

- **Recommended approach:** `WebApplicationFactory<Program>` against the real `Program.cs`, with `builder.ConfigureTestServices(...)` to (a) `RemoveAll<IMagicLinkConfirmationCapabilityStateLoader>()` and add a scripted in-memory fake driving each invalid/valid state, and (b) `RemoveAll<ITimesheetsAccessGuard>()` and add an allowing guard for the valid-display contrast. This exercises the **real composed host** — real endpoint mapping, real `Denied()`, real ProblemDetails serialization, real middleware — which is exactly the verification-depth the Epic 1 retro demands (prove the real service is used, not a hand-rolled mini-host). Requires the `public partial class Program { }` shim.
- **Default DI is fully fail-closed:** `DenyAllTimesheetsAuthorizationGate` + `DenyAll*` validators (lines 61-67) + the `EventStore*` loader with no real EventStore mean an *un-overridden* `WebApplicationFactory<Program>` returns **403 Denied for nearly every magic-link request**. That alone proves uniform no-disclosure, but to prove the valid-vs-invalid contrast (AC3) you must override the loader/guard seams as above.
- **Reference pattern (read-only, in `Hexalith.EventStore` submodule):** `tests/Hexalith.EventStore.Admin.Server.Tests/OpenApi/AdminOpenApiWebApplicationFactory.cs` — `sealed … : IAsyncLifetime`, `WebApplication.CreateBuilder()` + `builder.WebHost.UseTestServer()`, swaps Dapr-backed services with `Substitute.For<…>()`, exposes a test `HttpClient`, and injects claims via a `TestAuthHandler` (`AddScheme<AuthenticationSchemeOptions, TestAuthHandler>`). Use this shape as the fallback if `WebApplicationFactory<Program>` has boot friction with `AddTimesheetsServiceDefaults()` telemetry; if so, a builder-based fixture that maps only `MapTimesheetsMagicLinkConfirmationCapabilityEndpoints()` is acceptable but is a weaker proof — prefer the real `Program`.
- **Reuse existing test doubles** from `MagicLinkConfirmationCapabilityWorkflowE2ETests.cs`: `RecordingAccessGuard : ITimesheetsAccessGuard` (lines ~613-661) and `DeterministicTokenGenerator : IMagicLinkTokenGenerator` (lines ~663-684; `DeriveHash` throws for `"malformed-token"`, returns `"hash-only"` for `"opaque-once"`, `"different-hash"` otherwise). Build capability/Time Entry states by applying events (`MagicLinkCapabilityState.Apply(...)`), exactly as that file's `IssuedState`/`RecordedExternalState` helpers do. No shared base class/fixture exists — helpers are private static methods per test class.
- **No-disclosure JSON assertion exemplar:** `tests/Hexalith.Timesheets.IntegrationTests/HostMetadataEndpointTests.cs` `AssertJsonOmitsCallerAuthority` (lines ~209-233). The workflow tests' idiom: serialize with `new JsonSerializerOptions(JsonSerializerDefaults.Web)` then `json.ShouldNotContain("token", Case.Insensitive)` etc. — apply the same to `await response.Content.ReadAsStringAsync()`.

### Previous Story Intelligence

- **Epic 1 retro (most recent, mandatory lessons):**
  - **File-List honesty is the #1 recurring failure** (caught again in 1.10 and 1.11 reviews). List every changed file — `Directory.Packages.props`, the `.csproj`, `Program.cs`, the new test(s), the fitness edit — and report **exact** test counts, not stale guesses.
  - **"Story-complete is not launch-ready."** Story 3.3 marked a dead-stub display path `[x]` (CRITICAL at review). This very story exists because Story 3.5's checkbox overstated completion. Prove behavior **executes** at HTTP; a green checkbox is not proof.
  - **Verification depth:** tests must drive the **real** composed surface, not a shape. That is why the recommended host is `WebApplicationFactory<Program>` over the real `Program.cs`.
  - **Light port for transitive conflicts:** if adding the host ProjectReference drags a conflicting closure that breaks `-warnaserror`, isolate via the test-host package (which the Web SDK already provides transitively) and mock infra-backed services rather than booting real infra.
- **Epic 3 retro:**
  - **No-disclosure is a behavior MATRIX**, not one error message: assert status, content-type, ProblemDetails title+detail, header set, body/length equivalence, AND no dispatch side-effect across the whole invalid set (Key Learning #2; Story 3.5 AC5 "compare structurally, not only semantically").
  - **A fail-closed unavailable loader is safer than a fake persisted lookup** (Key Learning #3): use test doubles only inside the test host, never in production DI.
  - **HTTP-boundary tests are still needed; service tests are not a substitute** (Key Learning #4) — literally this story.
  - **Metadata UI descriptors ≠ accessibility tests** (Key Learning #6): do not scaffold UI for NFR13.
- **Story 3.6 caveat (decisive):** the token-hash index has **no live `IDomainProjectionHandler` wiring** in the running topology — the live host resolves an **empty** index, so a real valid token will not resolve end-to-end yet. Design the HTTP tests to **not** depend on a populated live index: drive valid/invalid states through a faked `IMagicLinkConfirmationCapabilityStateLoader`. [Source: `3-6-…md` review "Verified observations carried forward"; `3-6-test-summary.md` Notes]
- **Story 3.5 inherited follow-ups to close here:** #2 HTTP-boundary equivalence tests (close it); #3 wire outcome-category telemetry (AC4 default closes it, or defer with rationale); #4 `RecoveryPath` is never emitted (assert its absence in the body).

### Architecture & Testing Constraints

- **Framework:** xUnit v3 `3.2.2` · Shouldly `4.3.0` · NSubstitute `6.0.0-rc.1` · coverlet.collector `10.0.1` · Microsoft.NET.Test.Sdk `18.6.0` · `xunit.runner.visualstudio` `3.1.5`. New: `Microsoft.AspNetCore.Mvc.Testing` `10.0.9` (CPM). [Source: `Directory.Packages.props`; EventStore sibling props; `../../../../../CLAUDE.md` Testing Standards]
- **Target:** `net10.0` (inherited from `Directory.Build.props`); C# 14; nullable + implicit usings; file-scoped namespaces; Allman braces; `_camelCase` private fields; `Async` suffix; `.ConfigureAwait(false)` on awaited production calls; warnings-as-errors; XML docs on public/protected/internal members. SDK pinned `../../../../../global.json` `10.0.301`. [Source: `../../../../../CLAUDE.md` C# Coding Standards]
- **CPM only** — no inline `<PackageReference Version>`; add versions to `Directory.Packages.props`. **`.slnx` only** (never `.sln`). **Run test projects individually**; `.slnx` is for restore/build only. xUnit v3 cancellation: `TestContext.Current.CancellationToken`. [Source: `../../../../../CLAUDE.md` Build/Testing]
- **Test method naming:** the IntegrationTests project uses `Snake_case_describes_behavior` (e.g. `Invalid_magic_link_confirmation_and_adjustment_workflows_return_no_external_disclosure`). Match the **local file convention** (snake_case) even though `../../../../../CLAUDE.md` states PascalCase — both exist in-repo and the IntegrationTests files are uniformly snake_case.
- **NFR12 logging:** use source-generated `LoggerMessage`; log only correlation ID, timestamp, safe outcome category, hashed/scoped refs. Never log tokens, derived hashes (where disallowed), decoded material, comments, command bodies, event payloads, personal data, Party/Project/Work names, raw claims, or EventStore envelopes. `DiagnosticsPrivacyTests.cs` scans `src/**/*.cs` log lines against `SensitiveLoggingTerms` — any added logging must pass it (extend the fitness test if you add a new safe term/path). [Source: `architecture.md#Observability`; `DiagnosticsPrivacyTests.cs`]
- **API conventions:** minimal APIs (not controllers); transport errors via `Results.Problem(...)` → `application/problem+json`; no `TypedResults`/`Results.Forbid`/custom ProblemDetails factory in the host. No token-inspection/browse/debug endpoint may be added. [Source: `architecture.md#API Response Formats`; endpoint source]
- **Build commands (sandbox):** `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -m:1 /nr:false`; build `--no-restore -warnaserror -m:1 /nr:false`. `dotnet test` may fail `SocketException (13): Permission denied` → run the built xUnit v3 executable directly (TestServer is in-memory, so HTTP tests run under the direct executable — verify). The full `.slnx` build surfaces 18 pre-existing `Hexalith.PolymorphicSerializations` submodule errors (not a `.slnx` member, not this story's regression) — build in-scope projects standalone to confirm 0/0. [Source: every Epic 1 story Debug Log; README Build and Test]

### Anti-Patterns To Prevent

- Do NOT change the `Denied()` helper, denial copy, routes, or command-service logic — assert the existing behavior; keep exactly **one** `Denied()` and **one** `Results.Problem(` in the endpoint file (the fitness test enforces this).
- Do NOT replace/weaken any production DI default; override seams **only** inside the test host's `ConfigureTestServices`.
- Do NOT fabricate a persisted authority or wire the live projection topology to force a happy path — a fail-closed unavailable loader is safer than a fake persisted lookup; drive states through a test-double loader.
- Do NOT let any externally observable channel distinguish failure categories — status, headers, content type, body, body length, or timing must be equivalent across all invalid cases (incl. rate-limited/repeated).
- Do NOT add a 429 or `Retry-After`/`X-RateLimit-*` header for throttling (would leak that throttling occurred); a throttled response must look like any other `Denied()`.
- Do NOT log/persist tokens, derived hashes (where disallowed), decoded material, comments, command bodies, personal data, target names, raw claims, or EventStore envelopes; keep `MagicLinkInvalidLinkOutcomeCategory` Server-internal and out of every external response.
- Do NOT scaffold a UI for NFR13; do NOT add inline package versions; do NOT create `.sln`; do NOT modify sibling submodules; do NOT init nested submodules.
- Do NOT overstate completion: every claimed equivalence must be a passing HTTP-level assertion; report exact test counts and a complete File List.

## Project Structure Notes

- New test file: `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.cs` (the architecture's `Hexalith.Timesheets.Security.Tests` project does **not** exist on disk; the existing magic-link endpoint/workflow tests already live in IntegrationTests, so this is the correct home — do not create a new project).
- Modified: `tests/Hexalith.Timesheets.IntegrationTests/Hexalith.Timesheets.IntegrationTests.csproj` (+ `Mvc.Testing` PackageReference, + host ProjectReference); `Directory.Packages.props` (+ `Microsoft.AspNetCore.Mvc.Testing` `10.0.9`); `src/Hexalith.Timesheets/Program.cs` (+ `public partial class Program { }`).
- Conditionally modified (AC4 default): `src/Hexalith.Timesheets/Endpoints/MagicLinks/MagicLinkConfirmationCapabilityEndpoints.cs` and/or a Server diagnostics helper (privacy-safe outcome-category logging) + `tests/Hexalith.Timesheets.ArchitectureTests/FitnessTests/DiagnosticsPrivacyTests.cs` (extend assertions). If telemetry is deferred (Open Question #2), no production change is needed beyond the `Program.cs` shim.
- No `.slnx` change expected (no new project). If a project is added, register it in `Hexalith.Timesheets.slnx` and honor CPM/warnings-as-errors.
- QA test-summary (created later by `bmad-qa-generate-e2e-tests`, not this story): `_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tests/3-7-test-summary.md`.

## References

- [Source: `_bmad-output/initiative-timesheets/archive-v6/epics.md#Story-3-7-Prove-Magic-Link-No-Disclosure-at-the-HTTP-Boundary` (lines 1277-1300 — the 3 AC blocks; Requirements FR14/NFR6/NFR12/NFR13)]
- [Source: `_bmad-output/initiative-timesheets/archive-v6/epics.md` FR14 (line 63), NFR6 (95), NFR12 (107), NFR13 (109); UX-DR31/DR32 (213-215); NFR coverage map (259-271)]
- [Source: `_bmad-output/initiative-timesheets/architecture/architecture.md#Magic-Link Confirmation` and `#Error Handling Patterns` (same no-disclosure response; full invalid-state set)]
- [Source: `_bmad-output/initiative-timesheets/architecture/architecture.md#Observability` and `#Good Examples` (NFR12: log only correlation id, tenant scope hash, outcome category; never tokens/comments/payloads)]
- [Source: `_bmad-output/initiative-timesheets/architecture/architecture.md#API Response Formats` / `#API Naming Conventions` / `#Test Organization` / `#Testing Framework` (ProblemDetails; minimal APIs; magic-link abuse tests; integration-test home)]
- [Source: `_bmad-output/initiative-timesheets/archive-v6/3-6-implement-eventstore-backed-magic-link-state-loading.md` (loader seam; empty-live-index caveat; baseline patterns)]
- [Source: `_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tests/3-6-test-summary.md` ("HTTP-boundary `WebApplicationFactory` proof is owned by Story 3.7"; "lift the loader equivalence proofs to the HTTP boundary")]
- [Source: `_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/story-reject-invalid-confirmation-links-without-resource-disclosure-plan.md` (AC5 structural-comparison standard; follow-ups #2 HTTP tests, #3 telemetry, #4 RecoveryPath)]
- [Source: `_bmad-output/implementation-artifacts/3-3-…md` and `3-4-…md` (state-loader seam introduction; dead-stub-marked-done lesson; `additionalProperties:false` fail-closed binding)]
- [Source: `_bmad-output/initiative-timesheets/archive-v6/epic-3-retro-2026-06-19.md` (no-disclosure matrix; fail-closed-loader-over-fake; HTTP tests still needed; UI ≠ accessibility)]
- [Source: `_bmad-output/initiative-timesheets/archive-v6/epic-1-retro-2026-06-22.md` (File-List honesty; story-complete ≠ launch-ready; verification depth; light-port pattern; sandbox xUnit fallback)]
- [Source: `src/Hexalith.Timesheets/Endpoints/MagicLinks/MagicLinkConfirmationCapabilityEndpoints.cs` (routes; `Denied()` lines 263-267)]
- [Source: `src/Hexalith.Timesheets/Program.cs` (host composition; needs `public partial class Program`)]
- [Source: `src/Hexalith.Timesheets.Contracts/Models/MagicLinks/MagicLinkInvalidLinkDenial.cs` (denial copy; unused RecoveryPath)]
- [Source: `src/Hexalith.Timesheets.Server/MagicLinks/MagicLinkInvalidLinkOutcomeCategory.cs` (internal outcome categories; not yet recorded)]
- [Source: `src/Hexalith.Timesheets.Server/MagicLinks/IMagicLinkConfirmationCapabilityStateLoader.cs`, `MagicLinkEndpointTokenState.cs`, `UnavailableMagicLinkConfirmationCapabilityStateLoader.cs` (seam to fake)]
- [Source: `src/Hexalith.Timesheets.Server/Runtime/ServiceCollectionExtensions.cs` (kernel DI; fail-closed defaults; TryAdd registration)]
- [Source: `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationCapabilityWorkflowE2ETests.cs` (invalid-state matrix shape; `RecordingAccessGuard`; `DeterministicTokenGenerator`; JSON no-disclosure idiom)]
- [Source: `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationCapabilityEndpointTests.cs` (source-text tests to keep + the fitness invariants)]
- [Source: `tests/Hexalith.Timesheets.IntegrationTests/HostMetadataEndpointTests.cs` (lines ~209-233 `AssertJsonOmitsCallerAuthority` exemplar)]
- [Source: `tests/Hexalith.Timesheets.IntegrationTests/Hexalith.Timesheets.IntegrationTests.csproj` (current references; must add host + Mvc.Testing)]
- [Source: `tests/Hexalith.Timesheets.ArchitectureTests/FitnessTests/DiagnosticsPrivacyTests.cs` (NFR12 guard to keep green / extend)]
- [Source: `Directory.Packages.props` (add Mvc.Testing 10.0.9); `Hexalith.EventStore/Directory.Packages.props` (version source)]
- [Source: `Hexalith.EventStore/tests/Hexalith.EventStore.Admin.Server.Tests/OpenApi/AdminOpenApiWebApplicationFactory.cs` (read-only in-process-host reference pattern)]
- [Source: `Hexalith.AI.Tools/CLAUDE.md` (Testing Standards; C# Coding Standards; CPM; Conventional Commits)]

## Open Questions

These carry sensible defaults so implementation is not blocked.

1. **Host construction:** default — `WebApplicationFactory<Program>` against the real `Program.cs` (+ `public partial class Program` shim), overriding only the loader/access-guard seams in `ConfigureTestServices`. Fallback if `AddTimesheetsServiceDefaults()` telemetry blocks boot — a builder-based `UseTestServer()` fixture mapping only the magic-link endpoints (weaker proof; record the deviation). Confirm the architect accepts the real-`Program` approach.
2. **Invalid-link telemetry (AC4):** default — implement a single privacy-safe source-gen `LoggerMessage` recording only `{correlationId, timestamp, MagicLinkInvalidLinkOutcomeCategory, permitted scoped/hash ref}` (enum kept Server-internal), prove it by test, and extend `DiagnosticsPrivacyTests`. Alternative — assert no current sensitive diagnostics and defer category wiring with explicit rationale. Confirm whether telemetry wiring is in-scope now or deferred.
3. **Rate limiting / abuse (AC5):** default — prove repeated-attempt indistinguishability only (no limiter introduced; architecture defines none). If a limiter is wanted, it is net-new and must return the identical 403 ProblemDetails with no distinguishing headers — confirm before introducing.
4. **Admin routes (issue/revoke/expire):** default — focus executable tests on the four **external** routes (the no-disclosure boundary "external contributors actually hit"); cover the admin `{capabilityId}` mismatch branch only if a `TestAuthHandler` is added for claims, otherwise rely on the existing structural fitness coverage. Confirm whether admin-route HTTP coverage is required here.

## Dev Agent Record

### Agent Model Used

claude-opus-4-8[1m] (Claude Opus 4.8, 1M context) — dev attempt 3. The
implementation and targeted tests were landed by a prior codex attempt (attempt
2) that stopped before finalizing; this attempt verified the build and full test
lanes, confirmed every AC and fitness invariant, and completed the story
bookkeeping.

### Debug Log References

- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet restore Hexalith.Timesheets.slnx -m:1 /nr:false` → restore succeeded.
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build tests/Hexalith.Timesheets.IntegrationTests/Hexalith.Timesheets.IntegrationTests.csproj --no-restore -warnaserror -m:1 /nr:false` → **0 Warning(s), 0 Error(s)** (transitively builds the host `Hexalith.Timesheets` with the `Program.cs` shim + endpoint diagnostics).
- `DOTNET_CLI_HOME=/tmp/dotnet-cli-home dotnet build tests/Hexalith.Timesheets.ArchitectureTests/Hexalith.Timesheets.ArchitectureTests.csproj --no-restore -warnaserror -m:1 /nr:false` → **0 Warning(s), 0 Error(s)**.
- `dotnet test` was **not** used (the story documents the sandbox VSTest `SocketException (13): Permission denied`). Ran the built xUnit v3 executables directly instead:
  - `tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net10.0/Hexalith.Timesheets.IntegrationTests` → Total **75**, Failed 0, Skipped 3 (pre-existing infra/perf lanes). The **9** in-memory `TestServer` HTTP-boundary tests ran and passed under the direct executable (verified: `-method "*MagicLinkConfirmationHttpBoundaryTests*"` → Total 9, Failed 0).
  - `tests/Hexalith.Timesheets.ArchitectureTests/bin/Debug/net10.0/Hexalith.Timesheets.ArchitectureTests` → Total **28**, Failed 0, Skipped 0.
- Did not run the full-solution `dotnet build Hexalith.Timesheets.slnx` (the 18 pre-existing `Hexalith.PolymorphicSerializations` submodule errors are documented as unrelated and out of `.slnx`); built the affected in-scope projects standalone at 0/0 instead.

### Completion Notes List

- **AC1 (equivalent neutral 403 at the HTTP boundary)** — `Invalid_magic_link_http_boundary_responses_are_equivalent_and_opaque` drives the full 11-case invalid matrix (malformed, unknown, expired, used, revoked, unauthorized, cross-tenant, wrong-recipient, wrong-action, stale-catalog, repeated-token) × all 4 external routes (GET/POST confirm, GET/POST adjust) = 44 real `HttpClient` requests through `WebApplicationFactory<Program>`. Every case asserts 403 + `application/problem+json` + ProblemDetails title `"This link is expired or unavailable."` / detail `"Request a new confirmation link from the sender."`, then asserts mutual equivalence of `(status, content-type, normalized body, header set)` against the first capture (normalizing per-request `traceId`).
- **AC2 (no disclosure)** — `AssertSensitiveMaterialAbsent` runs `ShouldNotContain(Case.Insensitive)` over the real serialized body for the token value, derived hash, `comment`, `token`, party/project/work refs, Activity Type label (`Delivery`), duration (`60`/`durationMinutes`), approval state (`Draft`), every route-specific reason term, and the unused `RecoveryPath` field; also asserts `errors` and `recoveryPath`/`RecoveryPath` keys are absent from the ProblemDetails object.
- **AC3 (non-vacuous success contrast)** — `Valid_magic_link_http_boundary_requests_are_distinguishable_from_invalid_denials` drives a scripted usable capability + Time Entry state through the same host: GET confirm/adjust → **200 OK** with display bodies (asserts `DurationMinutes == 60`, `ActivityTypeLabel == "Delivery"`, editable/read-only field sets), POST confirm/adjust submit → **202 Accepted**. Proves the host *can* succeed, so the uniform 403 is a real collapse, not a dead host. Loader is faked because the live token-hash index has no live projection wiring yet (Story 3.6 caveat).
- **AC4 (privacy-safe diagnostics)** — implemented the default: a source-generated `LoggerMessage` (`LogExternalLinkDenial`, EventId 37001) emitted via `DeniedWithDiagnostics` at every invalid-link boundary, carrying only `{CorrelationId (TraceIdentifier), TimestampUtc, MagicLinkInvalidLinkOutcomeCategory}`. The enum stays Server-internal. `Invalid_magic_link_http_boundary_emits_no_timesheets_sensitive_diagnostics` captures log records via a custom `ILoggerProvider` and asserts the category is recorded (`Category=Unknown`) while no token/hash/sensitive material appears. New fitness test `Magic_link_invalid_outcome_category_stays_server_internal_and_off_the_external_contract` asserts the endpoint records the enum + the contract layer never references it; the existing `Source_logging_does_not_include_sensitive_payload_or_identifier_material` scan stays green (message template avoids every `SensitiveLoggingTerms` entry).
- **AC5 (rate-limit / abuse indistinguishability)** — `Repeated_invalid_magic_link_attempts_are_byte_equivalent_without_throttling_headers` issues 3 repeated invalid requests and asserts byte-identical raw bodies + identical header sets, and that no `Retry-After` / `X-RateLimit-*` header appears. No rate limiter was introduced (Open Question #3 default; none requested).
- **AC6 (system stays green)** — both affected lanes pass; the named fitness invariants are all green: `Magic_link_external_routes_share_one_denial_helper` still sees exactly one `private static IResult Denied()` and one `Results.Problem(` (the new `DeniedWithDiagnostics` helper delegates to `Denied()` instead of duplicating `Results.Problem(`), `Magic_link_endpoint_denial_copy_is_opaque`, `Host_maps_narrow_magic_link_confirmation_routes_without_authority_body_fields`, `DependencyDirectionTests`, and `DiagnosticsPrivacyTests` all pass.
- **Boundary branches** — empty/whitespace `t` early-`Denied()` is covered executably (`Empty_magic_link_token_uses_the_same_opaque_boundary_denial`, `?t=%20%20`). The admin `{capabilityId}` path-vs-body mismatch branch was **not** lifted to an executable HTTP test (Open Question #4 default: scope to the four external no-disclosure routes external contributors hit); it remains covered structurally by the existing endpoint fitness test, as the story permits.
- **Open Questions** — resolved with the documented defaults: #1 real `WebApplicationFactory<Program>` over the real `Program.cs` (no boot friction); #2 telemetry wired now (no infra friction → no deferral); #3 no rate limiter; #4 external routes only, admin branch structural.
- **Exact test deltas:** IntegrationTests **+9** (new `MagicLinkConfirmationHttpBoundaryTests`: 75 total now, 0 failed, 3 pre-existing skips); ArchitectureTests **+1** (new `DiagnosticsPrivacyTests` fact: 28 total now, 0 failed). Total new tests this story: **10**. (Counts corrected during code review 2026-06-22 — the new HTTP-boundary class contains 9 `[Fact]` methods, not 5; verified by running the built xUnit v3 executables.)

### File List

- `Directory.Packages.props` (modified) — add `Microsoft.AspNetCore.Mvc.Testing` `10.0.9` PackageVersion (CPM).
- `src/Hexalith.Timesheets/Program.cs` (modified) — add `public partial class Program { }` shim for `WebApplicationFactory<Program>` (no runtime behavior change).
- `src/Hexalith.Timesheets/Endpoints/MagicLinks/MagicLinkConfirmationCapabilityEndpoints.cs` (modified) — class made `partial`; add `DeniedWithDiagnostics(...)` + source-generated `LogExternalLinkDenial` `LoggerMessage`; route every invalid-link branch through it (still delegates to the single `Denied()` / single `Results.Problem(`).
- `tests/Hexalith.Timesheets.IntegrationTests/Hexalith.Timesheets.IntegrationTests.csproj` (modified) — add `Microsoft.AspNetCore.Mvc.Testing` PackageReference + first host `ProjectReference` to `Hexalith.Timesheets`.
- `tests/Hexalith.Timesheets.IntegrationTests/MagicLinkConfirmationHttpBoundaryTests.cs` (added) — the in-process HTTP-boundary no-disclosure proof (5 tests + scripted loader/access-guard/read-model/time/claims doubles + capturing logger provider).
- `tests/Hexalith.Timesheets.ArchitectureTests/FitnessTests/DiagnosticsPrivacyTests.cs` (modified) — add `Magic_link_invalid_outcome_category_stays_server_internal_and_off_the_external_contract` fitness fact.
- `_bmad-output/initiative-timesheets/tickets/epic-external-contributor-confirmation/tickets/story-prove-magic-link-no-disclosure-at-the-http-boundary-plan.md` (modified) — task checkboxes, Dev Agent Record, Change Log, Status → review.
- `_bmad-output/initiative-timesheets/archive-v6/sprint-status.yaml` (modified) — `3-7-…` status → in-progress → review.

## Senior Developer Review (AI)

**Reviewer:** Jerome · **Date:** 2026-06-22 · **Outcome:** Approved (auto-fix applied)

Adversarial review of the committed implementation (`52f554e`) against the baseline (`740cc54`). Every Acceptance Criterion was verified against the running surface, not just the checkboxes: the affected lanes were rebuilt under `-warnaserror` (0 warnings / 0 errors) and executed via the direct xUnit v3 executables (`dotnet test` is blocked by the sandbox `SocketException`).

**Verification evidence (re-run during review):**

- Build: `IntegrationTests` and `ArchitectureTests` both **0 Warning(s), 0 Error(s)** under `-warnaserror`.
- `IntegrationTests` lane → Total **75**, Failed 0, Skipped 3 (pre-existing infra/perf lanes). The new `MagicLinkConfirmationHttpBoundaryTests` class → Total **9**, Failed 0.
- `ArchitectureTests` lane → Total **28**, Failed 0.
- Named fitness invariants confirmed green individually: `Magic_link_external_routes_share_one_denial_helper`, `Magic_link_endpoint_denial_copy_is_opaque`, `Host_maps_narrow_magic_link_confirmation_routes_without_authority_body_fields` (3/3), and `DependencyDirectionTests` (6/6). The endpoint file still holds exactly one `private static IResult Denied()` and one `Results.Problem(` (`DeniedWithDiagnostics` delegates to `Denied()`).
- All six ACs verified implemented and executing at the HTTP boundary (AC1 equivalent 403 over the 11-case matrix × 4 routes; AC2 sensitive-field absence on the real body; AC3 non-vacuous 200/202 success contrast; AC4 Server-internal outcome-category diagnostics + extended privacy fitness test; AC5 repeated-attempt byte-equivalence without throttling headers; AC6 lanes + invariants green).

**Findings & resolution:**

- 🟡 **MEDIUM (fixed): Sibling submodule `Hexalith.Tenants` was modified.** Commit `52f554e` bumped the `Hexalith.Tenants` gitlink `2012fb9 → fc1b40c`, violating the story's explicit "Do NOT modify any sibling submodule" constraint, omitted from the File List, and contradicting the commit message ("ensure no production code changes"). The bump is unreferenced by the Timesheets build graph (no `.csproj`/`.slnx` reference, no `using`), confirming it was an incidental `git add` with zero build impact. **Resolved:** submodule pointer reverted to baseline `2012fb9` and staged.
- 🟡 **MEDIUM (fixed): Inaccurate test counts in Debug Log References & Completion Notes.** Reported "IntegrationTests +5 / 71 total / 6 new tests"; reality is **+9 / 75 total / 10 new tests** (the new class has 9 `[Fact]` methods). This is the Epic 1 retro's #1 recurring failure (test-count honesty). **Resolved:** counts corrected in this story file.
- 🟢 **LOW (noted, not changed): `AssertSensitiveMaterialAbsent` scans the raw body (incl. the non-deterministic `traceId`) for the bare substring `"60"`.** A trace identifier containing `60` would spuriously fail the assertion. Currently passing; left as-is to avoid masking real leaks — flagged for hardening if it ever flakes.
- 🟢 **LOW (noted): Commit message for `52f554e` states "ensure no production code changes" but the commit legitimately changes production code** (`MagicLinkConfirmationCapabilityEndpoints.cs`, `Program.cs`) per the AC4 default. Message wording only; the changes themselves are in scope and documented in the File List.

No CRITICAL or HIGH issues. With the two MEDIUM items fixed, status advanced to **done**.

## Change Log

| Date | Change |
| ---- | ------ |
| 2026-06-22 | Senior Developer Review (AI): adversarial review with re-run build/test evidence (IntegrationTests 75/0/3, boundary class 9/0; ArchitectureTests 28/0; all named fitness invariants green). Fixed 2 MEDIUM findings — reverted the out-of-scope `Hexalith.Tenants` submodule bump to baseline `2012fb9`, and corrected stale test counts (+9 / 75 total / 10 new, was +5 / 71 / 6). Status → done. |
| 2026-06-22 | Story 3.7 implemented: in-process `WebApplicationFactory<Program>` HTTP-boundary no-disclosure proof for the four external magic-link routes (equivalent neutral 403 across the 11-case invalid matrix, sensitive-field absence, non-vacuous 200/202 success contrast, repeated-attempt byte-equivalence). Wired privacy-safe invalid-link outcome-category diagnostics (source-gen `LoggerMessage`, Server-internal enum) and extended `DiagnosticsPrivacyTests`. Added CPM `Microsoft.AspNetCore.Mvc.Testing` 10.0.9, host `ProjectReference`, and the `public partial class Program` shim. All affected lanes green; magic-link + dependency-direction + diagnostics-privacy fitness invariants unchanged. Status → review. |

## Migrated story contract

- v7 acceptance status — in-progress
- Verify — Exercise the deployed ingress, sidecar, and application boundaries and compare public failures and diagnostics for protected-data disclosure.
- Epic requirements — R3
- Tracking — [unchanged v6 sprint tracker](../../../archive-v6/sprint-status.yaml)

**Requirements:** FR14, NFR6, NFR12, NFR13

As a security reviewer,
I want executable HTTP-boundary tests for magic-link invalid states,
So that service-level no-disclosure behavior is proven at the routes external contributors actually hit.

**Acceptance Criteria:**

**Given** malformed, unknown, expired, used, revoked, unauthorized, cross-tenant, wrong-recipient, wrong-action, stale-catalog, and repeated-token cases
**When** GET and POST confirm/adjust routes are exercised through the in-process HTTP host
**Then** status code, content type, ProblemDetails title/body shape, headers, and sensitive-field absence are equivalent
**And** the response reveals no tenant, Project, Work, Party, Time Entry, duration, comment, Activity Type, approval state, token existence, expiry reason, or capability state.

**Given** invalid-link telemetry or diagnostics are emitted
**When** operators inspect authorized logs or audit records
**Then** only correlation ID, timestamp, safe outcome category, and permitted scoped/hash references are present
**And** token values, decoded material, comments, command bodies, personal data, target names, and raw EventStore envelopes are absent.

**Given** abuse detection or rate limiting is configured
**When** repeated invalid attempts occur
**Then** rate-limited responses remain externally indistinguishable from other invalid-link responses
**And** operational diagnostics remain privacy-safe.

For deployed acceptance, the Platform and Timesheets owners exercise the four external routes through the designated ingress and sidecar with synthetic links. Compare the public refusals and check the corresponding ingress, sidecar and application diagnostics for disclosure. Retain sanitized outcomes and the identity of each observed boundary in the [launch register](../../../../../docs/launch-readiness.md). Any unobserved boundary stays open.

## Original build metadata

~~~yaml
baseline_commit: 740cc54
~~~
