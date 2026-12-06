using System.Collections.Concurrent;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Events;
using IEventPayload = Hexalith.EventStore.Contracts.Events.IEventPayload;
using EventEnvelope = Hexalith.EventStore.Server.Events.EventEnvelope;
using ContractEventEnvelope = Hexalith.EventStore.Contracts.Events.EventEnvelope;
using Hexalith.EventStore.Contracts.Results;
using Hexalith.EventStore.Server.DomainServices;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Commands.TimeEntries;
using Hexalith.Timesheets.Contracts.Commands.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections;
using Hexalith.Timesheets.Projections.TimesheetPeriods;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.ReadModels.TimesheetPeriods;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries;
using Hexalith.Timesheets.Server.TimesheetPeriods;

using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Boots the keyed receiver and real EventStore actors over optionally retained owner streams.</summary>
internal sealed class TimesheetPeriodRecoveryFixture : IDisposable
{
    internal static TenantReference Tenant { get; } = new("tenant-1");
    internal static PartyReference Contributor { get; } = new("contributor");
    internal static PartyReference Approver { get; } = new("approver");
    internal static DateTimeOffset Start { get; } = new(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;

    internal TimesheetPeriodRecoveryFixture(ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager>? storage = null,
        DateTimeOffset? now = null, bool hideStatuses = false, string authorityVersion = "v1",
        TenantTimesheetPeriodPolicy? periodPolicy = null, bool useDefaultPeriodPolicy = false, TimeSpan? pollingTimeout = null)
    {
        Storage = storage ?? new();
        Gateway = new(Storage, Contributor.PartyId)
        {
            ResolveActor = request => FixedVerifiedActor
                ?? (request.Payload.ValueKind == JsonValueKind.Object
                    && request.Payload.TryGetProperty("actor", out JsonElement actorElement)
                    && actorElement.ValueKind == JsonValueKind.Object
                    && actorElement.TryGetProperty("partyId", out JsonElement partyIdElement)
                    && partyIdElement.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(partyIdElement.GetString())
                    ? partyIdElement.GetString()! : Contributor.PartyId),
            HideCommandStatuses = hideStatuses
        };
        Guard = Substitute.For<ITimesheetsAccessGuard>();
        Guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<TimesheetsAuthorizationRequest>().Context.Tenant == Tenant
                ? TimesheetsAuthorizationDecision.Allowed() : TimesheetsAuthorizationDecision.Denied("denied"));
        var policies = Substitute.For<ITimesheetPeriodPolicyProvider>();
        policies.ReadAsync(Arg.Any<TimesheetsRequestContext>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult<TenantTimesheetPeriodPolicy?>(periodPolicy ?? TenantTimesheetPeriodPolicy.DefaultUtc));
        var catalog = Substitute.For<ITimesheetPeriodActivityCatalogReader>();
        catalog.ReadAsync(Arg.Any<TimesheetsRequestContext>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromResult(Catalog));
        var projection = Substitute.For<ITimesheetPeriodSummaryProjectionReader>();
        projection.ReadAsync(Arg.Any<TimesheetsRequestContext>(), Arg.Any<TimesheetPeriodId>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromResult(Summary));
        Authority = Substitute.For<ITimesheetsApprovalAuthorityResolver>();
        Authority.ResolveAsync(Arg.Any<ApprovalAuthorityResolutionRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => ApprovalAuthorityResolutionResult.Allowed(new(call.Arg<ApprovalAuthorityResolutionRequest>().Action,
                ApprovalAuthoritySource.TenantAdministrator, ApprovalAuthorityDecisionState.Allowed, "review", authorityVersion,
                ProjectionFreshnessMetadata.Fresh)));
        var services = new ServiceCollection();
        if (!useDefaultPeriodPolicy)
        {
            services.AddSingleton(policies);
        }

        _services = services
            .AddSingleton<IEventStoreGatewayClient>(Gateway.Client)
            .AddSingleton(Substitute.For<IReadModelStore>())
            .AddSingleton(Substitute.For<IReadModelBatchStore>())
            .AddSingleton(Guard)
            .AddSingleton(catalog)
            .AddSingleton(projection)
            .AddSingleton(Authority)
            .AddSingleton<TimeProvider>(new IntegrationTestTimeProvider(now ?? Start))
            .Configure<MagicLinkSubmissionPollingOptions>(options =>
            {
                options.Timeout = pollingTimeout ?? (hideStatuses ? TimeSpan.FromMilliseconds(350) : TimeSpan.FromSeconds(4));
                options.PollInterval = TimeSpan.FromMilliseconds(10);
            })
            .AddTimesheetsServerKernel()
            .AddTimesheetsMagicLinkEventStoreProcessing()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _scope = _services.CreateScope();
        Gateway.Connect(_scope.ServiceProvider.GetRequiredService<MagicLinkEventStoreDomainProcessor>());
    }

    internal ConcurrentDictionary<(string Tenant, string Owner), InMemoryStateManager> Storage { get; }
    internal FinanceReceiptActorGateway Gateway { get; }
    internal ITimesheetsAccessGuard Guard { get; }
    internal ITimesheetsApprovalAuthorityResolver Authority { get; }
    internal string? FixedVerifiedActor { get; set; }
    internal TimesheetPeriodSummaryReadModel? Summary { get; set; }
    internal ActivityTypeCatalogReadModel Catalog { get; set; } = new(
        [new(new("delivery"), ActivityTypeScope.Tenant, null, "Delivery", true, BillableState.Billable)],
        ProjectionFreshnessMetadata.Fresh)
    {
        ProjectPolicy = new(Tenant, true, [])
    };
    internal TimesheetPeriodDurableCoordinator Commands => _scope.ServiceProvider.GetRequiredService<TimesheetPeriodDurableCoordinator>();
    internal TimesheetPeriodSummaryQueryService Reader => _scope.ServiceProvider.GetRequiredService<TimesheetPeriodSummaryQueryService>();
    internal IServiceScope CreateScope() => _services.CreateScope();

    internal static TimesheetsRequestContext Context(PartyReference? actor = null)
        => new(Tenant, actor ?? Contributor, "period-test");

    internal static SubmitTimesheetPeriod Submission(params TimeEntryId[] ids)
        => new(new("period-2026-06"), Contributor,
            new(TimesheetPeriodKind.Monthly, new DateOnly(2026, 6, 20)), ids);

    internal Task SeedEntryAsync(TimeEntryId id, bool preSubmitted = false, bool invalid = false,
        TimeEntryTargetReference? target = null, PartyReference? contributor = null, ActivityTypeScope scope = ActivityTypeScope.Tenant)
    {
        var captured = new StoredTimeEntryRecorded(new(id, target ?? TimeEntryTargetReference.ForProject(new("project")),
            contributor ?? Contributor, new("delivery"), scope, new DateOnly(2026, invalid ? 5 : 6, 20), 45, BillableState.Billable,
            TimeEntryApprovalState.Draft, ContributorCategory.Employee, AiEffortMetrics.Unavailable));
        return SeedAsync(id.Value, preSubmitted
            ? [captured, new StoredTimeEntrySubmitted(new(id, Contributor, Tenant, Start.AddMinutes(-11),
                new("pre-existing-submission"), TimeEntrySubmissionScope.SelectedEntries, TimeEntryApprovalState.Submitted))]
            : [captured]);
    }

    internal async Task CorrectAndResubmitAsync(TimeEntryId id, TimeEntryTargetReference? target = null)
    {
        var before = await EventsAsync(id.Value);
        TimeEntryState state = new();
        foreach (var item in before)
        {
            switch (item.EventTypeName)
            {
                case var name when name == typeof(StoredTimeEntryRecorded).FullName:
                    state.Apply(Decode<StoredTimeEntryRecorded>(item));
                    break;
                case var name when name == typeof(StoredTimeEntrySubmitted).FullName:
                    state.Apply(Decode<StoredTimeEntrySubmitted>(item));
                    break;
                case var name when name == typeof(StoredTimeEntryApproved).FullName:
                    state.Apply(Decode<StoredTimeEntryApproved>(item));
                    break;
                case var name when name == typeof(StoredTimeEntryRejected).FullName:
                    state.Apply(Decode<StoredTimeEntryRejected>(item));
                    break;
                case var name when name == typeof(StoredTimeEntryConfirmed).FullName:
                    state.Apply(Decode<StoredTimeEntryConfirmed>(item));
                    break;
                case var name when name == typeof(TimeEntryCorrected).FullName:
                    state.Apply(Decode<TimeEntryCorrected>(item));
                    break;
            }
        }

        var command = new CorrectRejectedTimeEntry(id, new("correction"), target ?? state.Target!, Contributor, state.ActivityTypeId!,
            state.ServiceDate, 60, state.BillableState, state.ContributorCategory, state.AiMetrics);
        var corrected = TimeEntry.Handle(command, id, state, Contributor, Tenant, Start.AddHours(3), state.ActivityTypeScope)
            .Events.ShouldHaveSingleItem().ShouldBeOfType<TimeEntryCorrected>();
        state.Apply(corrected);
        var submit = new SubmitTimeEntriesForApproval(new("resubmission"), [id], TimeEntrySubmissionScope.SelectedEntries);
        var submitted = TimeEntry.Handle(submit, id, state, Contributor, Tenant, Start.AddHours(3).AddMinutes(1), state.ActivityTypeScope)
            .Events.ShouldHaveSingleItem().ShouldBeOfType<TimeEntrySubmitted>();
        await SeedAsync(id.Value,
            [new TimesheetPeriodFixtureSerializedEvent(typeof(TimeEntryCorrected).FullName!, JsonSerializer.SerializeToUtf8Bytes(corrected)),
                new StoredTimeEntrySubmitted(submitted)]);
    }

    internal Task ConfirmExternallyAsync(TimeEntryId id, string? correlationId = null)
        => SeedAsync(id.Value, [new StoredTimeEntryConfirmed(new(id, Contributor, Tenant,
            Start.AddMinutes(correlationId is null ? 1 : 2), new("supplier", correlationId ?? "confirmation")))], correlationId);

    internal static string EntryStepCorrelation(TimesheetPeriodId period, TimesheetPeriodApprovalDecisionId? decision, TimeEntryId id)
        => StepCorrelation(period, decision, "entry", id);

    internal static string StepCorrelation(TimesheetPeriodId period, TimesheetPeriodApprovalDecisionId? decision,
        string stage, TimeEntryId? id = null)
    {
        // The EventStore correlation is the ULID encoding of the first 128 bits of the scoped step hash.
        byte[] key = JsonSerializer.SerializeToUtf8Bytes(
            new[] { "period-workflow-v1", Tenant.TenantId, period.Value, decision?.Value, stage, id?.Value });
        var number = new BigInteger(SHA256.HashData(key).AsSpan(0, 16), isUnsigned: true, isBigEndian: true);
        return string.Create(26, number, (characters, value) =>
        {
            for (int i = characters.Length - 1; i >= 0; i--)
            {
                characters[i] = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"[(int)(value & 31)];
                value >>= 5;
            }
        });
    }

    internal async Task SeedAsync(string owner, IReadOnlyList<IEventPayload> payloads, string? correlationId = null)
    {
        string messageId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        DomainResult result = new(payloads);
        var invoker = Substitute.For<IDomainServiceInvoker>();
        invoker.InvokeAsync(Arg.Any<CommandEnvelope>(), Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(result));
        var actor = MagicLinkConfirmationHttpBoundaryTests.CreateMagicLinkActor(new(owner),
            Storage.GetOrAdd((Tenant.TenantId, owner), _ => new()), new InMemoryCommandStatusStore(), invoker, Tenant.TenantId);
        var command = new CommandEnvelope(messageId, Tenant.TenantId, "timesheets", owner,
            "seed", [], correlationId ?? messageId, messageId, Contributor.PartyId, null);
        (await actor.ProcessCommandAsync(command, TestContext.Current.CancellationToken)).Accepted.ShouldBe(!result.IsRejection);
    }

    internal Task<EventEnvelope[]> EventsAsync(string owner) => Gateway.Actor(owner).GetEventsAsync(0);

    internal async Task<TimesheetPeriodSummaryReadModel> BuildProjectionAsync(string owner, SubmitTimesheetPeriod command)
    {
        List<TimesheetPeriodProjectionEvent> events = [];
        foreach (var item in await EventsAsync(owner))
        {
            if (item.EventTypeName == typeof(StoredTimesheetPeriodDecision).FullName)
            {
                events.Add(new(item.MessageId, item.SequenceNumber,
                    Decode<StoredTimesheetPeriodDecision>(item), Tenant.TenantId));
            }
        }

        foreach (TimeEntryId entry in command.TimeEntryIds)
        {
            foreach (var item in await EventsAsync(entry.Value))
            {
                object? payload = item.EventTypeName switch
                {
                    var name when name == typeof(StoredTimeEntryRecorded).FullName => Decode<StoredTimeEntryRecorded>(item),
                    var name when name == typeof(StoredTimeEntrySubmitted).FullName => Decode<StoredTimeEntrySubmitted>(item),
                    var name when name == typeof(StoredTimeEntryApproved).FullName => Decode<StoredTimeEntryApproved>(item),
                    var name when name == typeof(StoredTimeEntryRejected).FullName => Decode<StoredTimeEntryRejected>(item),
                    var name when name == typeof(StoredTimeEntryConfirmed).FullName => Decode<StoredTimeEntryConfirmed>(item),
                    var name when name == typeof(TimeEntryCorrected).FullName => Decode<TimeEntryCorrected>(item),
                    var name when name == typeof(StoredTimeEntryApprovedCorrected).FullName => Decode<StoredTimeEntryApprovedCorrected>(item),
                    var name when name == typeof(StoredTimeEntryAdjusted).FullName => Decode<StoredTimeEntryAdjusted>(item),
                    var name when name == typeof(StoredMagicLinkUsed).FullName => Decode<StoredMagicLinkUsed>(item),
                    var name when name == typeof(StoredMagicLinkRevoked).FullName => Decode<StoredMagicLinkRevoked>(item),
                    var name when name == typeof(StoredMagicLinkExpired).FullName => Decode<StoredMagicLinkExpired>(item),
                    var name when name == typeof(MagicLinkCommitRejected).FullName => new ContractEventEnvelope(
                        new EventMetadata(item.MessageId, item.AggregateId, item.AggregateType, item.TenantId, item.Domain,
                            item.SequenceNumber, item.GlobalPosition, item.Timestamp, item.CorrelationId, item.CausationId,
                            item.UserId, item.DomainServiceVersion, item.EventTypeName, item.MetadataVersion, item.SerializationFormat)
                        { PayloadVersion = item.PayloadVersion }, item.Payload, null),
                    _ => throw new InvalidOperationException($"Unsupported Time Entry event type: {item.EventTypeName}")
                };
                if (payload is not null)
                {
                    events.Add(new(item.MessageId, item.SequenceNumber, payload, Tenant.TenantId));
                }
            }
        }

        return new TimesheetPeriodSummaryProjection().Project(Tenant.TenantId, command.TimesheetPeriodId, events,
            new(Tenant.TenantId, TimesheetPeriodSummaryProjection.ProjectionName, 20, ProjectionFreshness.Fresh)).ShouldNotBeNull();
    }

    internal static T Decode<T>(EventEnvelope item) => JsonSerializer.Deserialize<T>(item.Payload, JsonSerializerOptions.Web)!;

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
        Gateway.Dispose();
    }
}
