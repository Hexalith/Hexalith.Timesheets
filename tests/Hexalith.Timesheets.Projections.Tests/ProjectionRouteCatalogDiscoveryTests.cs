using System.Reflection;
using System.Text.Json;

using Hexalith.EventStore.Contracts.Projections;
using Hexalith.EventStore.Contracts.Routing;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.ServiceDefaults.Routing;
using Hexalith.Timesheets.Projections.ActivityTypes;
using Hexalith.Timesheets.Projections.ApprovedTimeLedger;
using Hexalith.Timesheets.Projections.MagicLinks;
using Hexalith.Timesheets.Projections.TimeEntries;

using Shouldly;

namespace Hexalith.Timesheets.Projections.Tests;

/// <summary>Verifies the independent compiled Projections declaration source.</summary>
public sealed class ProjectionRouteCatalogDiscoveryTests
{
    /// <summary>Finds the five named projections and their schemas without a Server reference.</summary>
    [Fact]
    public void StandaloneProjectionCatalogDeclaresOnlyNamedProjectionReceivers()
    {
        Assembly owner = typeof(TimesheetsProjectionRouteCatalogDeclarations).Assembly;
        owner.GetReferencedAssemblies().ShouldNotContain(assembly =>
            string.Equals(assembly.Name, "Hexalith.Timesheets.Server", StringComparison.OrdinalIgnoreCase));
        owner.GetCustomAttributes<RouteCatalogDeclarationSourceAttribute>().Single().SourceType
            .ShouldBe(typeof(TimesheetsProjectionRouteCatalogDeclarations));
        TimesheetsProjectionRouteCatalogDeclarations.Commands.ShouldBeEmpty();

        (string Name, Type Handler)[] expected =
        [
            ("approved-time-ledger", typeof(ApprovedTimeLedgerProjectionHandler)),
            ("magic-link-token-hash-capability-index", typeof(MagicLinkTokenHashCapabilityIndexProjectionHandler)),
            ("magic-link-confirmation-capabilities", typeof(MagicLinkConfirmationCapabilityProjectionHandler)),
            ("tenant-activity-type-catalog", typeof(TenantActivityTypeCatalogProjectionHandler)),
            ("time-entry-evidence", typeof(TimeEntryEvidenceProjectionHandler))
        ];
        owner.GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && typeof(IAsyncDomainProjectionHandler).IsAssignableFrom(type))
            .ShouldBe(expected.Select(pair => pair.Handler), ignoreOrder: true);
        IReadOnlyList<RouteContractDeclaration> routes = CompiledRouteCatalogDeclarations.Read([owner]);
        routes.Select(route => (route.RouteId, route.ProjectionType, route.Execution?.HandlerType))
            .ShouldBe(expected.Select(pair => ("timesheets-" + pair.Name, (string?)pair.Name, pair.Handler.FullName)), ignoreOrder: true);
        routes.ShouldAllBe(route => route.Domain == "timesheets" && route.Kind == "projection" && route.MessageType == null);

        var expectedIds = expected.Select(pair => "timesheets-" + pair.Name);
        var expectedDigests = routes.Select(route => (route.RouteId, RouteOperationSchema.Create(
            route, typeof(ProjectionDispatchRequest), typeof(ProjectionDispatchResponse),
            "internal", "UI-only", JsonSerializerOptions.Web).Digest));
        CompiledRouteCatalogDeclarations.ReadOperations([owner])
            .Select(operation => (operation.RouteId, operation.Digest))
            .ShouldBe(expectedDigests, ignoreOrder: true);
        TimesheetsProjectionRouteCatalogDeclarations.Operations
            .Select(operation => (operation.RouteId, operation.Digest))
            .ShouldBe(expectedDigests, ignoreOrder: true);

        IReadOnlyDictionary<string, string> methods = TimesheetsProjectionRouteCatalogDeclarations.ReceiverMethods;
        methods.Keys.ShouldBe(expectedIds, ignoreOrder: true);
        methods.Values.ShouldAllBe(method => method == "project/v2");
    }
}
