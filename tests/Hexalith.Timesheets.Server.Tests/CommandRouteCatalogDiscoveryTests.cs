using System.Reflection;
using System.Text.Json;

using Hexalith.EventStore.Contracts.Authorization;
using Hexalith.EventStore.Contracts.Results;
using Hexalith.EventStore.Contracts.Routing;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.ServiceDefaults.Routing;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Server.ApprovedTimeLedger;
using Hexalith.Timesheets.Server.Exports;
using Hexalith.Timesheets.Server.MagicLinks.Commands;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries.Commands;
using Hexalith.Timesheets.Server.TimesheetPeriods;

using Shouldly;

namespace Hexalith.Timesheets.Server.Tests;

/// <summary>Verifies the independent compiled Server declaration source.</summary>
public sealed class CommandRouteCatalogDiscoveryTests
{
    /// <summary>Finds the command and query routes, operation schemas, and receivers from the Server assembly.</summary>
    [Fact]
    public void StandaloneServerCatalogDeclaresExactlyTheInstalledCommandPayloads()
    {
        Assembly owner = typeof(TimesheetsRouteCatalogDeclarations).Assembly;
        owner.GetReferencedAssemblies().ShouldNotContain(assembly =>
            string.Equals(assembly.Name, "Hexalith.Timesheets.Projections", StringComparison.OrdinalIgnoreCase));
        owner.GetCustomAttributes<RouteCatalogDeclarationSourceAttribute>().Single().SourceType
            .ShouldBe(typeof(TimesheetsRouteCatalogDeclarations));
        owner.GetCustomAttributes<RouteCatalogAdapterSourceAttribute>().Single().SourceType
            .ShouldBe(typeof(TimesheetsRouteCatalogAdapters));
        (string Slug, Type Payload)[] expected =
        [
            ("commit-magic-link-issue", typeof(CommitMagicLinkIssue)),
            ("commit-magic-link-transition", typeof(CommitMagicLinkTransition)),
            ("commit-magic-link-use", typeof(CommitMagicLinkUse)),
            ("commit-time-entry-record", typeof(CommitTimeEntryRecord)),
            ("commit-time-entry-confirmation", typeof(CommitTimeEntryConfirmation)),
            ("commit-approved-time-export", typeof(CommitApprovedTimeExport)),
            ("commit-project-time-entry-record", typeof(CommitProjectTimeEntryRecord)),
            ("commit-project-time-entry-submit", typeof(CommitProjectTimeEntrySubmit)),
            ("commit-project-time-entry-approve", typeof(CommitProjectTimeEntryApprove)),
            ("commit-project-time-entry-correct", typeof(CommitProjectTimeEntryCorrect)),
            ("admit-timesheet-period-operation", typeof(AdmitTimesheetPeriodOperation)),
            ("commit-timesheet-period-effect", typeof(CommitTimesheetPeriodEffect))
        ];

        TimesheetsRouteCatalogDeclarations.Commands
            .Select(command => (command.Route.RouteId, command.Route.Execution?.HandlerType))
            .ShouldBe(expected.Select(pair => ("timesheets-" + pair.Slug, pair.Payload.FullName)), ignoreOrder: true);
        TimesheetsRouteCatalogAdapters.Create()
            .Select(adapter => JsonSerializer.Serialize(adapter.Declaration))
            .ShouldBe(TimesheetsRouteCatalogDeclarations.Commands.Select(command => JsonSerializer.Serialize(command)), ignoreOrder: true);

        IReadOnlyList<RouteContractDeclaration> routes = CompiledRouteCatalogDeclarations.Read([owner]);
        routes.ShouldAllBe(route => route.Domain == "timesheets");
        RouteContractDeclaration[] commandRoutes = routes.Where(route => route.Kind == "command").ToArray();
        commandRoutes.Select(route => (route.RouteId, route.MessageType, route.Execution?.HandlerType))
            .ShouldBe(expected.Select(pair => ("timesheets-" + pair.Slug, pair.Payload.FullName, pair.Payload.FullName)), ignoreOrder: true);
        commandRoutes.ShouldAllBe(route => route.ProjectionType == null);

        const string LedgerQueryRoute = "timesheets-query-approved-time-ledger";
        owner.GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && typeof(IDomainQueryHandler).IsAssignableFrom(type))
            .ShouldBe([typeof(ApprovedTimeLedgerQueryHandler)]);
        RouteContractDeclaration query = routes.Single(route => route.Kind == "query");
        query.RouteId.ShouldBe(LedgerQueryRoute);
        query.MessageType.ShouldBe(nameof(QueryApprovedTimeLedger));
        query.ProjectionType.ShouldBeNull();
        query.CredentialKind.ShouldBe("workload");
        query.Operation.ShouldBe(EventStoreOperationIdentifiers.DomainServiceQuery);
        query.Execution.ShouldNotBeNull().HandlerType.ShouldBe(typeof(ApprovedTimeLedgerQueryHandler).FullName);
        query.Execution.AliasPolicy.ShouldBe("exact");
        query.Execution.TargetKind.ShouldBe("domain-service");
        query.Execution.RequiresDelegatedContext.ShouldBeTrue();

        var expectedIds = expected.Select(pair => "timesheets-" + pair.Slug).Append(LedgerQueryRoute);
        routes.Select(route => route.RouteId).ShouldBe(expectedIds, ignoreOrder: true);

        var expectedDigests = expected.Select(pair =>
            {
                string routeId = "timesheets-" + pair.Slug;
                RouteContractDeclaration route = commandRoutes.Single(candidate => candidate.RouteId == routeId);
                return (routeId, RouteOperationSchema.Create(
                    route, pair.Payload, typeof(DomainServiceWireResult), "internal", "UI-only", JsonSerializerOptions.Web).Digest);
            })
            .Append((LedgerQueryRoute, RouteOperationSchema.Create(
                query, typeof(QueryApprovedTimeLedger), typeof(ApprovedTimeLedgerReadModel), "internal", "UI-only", JsonSerializerOptions.Web).Digest));
        CompiledRouteCatalogDeclarations.ReadOperations([owner])
            .Select(operation => (operation.RouteId, operation.Digest))
            .ShouldBe(expectedDigests, ignoreOrder: true);
        TimesheetsRouteCatalogDeclarations.Operations
            .Select(operation => (operation.RouteId, operation.Digest))
            .ShouldBe(expectedDigests, ignoreOrder: true);

        IReadOnlyDictionary<string, string> methods = TimesheetsRouteCatalogDeclarations.ReceiverMethods;
        methods.Keys.ShouldBe(expectedIds, ignoreOrder: true);
        methods[LedgerQueryRoute].ShouldBe("query");
        commandRoutes.ShouldAllBe(route => methods[route.RouteId] == "process");
    }
}
