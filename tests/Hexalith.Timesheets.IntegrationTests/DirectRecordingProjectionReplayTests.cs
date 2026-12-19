using System.Text.Json;
using System.Text.Json.Nodes;

using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Events;
using Hexalith.EventStore.Contracts.Projections;
using Hexalith.EventStore.Contracts.Results;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Commands.ExternalContributions;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.TimeEntries;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.Policies;
using Hexalith.Timesheets.Server.Runtime;
using Hexalith.Timesheets.Server.TimeEntries;
using Hexalith.Timesheets.Server.TimeEntries.Commands;

using NSubstitute;

using Shouldly;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Verifies that direct EventStore recording batches replay identically through the owner state and evidence projection.</summary>
public sealed class DirectRecordingProjectionReplayTests
{
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset s_nonEpochUtc = new(2026, 6, 19, 12, 30, 0, TimeSpan.Zero);

    /// <summary>Rejected direct recording batches emit only the rejection marker and leave owner and evidence store empty.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, "default")]
    [InlineData(TimeEntryApprovalState.Submitted, "default")]
    [InlineData(TimeEntryApprovalState.Draft, "offset")]
    [InlineData(TimeEntryApprovalState.Submitted, "offset")]
    [InlineData(TimeEntryApprovalState.Draft, "actor")]
    [InlineData(TimeEntryApprovalState.Submitted, "actor")]
    [InlineData(TimeEntryApprovalState.Draft, "stale")]
    [InlineData(TimeEntryApprovalState.Submitted, "stale")]
    public async Task DirectRecordingRejectionLeavesOwnerAndEvidenceProjectionEmpty(
        TimeEntryApprovalState policy,
        string scenario)
    {
        DateTimeOffset instant = scenario switch
        {
            "default" => default,
            "offset" => DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(1)),
            _ => DateTimeOffset.UnixEpoch
        };
        var owner = new TimeEntryState();
        DomainResult result = await DispatchDirectRecordAsync(
            owner,
            policy,
            instant,
            mismatchedActor: scenario == "actor",
            staleCatalog: scenario == "stale");

        result.IsRejection.ShouldBeTrue();
        MagicLinkCommitRejected rejection = result.Events.ShouldHaveSingleItem().ShouldBeOfType<MagicLinkCommitRejected>();
        owner.Apply(rejection);
        owner.IsRecorded.ShouldBeFalse();
        owner.TimeEntryId.ShouldBeNull();
        owner.ApprovalState.ShouldBe(TimeEntryApprovalState.Unknown);

        var projectionStore = new InMemoryReadModelStore();
        var handler = new TimeEntryEvidenceProjectionHandler(projectionStore);
        ProjectionRequest replay = ToProjectionRequest(result.Events);
        (await handler.ProjectAsync(replay, "direct-rejection", TestContext.Current.CancellationToken))
            .Status.ShouldBe(ProjectionDispatchStatus.AlreadyCompleted);

        string key = TimeEntryEvidenceReadModelAddress.StateKey("tenant-1", new TimeEntryId("entry-1"));
        (await projectionStore.GetAsync<JsonObject>(
            TimeEntryEvidenceReadModelAddress.StateStoreName,
            key,
            TestContext.Current.CancellationToken)).Value.ShouldBeNull();
    }

    /// <summary>Accepted direct UTC recordings replay the emitted wrapper batch into matching owner and projected evidence.</summary>
    [Theory]
    [InlineData(TimeEntryApprovalState.Draft, true)]
    [InlineData(TimeEntryApprovalState.Submitted, true)]
    [InlineData(TimeEntryApprovalState.Draft, false)]
    [InlineData(TimeEntryApprovalState.Submitted, false)]
    public async Task DirectRecordingUtcBatchReplaysMatchingOwnerAndEvidenceProjection(
        TimeEntryApprovalState policy,
        bool useUnixEpoch)
    {
        DateTimeOffset instant = useUnixEpoch ? DateTimeOffset.UnixEpoch : s_nonEpochUtc;
        var owner = new TimeEntryState();
        DomainResult result = await DispatchDirectRecordAsync(owner, policy, instant);

        result.IsRejection.ShouldBeFalse();
        result.Events.Count.ShouldBe(policy == TimeEntryApprovalState.Submitted ? 2 : 1);

        StoredTimeEntryRecorded recorded = result.Events[0].ShouldBeOfType<StoredTimeEntryRecorded>();
        owner.Apply(recorded);
        if (policy == TimeEntryApprovalState.Submitted)
        {
            StoredTimeEntrySubmitted submitted = result.Events[1].ShouldBeOfType<StoredTimeEntrySubmitted>();
            submitted.Event.SubmittedAtUtc.EqualsExact(instant).ShouldBeTrue();
            owner.Apply(submitted);
        }

        var projectionStore = new InMemoryReadModelStore();
        var handler = new TimeEntryEvidenceProjectionHandler(projectionStore);
        ProjectionRequest replay = ToProjectionRequest(result.Events);
        (await handler.ProjectAsync(replay, "direct-accepted", TestContext.Current.CancellationToken))
            .Status.ShouldBe(ProjectionDispatchStatus.Completed);

        string key = TimeEntryEvidenceReadModelAddress.StateKey("tenant-1", new TimeEntryId("entry-1"));
        TimeEntryEvidenceReadModel projected = (await projectionStore.GetAsync<TimeEntryEvidenceReadModel>(
            TimeEntryEvidenceReadModelAddress.StateStoreName,
            key,
            TestContext.Current.CancellationToken)).Value.ShouldNotBeNull();

        projected.TimeEntryId.ShouldBe(owner.TimeEntryId);
        projected.Contributor.ShouldBe(owner.Contributor);
        projected.ExternalSource.ShouldBe(new ExternalContributionSource("external", "source-1"));
        projected.ApprovalState.ShouldBe(policy);
        projected.ApprovalState.ShouldBe(owner.ApprovalState);
        projected.EventLineage.Select(static item => (item.EventName, item.Ordinal)).ShouldBe(
            policy == TimeEntryApprovalState.Submitted
                ? [(nameof(TimeEntryRecorded), 1L), (nameof(TimeEntrySubmitted), 2L)]
                : [(nameof(TimeEntryRecorded), 1L)]);
    }

    private static async Task<DomainResult> DispatchDirectRecordAsync(
        object? currentState,
        TimeEntryApprovalState policy,
        DateTimeOffset instant,
        bool mismatchedActor = false,
        bool staleCatalog = false)
    {
        var entryId = new TimeEntryId("entry-1");
        var contributor = new PartyReference("actor-1");
        var activityTypeId = new ActivityTypeId("activity-1");
        var target = TimeEntryTargetReference.ForProject(new ProjectReference("project-1"));
        var catalog = new ActivityTypeCatalogReadModel(
            [new(activityTypeId, ActivityTypeScope.Tenant, null, "Delivery", true, BillableState.Billable)],
            staleCatalog ? ProjectionFreshnessMetadata.Stale() : ProjectionFreshnessMetadata.Fresh);

        IReadModelStore catalogStore = Substitute.For<IReadModelStore>();
        catalogStore.GetAsync<ActivityTypeCatalogReadModel>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ReadModelEntry<ActivityTypeCatalogReadModel>(catalog, "etag-1"));
        ITimesheetsAccessGuard guard = Substitute.For<ITimesheetsAccessGuard>();
        guard.AuthorizeAsync(Arg.Any<TimesheetsAuthorizationRequest>(), Arg.Any<CancellationToken>())
            .Returns(TimesheetsAuthorizationDecision.Allowed());

        var tokens = new CryptographicMagicLinkTokenGenerator();
        var loader = new EventStoreMagicLinkConfirmationCapabilityStateLoader(
            Substitute.For<IEventStoreGatewayClient>(),
            catalogStore,
            tokens,
            Substitute.For<ITimesheetsTrustedContextAccessor>(),
            allowLegacyIndexRead: true);
        var external = new ExternalContributionCommandService(
            new(guard),
            new(guard),
            guard,
            new ExternalContributionPolicyOptions { InitialApprovalState = policy });
        var processor = new MagicLinkEventStoreDomainProcessor(
            loader,
            new(guard, tokens, external),
            external,
            TimeProvider.System);

        var command = new SubmitExternalTimeEntry(
            entryId,
            target,
            contributor,
            activityTypeId,
            new DateOnly(2026, 6, 19),
            60,
            BillableState.Billable,
            new ExternalContributionSource("external", "source-1"));
        var intent = new CommitTimeEntryRecord(command, new TenantReference("tenant-1"), contributor, instant);
        var envelope = new CommandEnvelope(
            "message-1",
            "tenant-1",
            "timesheets",
            entryId.Value,
            typeof(CommitTimeEntryRecord).FullName!,
            JsonSerializer.SerializeToUtf8Bytes(intent, s_jsonOptions),
            "correlation-1",
            null,
            mismatchedActor ? "actor-2" : contributor.PartyId,
            new Dictionary<string, string>
            {
                [EventStoreGatewayVerifiedOrigin.ExtensionKey] = "timesheets",
                [EventStoreGatewayVerifiedOrigin.ActorExtensionKey] = contributor.PartyId
            });

        return await processor.ProcessAsync(envelope, currentState, TestContext.Current.CancellationToken);
    }

    private static ProjectionRequest ToProjectionRequest(IReadOnlyList<IEventPayload> events)
    {
        ProjectionEventDto[] serialized = new ProjectionEventDto[events.Count];
        for (int index = 0; index < events.Count; index++)
        {
            IEventPayload payload = events[index];
            Type runtimeType = payload.GetType();
            long sequence = index + 1L;
            serialized[index] = new ProjectionEventDto(
                runtimeType.FullName!,
                JsonSerializer.SerializeToUtf8Bytes(payload, runtimeType, s_jsonOptions),
                "json",
                sequence,
                s_nonEpochUtc,
                "correlation-1",
                $"message-{sequence}",
                "actor-1",
                sequence);
        }

        return new ProjectionRequest("tenant-1", "timesheets", "entry-1", serialized)
        {
            RebuildSourceHeadSequence = serialized.LongLength
        };
    }
}
