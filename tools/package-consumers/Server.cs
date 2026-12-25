using System.Reflection;
using System.Runtime.Loader;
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

const string ProjectionsAssembly = "Hexalith.Timesheets.Projections";
int projectionsLoaded = 0;
AppDomain.CurrentDomain.AssemblyLoad += ObserveAssemblyLoad;

var decision = Hexalith.Timesheets.Server.Authorization.TimesheetsAuthorizationDecision.Denied("consumer");
if (decision.IsAuthorized || decision.Reason != "consumer") throw new InvalidOperationException("Authorization decision failed");

const string LedgerQueryRoute = "timesheets-query-approved-time-ledger";
var commands = new Dictionary<string, Type>(StringComparer.Ordinal)
{
    ["commit-magic-link-issue"] = typeof(CommitMagicLinkIssue),
    ["commit-magic-link-transition"] = typeof(CommitMagicLinkTransition),
    ["commit-magic-link-use"] = typeof(CommitMagicLinkUse),
    ["commit-time-entry-record"] = typeof(CommitTimeEntryRecord),
    ["commit-time-entry-confirmation"] = typeof(CommitTimeEntryConfirmation),
    ["commit-approved-time-export"] = typeof(CommitApprovedTimeExport),
    ["commit-project-time-entry-record"] = typeof(CommitProjectTimeEntryRecord),
    ["commit-project-time-entry-submit"] = typeof(CommitProjectTimeEntrySubmit),
    ["commit-project-time-entry-approve"] = typeof(CommitProjectTimeEntryApprove),
    ["commit-project-time-entry-correct"] = typeof(CommitProjectTimeEntryCorrect),
    ["admit-timesheet-period-operation"] = typeof(AdmitTimesheetPeriodOperation),
    ["commit-timesheet-period-effect"] = typeof(CommitTimesheetPeriodEffect)
};
string[] expectedCommandIds = commands.Keys.Select(slug => "timesheets-" + slug).ToArray();
string[] expectedRouteIds = [.. expectedCommandIds, LedgerQueryRoute];
Assembly commandOwner = typeof(TimesheetsRouteCatalogDeclarations).Assembly;
if (commandOwner.GetReferencedAssemblies().Any(assembly => string.Equals(assembly.Name, ProjectionsAssembly, StringComparison.OrdinalIgnoreCase))
    || commandOwner.GetCustomAttributes<RouteCatalogDeclarationSourceAttribute>().SingleOrDefault()?.SourceType
        != typeof(TimesheetsRouteCatalogDeclarations)
    || commandOwner.GetCustomAttributes<RouteCatalogAdapterSourceAttribute>().SingleOrDefault()?.SourceType
        != typeof(TimesheetsRouteCatalogAdapters))
{
    throw new InvalidOperationException("The Server package must independently own its declaration and adapter sources.");
}

var routes = CompiledRouteCatalogDeclarations.Read([commandOwner]);
var operations = CompiledRouteCatalogDeclarations.ReadOperations([commandOwner]);
var methods = TimesheetsRouteCatalogDeclarations.ReceiverMethods;
var adapters = TimesheetsRouteCatalogAdapters.Create();
var queryTypes = commandOwner.GetTypes().Where(type =>
    type.IsClass && !type.IsAbstract && typeof(IDomainQueryHandler).IsAssignableFrom(type));
if (!Matches(TimesheetsRouteCatalogDeclarations.Commands.Select(command => command.Route.RouteId), expectedCommandIds)
    || !Matches(adapters.Select(adapter => JsonSerializer.Serialize(adapter.Declaration)),
        TimesheetsRouteCatalogDeclarations.Commands.Select(command => JsonSerializer.Serialize(command)))
    || !Matches(TimesheetsRouteCatalogDeclarations.PayloadTypes.Select(type => type.FullName!), commands.Values.Select(type => type.FullName!))
    || queryTypes.SingleOrDefault() != typeof(ApprovedTimeLedgerQueryHandler)
    || !Matches(routes.Select(route => route.RouteId), expectedRouteIds)
    || !Matches(operations.Select(operation => operation.RouteId), expectedRouteIds)
    || !Matches(methods.Keys, expectedRouteIds))
{
    throw new InvalidOperationException("The standalone Server catalog differs from its command and query receivers.");
}

foreach (var (slug, payload) in commands)
{
    string routeId = "timesheets-" + slug;
    var route = routes.Single(candidate => candidate.RouteId == routeId);
    if (route.Domain != "timesheets" || route.Kind != "command"
        || route.MessageType != payload.FullName || route.ProjectionType is not null
        || route.Execution?.HandlerType != payload.FullName || methods[routeId] != "process")
    {
        throw new InvalidOperationException($"The standalone Server catalog binds {routeId} to the wrong command receiver.");
    }

    var expectedSchema = RouteOperationSchema.Create(route, payload, typeof(DomainServiceWireResult),
        "internal", "UI-only", JsonSerializerOptions.Web);
    if (operations.Single(operation => operation.RouteId == routeId).Digest != expectedSchema.Digest)
    {
        throw new InvalidOperationException($"The standalone Server catalog binds {routeId} to the wrong operation schema.");
    }
}

var ledgerQuery = routes.Single(route => route.RouteId == LedgerQueryRoute);
var expectedQuerySchema = RouteOperationSchema.Create(ledgerQuery, typeof(QueryApprovedTimeLedger), typeof(ApprovedTimeLedgerReadModel),
    "internal", "UI-only", JsonSerializerOptions.Web);
if (ledgerQuery.Domain != "timesheets" || ledgerQuery.Kind != "query"
    || ledgerQuery.MessageType != nameof(QueryApprovedTimeLedger) || ledgerQuery.ProjectionType != "approved-time-ledger"
    || ledgerQuery.CredentialKind != "workload"
    || ledgerQuery.Operation != EventStoreOperationIdentifiers.DomainServiceQuery
    || ledgerQuery.Execution is not { AliasPolicy: "exact", TargetKind: "domain-service", QueryKind: "projection", RequiresDelegatedContext: true }
    || ledgerQuery.Execution.HandlerType != typeof(ApprovedTimeLedgerQueryHandler).FullName
    || methods[LedgerQueryRoute] != "query"
    || operations.Single(operation => operation.RouteId == LedgerQueryRoute).Digest != expectedQuerySchema.Digest)
{
    throw new InvalidOperationException("The standalone Server catalog binds the ledger query to the wrong receiver or schema.");
}

AppDomain.CurrentDomain.AssemblyLoad -= ObserveAssemblyLoad;
if (Volatile.Read(ref projectionsLoaded) != 0
    || AssemblyLoadContext.All.SelectMany(context => context.Assemblies)
        .Any(assembly => string.Equals(assembly.GetName().Name, ProjectionsAssembly, StringComparison.OrdinalIgnoreCase)))
{
    throw new InvalidOperationException("The Server-only consumer loaded Timesheets Projections.");
}

void ObserveAssemblyLoad(object? sender, AssemblyLoadEventArgs args)
{
    if (string.Equals(args.LoadedAssembly.GetName().Name, ProjectionsAssembly, StringComparison.OrdinalIgnoreCase))
    {
        Interlocked.Exchange(ref projectionsLoaded, 1);
    }
}

static bool Matches(IEnumerable<string> actual, IEnumerable<string> expected) =>
    actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal), StringComparer.Ordinal);
