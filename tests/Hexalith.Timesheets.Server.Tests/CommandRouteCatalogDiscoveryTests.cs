using System.Reflection;
using System.Text.Json;

using Hexalith.EventStore.Contracts.Authorization;
using Hexalith.EventStore.Contracts.Identity;
using Hexalith.EventStore.Contracts.Results;
using Hexalith.EventStore.Contracts.Routing;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.ServiceDefaults.Routing;
using Hexalith.Timesheets.Contracts.Commands.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.Queries.Reporting;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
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
        query.ProjectionType.ShouldBe("approved-time-ledger");
        query.CredentialKind.ShouldBe("workload");
        query.Operation.ShouldBe(EventStoreOperationIdentifiers.DomainServiceQuery);
        query.Execution.ShouldNotBeNull().HandlerType.ShouldBe(typeof(ApprovedTimeLedgerQueryHandler).FullName);
        query.Execution.AliasPolicy.ShouldBe("exact");
        query.Execution.TargetKind.ShouldBe("domain-service");
        query.Execution.QueryKind.ShouldBe("projection");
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

    /// <summary>Submission roster order is immaterial, but admission still binds scope, actor and exact intent.</summary>
    [Fact]
    public void PeriodSubmissionAdmissionAdapterCanonicalizesRosterOrderAndBindsIntent()
    {
        var contributor = new PartyReference("contributor");
        var submission = new SubmitTimesheetPeriod(new("period-1"), contributor, new(TimesheetPeriodKind.Weekly,
            new DateOnly(2026, 12, 1)), [new("entry-a"), new("entry-b")]);
        var command = new AdmitTimesheetPeriodOperation(new("tenant-1"), new("actor"), contributor, Submission: submission);
        string owner = TimesheetPeriodLineage.Owner(submission.TimesheetPeriodId);
        var (adapter, input, canonical) = CreateIntent(command, owner);

        IntentFor(adapter, input, command with
        {
            Submission = submission with { TimeEntryIds = [new("entry-b"), new("entry-a")] }
        }).SemanticPayload.ShouldBe(canonical.SemanticPayload);

        AdmitTimesheetPeriodOperation[] differences =
        [
            command with { Tenant = new("tenant-2") },
            command with { Actor = new("other-actor") },
            command with { Contributor = new("other-contributor") },
            command with { Submission = submission with { TimesheetPeriodId = new("period-2") } },
            command with { Submission = submission with { Period = submission.Period with { PeriodKind = TimesheetPeriodKind.Monthly } } },
            command with { Submission = submission with { TimeEntryIds = [new("entry-a"), new("entry-c")] } }
        ];
        differences.ShouldAllBe(changed => !IntentFor(adapter, input, changed).SemanticPayload.SequenceEqual(canonical.SemanticPayload));
    }

    /// <summary>Rejection order is immaterial, but each reason stays bound to its entry and the exact review identity.</summary>
    [Fact]
    public void PeriodReviewAdmissionAdapterCanonicalizesSelectionOrderWithoutDetachingReasons()
    {
        var first = new TimesheetPeriodSelectedEntryRejectionEvidence(new("entry-a"), new("First correction"));
        var second = new TimesheetPeriodSelectedEntryRejectionEvidence(new("entry-b"), new("Second correction"));
        var rejection = new RejectTimesheetPeriod(new("period-1"), new("decision-1"), [first, second], new("Review reason"));
        var command = new AdmitTimesheetPeriodOperation(new("tenant-1"), new("actor"), new("contributor"), Rejection: rejection);
        var (adapter, input, canonical) = CreateIntent(command, TimesheetPeriodLineage.Owner(rejection.TimesheetPeriodId));

        IntentFor(adapter, input, command with { Rejection = rejection with { RejectedEntries = [second, first] } })
            .SemanticPayload.ShouldBe(canonical.SemanticPayload);

        AdmitTimesheetPeriodOperation[] differences =
        [
            command with { Rejection = rejection with { TimesheetPeriodApprovalDecisionId = new("decision-2") } },
            command with { Rejection = rejection with { Reason = new("Another review reason") } },
            command with { Rejection = rejection with { RejectedEntries = [first with { Reason = second.Reason }, second with { Reason = first.Reason }] } },
            command with { Rejection = null, Approval = new(rejection.TimesheetPeriodId, rejection.TimesheetPeriodApprovalDecisionId) }
        ];
        differences.ShouldAllBe(changed => !IntentFor(adapter, input, changed).SemanticPayload.SequenceEqual(canonical.SemanticPayload));
    }

    /// <summary>An effect is keyed by its owner and binds scope, review identity and concurrency fence.</summary>
    [Fact]
    public void PeriodEffectAdapterBindsOwnerAndEveryEffectField()
    {
        var command = new CommitTimesheetPeriodEffect(new("tenant-1"), new("actor"), new("contributor"),
            new("period-1"), new("decision-1"), new("entry-a"), ExpectedSequence: 4);
        var (adapter, input, canonical) = CreateIntent(command, "entry-a");

        adapter.CreateIntent(input with { AggregateId = "entry-b" }).CanonicalTarget.ShouldNotBe(canonical.CanonicalTarget);
        adapter.CreateIntent(input with { Tenant = "tenant-2" }).CanonicalTarget.ShouldNotBe(canonical.CanonicalTarget);
        IntentFor(adapter, input, command).SemanticPayload.ShouldBe(canonical.SemanticPayload);

        CommitTimesheetPeriodEffect[] differences =
        [
            command with { Tenant = new("tenant-2") },
            command with { Actor = new("other-actor") },
            command with { Contributor = new("other-contributor") },
            command with { PeriodId = new("period-2") },
            command with { DecisionId = new("decision-2") },
            command with { EntryId = new("entry-b") },
            command with { EntryId = null },
            command with { ExpectedSequence = 5 }
        ];
        differences.ShouldAllBe(changed => !IntentFor(adapter, input, changed).SemanticPayload.SequenceEqual(canonical.SemanticPayload));
    }

    private static (IDeclaredIdempotencyIntentAdapter Adapter, IdempotencyIntentCommand Input, IdempotencyCanonicalIntent Intent)
        CreateIntent<T>(T command, string owner)
    {
        IDeclaredIdempotencyIntentAdapter adapter = TimesheetsRouteCatalogAdapters.Create()
            .Single(candidate => candidate.CommandType == typeof(T).FullName);
        var input = new IdempotencyIntentCommand(adapter.CommandType, "tenant-1", "timesheets", owner,
            JsonSerializer.SerializeToUtf8Bytes(command, JsonSerializerOptions.Web), null);
        IdempotencyCanonicalIntent intent = adapter.CreateIntent(input);
        intent.CanonicalTarget.ShouldBe(new AggregateIdentity(input.Tenant, input.Domain, input.AggregateId).ToString());
        Should.Throw<InvalidOperationException>(() => adapter.CreateIntent(input with { CommandType = "wrong-command" }));
        return (adapter, input, intent);
    }

    private static IdempotencyCanonicalIntent IntentFor<T>(IDeclaredIdempotencyIntentAdapter adapter,
        IdempotencyIntentCommand input, T command)
        => adapter.CreateIntent(input with { Payload = JsonSerializer.SerializeToUtf8Bytes(command, JsonSerializerOptions.Web) });
}
