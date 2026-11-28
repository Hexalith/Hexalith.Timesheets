using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

using Hexalith.EventStore.Contracts.Projections;
using Hexalith.EventStore.Contracts.Routing;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.ServiceDefaults.Routing;
using Hexalith.Timesheets.Projections;
using Hexalith.Timesheets.Projections.ActivityTypes;
using Hexalith.Timesheets.Projections.ApprovedTimeLedger;
using Hexalith.Timesheets.Projections.MagicLinks;
using Hexalith.Timesheets.Projections.TimeEntries;

const string ServerAssembly = "Hexalith.Timesheets.Server";
int serverLoaded = 0;
AppDomain.CurrentDomain.AssemblyLoad += ObserveAssemblyLoad;

var expectedProjections = new Dictionary<string, Type>(StringComparer.Ordinal)
{
    ["approved-time-ledger"] = typeof(ApprovedTimeLedgerProjectionHandler),
    ["magic-link-confirmation-capabilities"] = typeof(MagicLinkConfirmationCapabilityProjectionHandler),
    ["magic-link-token-hash-capability-index"] = typeof(MagicLinkTokenHashCapabilityIndexProjectionHandler),
    ["tenant-activity-type-catalog"] = typeof(TenantActivityTypeCatalogProjectionHandler),
    ["time-entry-evidence"] = typeof(TimeEntryEvidenceProjectionHandler)
};
string[] expectedRouteIds = expectedProjections.Keys.Select(name => "timesheets-" + name).ToArray();
Assembly projectionOwner = typeof(TimesheetsProjectionRouteCatalogDeclarations).Assembly;
if (projectionOwner.GetReferencedAssemblies().Any(assembly => string.Equals(assembly.Name, ServerAssembly, StringComparison.OrdinalIgnoreCase))
    || projectionOwner.GetCustomAttributes<RouteCatalogDeclarationSourceAttribute>().SingleOrDefault()?.SourceType
        != typeof(TimesheetsProjectionRouteCatalogDeclarations))
{
    throw new InvalidOperationException("The Projections package must independently own its compiled declarations.");
}

var projectionRoutes = TimesheetsProjectionRouteCatalogDeclarations.Routes;
var projectionOperations = TimesheetsProjectionRouteCatalogDeclarations.Operations;
var projectionMethods = TimesheetsProjectionRouteCatalogDeclarations.ReceiverMethods;
var compiledRoutes = CompiledRouteCatalogDeclarations.Read([projectionOwner]);
var compiledOperations = CompiledRouteCatalogDeclarations.ReadOperations([projectionOwner]);
var projectionHandlers = projectionOwner.GetTypes().Where(type =>
    type.IsClass && !type.IsAbstract && typeof(IAsyncDomainProjectionHandler).IsAssignableFrom(type));
if (TimesheetsProjectionRouteCatalogDeclarations.Commands.Count != 0
    || !Matches(TimesheetsProjectionRouteCatalogDeclarations.Projections.Select(route => route.RouteId), expectedRouteIds)
    || !Matches(projectionRoutes.Select(route => route.RouteId), expectedRouteIds)
    || !Matches(compiledRoutes.Select(route => route.RouteId), expectedRouteIds)
    || !Matches(projectionHandlers.Select(type => type.FullName!), expectedProjections.Values.Select(type => type.FullName!))
    || !Matches(projectionOperations.Select(operation => operation.RouteId), expectedRouteIds)
    || !Matches(compiledOperations.Select(operation => operation.RouteId), expectedRouteIds)
    || !Matches(projectionMethods.Keys, expectedRouteIds))
{
    throw new InvalidOperationException("The standalone projection catalog differs from the five named handlers.");
}

foreach (var (name, handler) in expectedProjections)
{
    string routeId = "timesheets-" + name;
    var route = compiledRoutes.Single(candidate => candidate.RouteId == routeId);
    var directRoute = projectionRoutes.Single(candidate => candidate.RouteId == routeId);
    var declaredProjection = TimesheetsProjectionRouteCatalogDeclarations.Projections.Single(candidate => candidate.RouteId == routeId);
    if (route.Domain != "timesheets" || route.Kind != "projection"
        || route.MessageType is not null || route.ProjectionType != name
        || route.Execution?.HandlerType != handler.FullName
        || directRoute.ProjectionType != name || directRoute.Execution?.HandlerType != handler.FullName
        || declaredProjection.ProjectionType != name || declaredProjection.Execution?.HandlerType != handler.FullName
        || projectionMethods[routeId] != "project/v2")
    {
        throw new InvalidOperationException($"The standalone projection catalog binds {routeId} to the wrong handler.");
    }

    var expectedSchema = RouteOperationSchema.Create(route, typeof(ProjectionDispatchRequest), typeof(ProjectionDispatchResponse),
        "internal", "UI-only", JsonSerializerOptions.Web);
    if (projectionOperations.Single(operation => operation.RouteId == routeId).Digest != expectedSchema.Digest
        || compiledOperations.Single(operation => operation.RouteId == routeId).Digest != expectedSchema.Digest)
    {
        throw new InvalidOperationException($"The standalone projection catalog binds {routeId} to the wrong operation schema.");
    }
}

var checkpoint = new Hexalith.Timesheets.Projections.TimesheetsProjectionCheckpoint(
    "consumer", "test", 7, Hexalith.Timesheets.Projections.ProjectionFreshness.Fresh);
var metadata = Hexalith.Timesheets.Projections.ProjectionFreshnessMetadataMapper.ToMetadata(checkpoint);
if (!checkpoint.CanServeReads || metadata.Cursor != "7") throw new InvalidOperationException("Projection mapping failed");
AppDomain.CurrentDomain.AssemblyLoad -= ObserveAssemblyLoad;
if (Volatile.Read(ref serverLoaded) != 0
    || AssemblyLoadContext.All.SelectMany(context => context.Assemblies)
        .Any(assembly => string.Equals(assembly.GetName().Name, ServerAssembly, StringComparison.OrdinalIgnoreCase)))
{
    throw new InvalidOperationException("The Projections-only consumer loaded Timesheets Server.");
}

void ObserveAssemblyLoad(object? sender, AssemblyLoadEventArgs args)
{
    if (string.Equals(args.LoadedAssembly.GetName().Name, ServerAssembly, StringComparison.OrdinalIgnoreCase))
    {
        Interlocked.Exchange(ref serverLoaded, 1);
    }
}

static bool Matches(IEnumerable<string> actual, IEnumerable<string> expected) =>
    actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal), StringComparer.Ordinal);
