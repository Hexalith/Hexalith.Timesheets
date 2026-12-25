# Reproduce the offline DW-201 checks

Run these commands from the disposable checkout after the [Debug/source build](README.md#reproduce-the-checks). Keep the checkout and all build outputs in the same `run-with-temp` job. Set `logs` to a new private results directory outside the job. The SDK check rebuilds the selected HTTP project and never calls application startup. Neither check supplies a serving readback.

## Focused tests

The five methods expand to 17 cases. The Python selection runs seven guard and evidence checks.

```bash
set -euo pipefail
checkout="$PWD"
class=Hexalith.Timesheets.IntegrationTests.MagicLinkConfirmationHttpBoundaryTests
executable=tests/Hexalith.Timesheets.IntegrationTests/bin/Debug/net11.0/Hexalith.Timesheets.IntegrationTests
"$executable" -noColor -verbose \
    -method "$class.FixtureCatalogActivationRejectsChangedOwnerInventoryWithoutStateWrite" \
    -method "$class.ConfiguredHostEnrollsCompleteOwnerInSdkDevelopmentBootstrap" \
    -method "$class.ComposedCatalogRequiresEveryInstalledOwnerAndMatchingReceiver" \
    -method "$class.AppHostSplitOwnerPreparationNamesComposedHostDeclarationsAndServerAdapters" \
    -method "$class.FixtureCatalogRefusesUnboundProjectionWithoutWritingState"
fixture=test_isolated_magic_link_dapr.IsolatedFixtureTests
env PYTHONPATH="$checkout/scripts" python3 -m unittest -v \
    "$fixture.test_every_running_apphost_refuses_preflight" \
    "$fixture.test_existing_exact_apphost_is_not_stopped" \
    "$fixture.test_catalog_admission_evidence_retains_counts_without_foreign_inventory_rows" \
    "$fixture.test_catalog_technical_membership_requires_complete_exact_gateway_witnesses" \
    "$fixture.test_catalog_capture_binds_sidecar_configs_to_one_receipt_directory_and_sanitizes_json" \
    "$fixture.test_both_runtime_drivers_refuse_contention_before_creating_infrastructure" \
    "$fixture.test_oversized_shared_redis_refuses_before_lua_and_retains_sanitized_receipt"
```

## Prepare the selected owner

This is the disposable probe source. It reads the compiled project metadata, uses the build-enabled selection from the AppHost and writes only the prepared inventory. A fresh build may have different assembly hashes. Compare them to the new job's own binaries.

```bash
set -euo pipefail
checkout="$PWD"
: "${logs:?Set logs to a new private results directory}"
mkdir -p "$TMPDIR/probe"
export HostOut="$checkout/src/Hexalith.Timesheets.AppHost/bin/Debug/net11.0"
cat > "$TMPDIR/probe/Inspect.csproj" <<'CS'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <Reference Include="$(HostOut)/*.dll" />
  </ItemGroup>
</Project>
CS
cat > "$TMPDIR/probe/Program.cs" <<'CS'
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Aspire.Hosting.ApplicationModel;
using System.Text.Json;
using Aspire.Hosting;
using Hexalith.EventStore.Aspire;
using Hexalith.EventStore.Contracts.Routing;
using Hexalith.EventStore.ServiceDefaults.Routing;

var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions { DisableDashboard = true });
var metadata = new Projects.Hexalith_Timesheets();
if (metadata.ProjectPath != Path.GetFullPath(args[0])) throw new InvalidDataException("Project path differs");
var assembly = metadata.GetType().Assembly;
using var pe = new PEReader(File.OpenRead(assembly.Location));
var reader = pe.GetMetadataReader();
var add = reader.MemberReferences.Where(handle => reader.GetString(reader.GetMemberReference(handle).Name) == "AddProject")
    .Select(handle => (MethodInfo)assembly.ManifestModule.ResolveMethod(MetadataTokens.GetToken(handle))!)
    .Single(method => !method.IsGenericMethod && method.DeclaringType == typeof(ProjectResourceBuilderExtensions)
        && method.GetParameters().Select(x => x.ParameterType).SequenceEqual(
            new[] {typeof(IDistributedApplicationBuilder), typeof(string), typeof(string)}));
var selected = (IResourceBuilder<ProjectResource>)add.Invoke(null, new object[]{builder, "timesheets", metadata.ProjectPath})!;
await using var prepared = await selected.PrepareEventStoreDevelopmentOwnerAsync(
    "Hexalith.Timesheets.dll", "Hexalith.Timesheets.Server.dll", TimeSpan.FromMinutes(5));
var declarations = prepared.Owner.Contracts;
var source = declarations.GetCustomAttributes<RouteCatalogDeclarationSourceAttribute>().Single().SourceType;
var methods = (IReadOnlyDictionary<string,string>)source.GetProperty("ReceiverMethods")!.GetValue(null)!;
var commands = (IEnumerable<CommandIntentDeclaration>)source.GetProperty("Commands")!.GetValue(null)!;
var routes = CompiledRouteCatalogDeclarations.Read([declarations]);
var operations = CompiledRouteCatalogDeclarations.ReadOperations([declarations]);
using var receipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(prepared.Directory, "preparation.json")));
var root = receipt.RootElement;
var artifacts = root.GetProperty("ownerArtifacts");
var output = new {
    configuration = root.GetProperty("configuration"),
    sdk = root.GetProperty("sdk"),
    framework = root.GetProperty("targetFramework"),
    declaration_assembly = artifacts.GetProperty("declarations").GetProperty("fileName"),
    declaration_sha256 = artifacts.GetProperty("declarations").GetProperty("sha256"),
    adapter_assembly = artifacts.GetProperty("adapters").GetProperty("fileName"),
    adapter_sha256 = artifacts.GetProperty("adapters").GetProperty("sha256"),
    commands = commands.Select(c => c.Route.RouteId).Order().ToArray(),
    methods = methods.Count,
    routes = routes.OrderBy(r => r.RouteId).Select(r => new {
        id = r.RouteId, kind = r.Kind, method = methods[r.RouteId],
        operation = operations.Single(o => o.RouteId == r.RouteId).Digest
    }).ToArray()
};
File.WriteAllText(args[1], JsonSerializer.Serialize(output, new JsonSerializerOptions{WriteIndented=true}) + "\n");
CS
dotnet build "$TMPDIR/probe/Inspect.csproj" --configuration Debug -warnaserror -m:1 /nr:false
env DOTNET_ENVIRONMENT=Development ASPNETCORE_ENVIRONMENT=Development ASPIRE_ENVIRONMENT=Development \
    Configuration=Debug UseHexalithProjectReferences=true UseNuGetDeps=false \
    dotnet "$TMPDIR/probe/bin/Debug/net11.0/Inspect.dll" \
    src/Hexalith.Timesheets/Hexalith.Timesheets.csproj "$logs/owner.json"
```

Compare `commands` and the route IDs to the exact sets in [the isolated runner](../../../../../scripts/run_isolated_magic_link_dapr.py#L2713). Expect 12 command policies, one operation per route and the [18 receiver methods](README.md#what-passed-locally). The `operation` field holds the operation schema digest.
