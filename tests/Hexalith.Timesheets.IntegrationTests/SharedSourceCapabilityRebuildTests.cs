using System.Security.Cryptography;
using System.Net.Http.Json;
using System.Text.Json;

using Dapr.Actors;
using Dapr.Actors.Client;

using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Identity;
using Hexalith.EventStore.Contracts.Projections;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.Server.Actors;
using Hexalith.EventStore.Server.Configuration;
using Hexalith.EventStore.Server.Projections;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Models.MagicLinks;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.MagicLinks;
using Hexalith.Timesheets.Server.MagicLinks;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using NSubstitute;
using Shouldly;

namespace Hexalith.Timesheets.IntegrationTests;

public sealed class SharedSourceCapabilityRebuildTests(MagicLinkHttpBoundaryHostPool hostPool)
    : MagicLinkHttpBoundaryTestBase(hostPool), IClassFixture<MagicLinkHttpBoundaryHostPool>
{
    [Theory]
    [InlineData(0)]
    [InlineData(9_998)]
    public async Task ActorGroundedSharedSourceProducerCommitsComposedCapabilityAndSelectedReadback(int extraOwners)
    {
        var store = new InMemoryReadModelStore();
        using MagicLinkHttpBoundaryFactory factory = CreateFactory(batchStore: store);
        using HttpClient client = factory.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(15);
        using IServiceScope serviceScope = factory.Services.CreateScope();
        IServiceProvider services = serviceScope.ServiceProvider;
        DomainProjectionIdentityOptions domainIdentity = services
            .GetRequiredService<IOptions<DomainProjectionIdentityOptions>>().Value;
        ProjectionDispatchRoute[] routes = [.. services.GetServices<IAsyncDomainProjectionHandler>()
            .Where(static item => item.Domain == "timesheets")
            .Select(static item => new ProjectionDispatchRoute(item.Domain, item.ProjectionType))];
        string catalog = ProjectionRouteCatalogFingerprint.Compute(
            domainIdentity.AppId, domainIdentity.ServiceVersion, routes);
        var identity = new DomainSharedProjectionRebuildIdentity(Tenant().TenantId, "timesheets",
            MagicLinkConfirmationCapabilityProjection.ProjectionName, "actor-grounded-composed", catalog);
        var scope = new SharedProjectionSourceScope(identity.TenantId, identity.Domain);
        var capabilityId = new MagicLinkCapabilityId("actor-grounded-capability");
        var entryId = new TimeEntryId("actor-grounded-entry");
        var issued = new MagicLinkConfirmationCapabilityIssued(
            capabilityId, Tenant(), Contributor(), TimeEntryTargetReference.ForProject(Project()),
            ActivityId(), entryId, MagicLinkTargetKind.ProposedTimeEntry, MagicLinkAllowedAction.Confirm,
            new MagicLinkTokenHash("private-actor-grounded-hash"), ObservedAtUtc.AddDays(1), Operator(),
            ObservedAtUtc.AddHours(-1), new MagicLinkAuditMetadata("timesheets", "source-issue"), true);
        var used = new MagicLinkConfirmationCapabilityUsed(capabilityId, Tenant(), Contributor(), entryId,
            ObservedAtUtc, new MagicLinkAuditMetadata("timesheets", "source-use"));
        ProjectionEventDto Event(long position, object payload) => new(payload.GetType().FullName!,
            JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions), "json", 1, ObservedAtUtc,
            "source-correlation", "source-message-" + position, Operator().PartyId, position);
        var ownerList = new List<AggregateIdentity> {
            new(identity.TenantId, identity.Domain, capabilityId.Value),
            new(identity.TenantId, identity.Domain, entryId.Value) };
        var sourceEvents = new Dictionary<AggregateIdentity, ProjectionEventDto[]>
        {
            [ownerList[0]] = [Event(1, new StoredMagicLinkIssued(issued))],
            [ownerList[1]] = [Event(2, new StoredMagicLinkUsed(used))]
        };
        for (int index = 0; index < extraOwners; index++)
        {
            string id = "cap-" + index.ToString("D5", System.Globalization.CultureInfo.InvariantCulture)
                + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var owner = new AggregateIdentity(identity.TenantId, identity.Domain, id);
            MagicLinkConfirmationCapabilityIssued extra = issued with
            {
                CapabilityId = new MagicLinkCapabilityId(id),
                TokenHash = new MagicLinkTokenHash(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))),
                Source = new MagicLinkAuditMetadata("timesheets", "source-" + id)
            };
            ownerList.Add(owner);
            sourceEvents.Add(owner, [Event(index + 3, new StoredMagicLinkIssued(extra))]);
        }
        AggregateIdentity[] owners = [.. ownerList];
        AggregateIdentity[][] pages = [.. Enumerable.Range(0, 64).Select(partition =>
            owners.Where((_, ordinal) => ordinal % 64 == partition).ToArray())];
        var roster = new InMemorySourceRosterActor(scope, identity.OperationId, identity.ProjectionType,
            identity.CatalogFingerprint, 9L, pages, owners.Length);
        var aggregate = new FixedStreamMetadataAggregateActor(new AggregateStreamMetadata(true, 1));
        var proxies = new InMemorySharedRebuildProxyFactory(
            new ActorId(scope.ActorId),
            roster,
            _ => aggregate);
        var histories = new InMemoryDeliveryHistoryReader(sourceEvents);
        var handler = services.GetServices<IAsyncDomainProjectionHandler>()
            .OfType<MagicLinkConfirmationCapabilityProjectionHandler>().Single();
        SharedProjectionEpochCoordinator coordinator = services.GetRequiredService<SharedProjectionEpochCoordinator>();
        _ = await coordinator.RegisterWriterAsync(handler.CreateScope(identity.TenantId), handler.OrdinaryWriterId,
            TestContext.Current.CancellationToken);
        var gateway = new ComposedRebuildGateway(factory, client);
        var producer = new SharedProjectionSourceBeginProducer(proxies, histories, gateway,
            Options.Create(new EventStoreActorOptions()), Options.Create(new SharedProjectionSourceCaptureOptions
                { EnabledDomains = ["timesheets"] }));
        DomainSharedProjectionRebuildResponse result = await producer.RebuildAsync(identity,
            TestContext.Current.CancellationToken);
        result.Phase.ShouldBe(DomainSharedProjectionRebuildPhase.Committed);
        roster.Released.ShouldBeTrue();
        roster.Accumulated.ShouldBeTrue();
        SharedProjectionReadResult<MagicLinkConfirmationCapabilityReadModel> selected =
            await handler.ReadObservedAsync(identity.TenantId, capabilityId, ObservedAtUtc, coordinator,
                TestContext.Current.CancellationToken);
        selected.IsAvailable.ShouldBeTrue();
        selected.Value.ShouldNotBeNull().State.ShouldBe(
            Hexalith.Timesheets.Contracts.ValueObjects.MagicLinkCapabilityState.Used);
        if (extraOwners == 0)
        {
            DomainSharedProjectionRebuildIdentity erasedIdentity = identity with
                { OperationId = "actor-grounded-erasure" };
            var erasedRoster = new InMemorySourceRosterActor(scope, erasedIdentity.OperationId,
                erasedIdentity.ProjectionType, erasedIdentity.CatalogFingerprint, 12L, pages, owners.Length);
            var erasedActors = owners.ToDictionary(
                owner => owner.ActorId,
                owner => (IAggregateActor)new FixedStreamMetadataAggregateActor(
                    new AggregateStreamMetadata(false, 0, true, sourceEvents[owner][0].GlobalPosition)),
                StringComparer.Ordinal);
            var erasedProxies = new InMemorySharedRebuildProxyFactory(
                new ActorId(scope.ActorId),
                erasedRoster,
                actorId => erasedActors[actorId.GetId()]);
            var erasedProducer = new SharedProjectionSourceBeginProducer(erasedProxies, histories, gateway,
                Options.Create(new EventStoreActorOptions()), Options.Create(new SharedProjectionSourceCaptureOptions
                    { EnabledDomains = ["timesheets"] }));
            (await erasedProducer.RebuildAsync(erasedIdentity, TestContext.Current.CancellationToken))
                .Phase.ShouldBe(DomainSharedProjectionRebuildPhase.Committed);
            SharedProjectionReadResult<MagicLinkConfirmationCapabilityReadModel> pruned =
                await handler.ReadObservedAsync(identity.TenantId, capabilityId, ObservedAtUtc, coordinator,
                    TestContext.Current.CancellationToken);
            pruned.IsAvailable.ShouldBeTrue();
            pruned.Value.ShouldBeNull();
        }
        else
        {
            SharedProjectionReadResult<MagicLinkConfirmationCapabilityReadModel> last =
                await handler.ReadObservedAsync(identity.TenantId,
                    new MagicLinkCapabilityId(owners[^1].AggregateId), ObservedAtUtc, coordinator,
                    TestContext.Current.CancellationToken);
            last.IsAvailable.ShouldBeTrue();
            last.Value.ShouldNotBeNull().State.ShouldBe(
                Hexalith.Timesheets.Contracts.ValueObjects.MagicLinkCapabilityState.Issued);
        }
    }

    private sealed class ComposedRebuildGateway(MagicLinkHttpBoundaryFactory factory,
        HttpClient client) : ISharedProjectionRebuildGateway
    {
        public async Task<DomainSharedProjectionRebuildResponse> SendAsync(
            DomainSharedProjectionRebuildRequest request, CancellationToken cancellationToken = default)
        {
            using HttpResponseMessage response = await factory.PostSharedProjectionAsync(client, request,
                cancellationToken);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<DomainSharedProjectionRebuildResponse>(
                JsonOptions, cancellationToken)).ShouldNotBeNull();
        }
    }

    private sealed class InMemoryDeliveryHistoryReader(
        Dictionary<AggregateIdentity, ProjectionEventDto[]> sourceEvents) : IProjectionDeliveryHistoryReader
    {
        public Task<IReadOnlyList<ProjectionEventDto>> ReadAsync(
            AggregateIdentity identity,
            long fromSequence,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ProjectionEventDto>>(sourceEvents[identity]);
    }

    private sealed class InMemorySharedRebuildProxyFactory(
        ActorId rosterActorId,
        ISharedProjectionSourceRosterActor rosterActor,
        Func<ActorId, IAggregateActor> aggregateActorResolver) : IActorProxyFactory
    {
        public TActorInterface CreateActorProxy<TActorInterface>(ActorId actorId, string actorType, ActorProxyOptions? options = null)
            where TActorInterface : IActor
        {
            if (typeof(TActorInterface) == typeof(ISharedProjectionSourceRosterActor)
                && actorId == rosterActorId
                && actorType == SharedProjectionSourceRosterActor.ActorTypeName)
            {
                return (TActorInterface)rosterActor;
            }

            if (typeof(TActorInterface) == typeof(IAggregateActor) && actorType == "AggregateActor")
            {
                return (TActorInterface)aggregateActorResolver(actorId);
            }

            throw new InvalidOperationException($"Unexpected actor proxy request: {typeof(TActorInterface).Name} ({actorType}, {actorId}).");
        }

        public ActorProxy Create(ActorId actorId, string actorType, ActorProxyOptions? options = null)
            => throw new NotSupportedException();

        public TActorInterface CreateActorProxy<TActorInterface>(ActorId actorId, string actorType)
            where TActorInterface : IActor
            => CreateActorProxy<TActorInterface>(actorId, actorType, options: null);

        public ActorProxy Create(ActorId actorId, string actorType)
            => throw new NotSupportedException();

        public object CreateActorProxy(ActorId actorId, Type actorInterfaceType, string actorType, ActorProxyOptions? options = null)
            => throw new NotSupportedException();
    }

    private sealed class FixedStreamMetadataAggregateActor(AggregateStreamMetadata metadata) : IAggregateActor
    {
        public Task<AggregateStreamMetadata> GetStreamMetadataAsync() => Task.FromResult(metadata);

        public Task<Hexalith.EventStore.Contracts.Effects.TrustedEffectResult> ProcessTrustedEffectAsync(
            Hexalith.EventStore.Contracts.Effects.TrustedEffectSubmission submission,
            Hexalith.EventStore.Contracts.Effects.TrustedEffectContext context,
            string gatewayProof) => throw new NotSupportedException();

        public Task FenceTrustedEffectsAsync(TrustedEffectAggregateErasure request)
            => throw new NotSupportedException();

        public Task<CommandProcessingResult> ProcessFencedCommandAsync(FencedCommandEnvelope request)
            => throw new NotSupportedException();

        public Task<IdempotencyCheckResult> ReconcileFencedCommandAsync(FencedCommandEnvelope request)
            => throw new NotSupportedException();

        public Task<CommandProcessingResult> ProcessCommandAsync(Hexalith.EventStore.Contracts.Commands.CommandEnvelope command)
            => throw new NotSupportedException();

        public Task<CommandProcessingResult> ProcessAuthorizedCommandAsync(AuthorizedCommandEnvelope request)
            => throw new NotSupportedException();

        public Task<Hexalith.EventStore.Server.Events.EventEnvelope[]> GetEventsAsync(long fromSequence)
            => throw new NotSupportedException();

        public Task<Hexalith.EventStore.Server.Events.EventEnvelope[]> ReadEventsRangeAsync(long fromSequence, long? toSequence, int maxCount)
            => throw new NotSupportedException();

        public Task<long> GetCurrentSequenceAsync() => throw new NotSupportedException();

        public Task<SourceProofInspection> InspectSourceProofAsync() => throw new NotSupportedException();

        public Task<SourceNativeReadBatch> ReadNativeSourceBatchAsync(long fromSequence, long? toSequence, int maxCount, int maxBytes, bool metadataOnly)
            => throw new NotSupportedException();

        public Task<SourceProofInspection> BootstrapSourceProofAsync(SourceProofBootstrapRequest request)
            => throw new NotSupportedException();

        public Task<Hexalith.EventStore.Server.Events.EventEnvelope[]> ReadEventsBoundedRangeAsync(long fromSequence, long toSequence, int maxCount, int maxBytes)
            => throw new NotSupportedException();

        public Task<SourceEventRange> ReadMeasuredEventsBoundedRangeAsync(long fromSequence, long toSequence, int maxCount, int maxBytes)
            => throw new NotSupportedException();

        public Task<SourceEventRange> ReadNativeEventsBoundedRangeAsync(long fromSequence, long toSequence, int maxCount, int maxBytes)
            => throw new NotSupportedException();

        public Task<long?> GetRetainedFloorAsync() => throw new NotSupportedException();

        public Task EraseTrustedEffectEvidenceAsync(TrustedEffectAggregateErasure request)
            => throw new NotSupportedException();

        public Task<ManualSnapshotResult> CreateManualSnapshotAsync(string? correlationId)
            => throw new NotSupportedException();
    }

    private sealed class InMemorySourceRosterActor(
        SharedProjectionSourceScope expectedScope,
        string expectedOperationId,
        string expectedProjectionType,
        string expectedCatalogFingerprint,
        long captureGeneration,
        AggregateIdentity[][] pages,
        int ownerCount) : ISharedProjectionSourceRosterActor
    {
        private readonly SharedProjectionCapturedSourceOwner[][] _capturedPages = new SharedProjectionCapturedSourceOwner[pages.Length][];
        private bool _begun;
        private bool _sealedCut;
        private string? _sealedFingerprint;

        public bool Released { get; private set; }

        public bool Accumulated { get; private set; }

        public Task<bool> InstallAsync(SharedProjectionSourceInstallation installation)
            => throw new NotSupportedException();

        public Task<bool> BeginWriteAsync(AggregateIdentity identity, string intentId, bool isErasure)
            => throw new NotSupportedException();

        public Task<bool> CompleteWriteAsync(AggregateIdentity identity, string intentId)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<SharedProjectionSourcePendingWrite>?> ReadPendingWritesAsync(
            SharedProjectionSourceScope scope, string operationId)
            => throw new NotSupportedException();

        public Task<SharedProjectionSourceCaptureProgress?> ReadCaptureProgressAsync(
            SharedProjectionSourceScope scope, string operationId)
        {
            AssertScope(scope, operationId);
            return Task.FromResult(_begun
                ? new SharedProjectionSourceCaptureProgress(captureGeneration, _sealedCut, !Released, Accumulated,
                    _sealedFingerprint, ownerCount, false)
                : null);
        }

        public Task<long?> BeginCaptureAsync(SharedProjectionSourceScope scope, string operationId)
        {
            AssertScope(scope, operationId);
            _begun = true;
            return Task.FromResult<long?>(captureGeneration);
        }

        public Task<SharedProjectionSourceRosterPage?> ReadPageAsync(
            SharedProjectionSourceScope scope, string operationId, int partition)
        {
            AssertScope(scope, operationId);
            return Task.FromResult<SharedProjectionSourceRosterPage?>(new SharedProjectionSourceRosterPage(captureGeneration, pages[partition]));
        }

        public Task<bool> WriteCapturedPageAsync(
            SharedProjectionSourceScope scope,
            string operationId,
            int partition,
            IReadOnlyList<SharedProjectionCapturedSourceOwner> owners)
        {
            AssertScope(scope, operationId);
            _capturedPages[partition] = [.. owners];
            return Task.FromResult(true);
        }

        public Task<bool> SealCaptureAsync(
            SharedProjectionSourceScope scope,
            string operationId,
            string fingerprint,
            string projectionType,
            string catalogFingerprint)
        {
            AssertScope(scope, operationId);
            projectionType.ShouldBe(expectedProjectionType);
            catalogFingerprint.ShouldBe(expectedCatalogFingerprint);
            _sealedCut = true;
            _sealedFingerprint = fingerprint;
            return Task.FromResult(true);
        }

        public Task<bool> AbortUnsealedCaptureAsync(SharedProjectionSourceScope scope, string operationId)
            => throw new NotSupportedException();

        public Task<bool> AbortRejectedCaptureAsync(SharedProjectionSourceScope scope, string operationId)
            => throw new NotSupportedException();

        public Task<SharedProjectionCapturedSourcePage?> ReadCapturedPageAsync(
            SharedProjectionSourceScope scope, string operationId, int partition)
        {
            AssertScope(scope, operationId);
            return Task.FromResult<SharedProjectionCapturedSourcePage?>(new SharedProjectionCapturedSourcePage(captureGeneration, _capturedPages[partition]));
        }

        public Task<bool> ReleaseAppendFenceAsync(SharedProjectionSourceScope scope, string operationId)
        {
            AssertScope(scope, operationId);
            Released = true;
            return Task.FromResult(true);
        }

        public Task<bool> MarkOwnersAccumulatedAsync(SharedProjectionSourceScope scope, string operationId)
        {
            AssertScope(scope, operationId);
            Accumulated = true;
            return Task.FromResult(true);
        }

        public Task<bool> CompleteCaptureAsync(SharedProjectionSourceScope scope, string operationId)
        {
            AssertScope(scope, operationId);
            return Task.FromResult(Accumulated);
        }

        private void AssertScope(SharedProjectionSourceScope scope, string operationId)
        {
            scope.ShouldBe(expectedScope);
            operationId.ShouldBe(expectedOperationId);
        }
    }
}
