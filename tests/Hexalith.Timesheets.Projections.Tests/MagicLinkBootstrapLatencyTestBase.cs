using System.Runtime.CompilerServices;
using System.Text.Json;

using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Contracts.Projections;
using Hexalith.EventStore.DomainService;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Models.MagicLinks;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.MagicLinks;
using Hexalith.Timesheets.Server.MagicLinks;

using Microsoft.Extensions.Http.Resilience;

using Shouldly;

namespace Hexalith.Timesheets.Projections.Tests;

/// <summary>Shared harness for local bootstrap latency and gateway-budget cancellation proofs.</summary>
public abstract class MagicLinkBootstrapLatencyTestBase(ITestOutputHelper output) : IDomainSharedProjectionPartitionCursor
{
    private const string Operation = "bootstrap-latency";
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);

    /// <summary>Gets the xUnit output helper for structured local profile emission.</summary>
    protected ITestOutputHelper Output => output;

    /// <summary>Uses the real default gateway attempt budget, preserves durable pending work and recovers on retry.</summary>
    /// <param name="streamed">Whether to finalize a streamed tenant rebuild.</param>
    /// <param name="phase">The delayed inventory phase.</param>
    protected async Task AssertGatewayBudgetCancellationPreservesPendingWorkAndRetrySucceedsAsync(
        bool streamed,
        string phase)
    {
        var inner = new InMemoryReadModelStore();
        var store = new BootstrapObservingReadModelStore(inner) { BlockPhase = phase };
        var coordinator = new SharedProjectionEpochCoordinator(store, inner);
        var handler = new MagicLinkTokenHashCapabilityIndexProjectionHandler(store, epochCoordinator: coordinator);
        SharedProjectionScope scope = handler.CreateScope("tenant-1");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        TimeSpan budget = GatewayAttemptBudget();
        cancellation.CancelAfter(budget);
        store.Start(cancellation.Token);
        await PrepareAsync(streamed, handler, coordinator, scope, cancellation.Token);
        SharedProjectionEpochStatus before = await coordinator.GetStatusAsync(scope, cancellation.Token);

        await Should.ThrowAsync<OperationCanceledException>(() => AttemptAsync(
            streamed, handler, coordinator, scope, cancellation.Token));

        BootstrapReadMeasurement measurement = store.Freeze();
        WriteMeasurement(streamed, "cancelled-" + phase, measurement, store.ReadDelay, budget);
        cancellation.IsCancellationRequested.ShouldBeTrue();
        measurement.Elapsed.ShouldBeGreaterThanOrEqualTo(budget - TimeSpan.FromMilliseconds(100));
        measurement.Elapsed.ShouldBeLessThan(budget + TimeSpan.FromSeconds(3));
        measurement.Active.ShouldBe(0);
        if (phase == "selected")
        {
            measurement.Reads["direct"].ShouldBe(257);
        }

        // Recreate all handler/coordinator objects over the same durable fake;
        // successful retry cannot depend on a prior in-memory handler state.
        var recovered = new SharedProjectionEpochCoordinator(inner, inner);
        SharedProjectionEpochStatus pending = await recovered.GetStatusAsync(scope, TestContext.Current.CancellationToken);
        pending.ActiveGeneration.ShouldBe(before.ActiveGeneration);
        pending.Epoch.ShouldBe(before.Epoch);
        pending.OperationId.ShouldBe(before.OperationId);
        pending.PendingDeliveryCount.ShouldBe(before.PendingDeliveryCount);
        pending.PendingFoldFailures.ShouldBe(before.PendingFoldFailures);
        (await recovered.ReadAsync<MagicLinkTokenHashCapabilityIndexTreeRoot>(scope,
            MagicLinkTokenHashCapabilityIndexTreeReader.RootKey, TestContext.Current.CancellationToken)).Value.ShouldBeNull();
        (await recovered.ReadAsync<MagicLinkTokenHashCapabilityIndexTreeFormat>(scope,
            MagicLinkTokenHashCapabilityIndexTreeReader.FormatKey, TestContext.Current.CancellationToken)).Value.ShouldBeNull();
        var retry = new MagicLinkTokenHashCapabilityIndexProjectionHandler(inner, epochCoordinator: recovered);
        await AttemptAsync(streamed, retry, recovered, scope, TestContext.Current.CancellationToken);
        await AssertPersistedAsync(streamed, inner, inner, scope);
    }

    /// <summary>Resolves the default gateway attempt budget from the installed resilience package.</summary>
    protected static TimeSpan GatewayAttemptBudget()
    {
        // EventStore AddServiceDefaults installs AddStandardResilienceHandler
        // without an AttemptTimeout override. Resolve the installed package's
        // default rather than mistaking the journey's socket/loader timeout for it.
        TimeSpan timeout = new HttpStandardResilienceOptions().AttemptTimeout.Timeout;
        timeout.ShouldBe(TimeSpan.FromSeconds(10));
        return timeout;
    }

    /// <summary>Writes the logical read measurement profile to test output.</summary>
    internal void WriteMeasurement(bool streamed, string result, BootstrapReadMeasurement measurement,
        TimeSpan readDelay, TimeSpan budget)
        => output.WriteLine(JsonSerializer.Serialize(new
        {
            profile = "logical IReadModelStore.GetAsync; excludes raw batch IO",
            path = streamed ? "streamed" : "ordinary",
            result,
            includesSetup = true,
            delayMilliseconds = readDelay.TotalMilliseconds,
            elapsedSeconds = measurement.Elapsed.TotalSeconds,
            budgetSeconds = budget.TotalSeconds,
            reads = measurement.Reads,
            maximumConcurrency = measurement.Maximum,
            independentMetadataReadsIncludingCleanup = measurement.IndependentMetadataReads
        }));

    /// <summary>Seeds the durable coordinator state before the timed bootstrap attempt.</summary>
    protected static async Task PrepareAsync(bool streamed, MagicLinkTokenHashCapabilityIndexProjectionHandler handler,
        SharedProjectionEpochCoordinator coordinator, SharedProjectionScope scope, CancellationToken cancellationToken)
    {
        SharedProjectionLease lease = await coordinator.RegisterWriterAsync(scope, handler.OrdinaryWriterId,
            cancellationToken);
        if (streamed)
        {
            _ = await coordinator.BeginAsync(scope, Operation, "inventory", new Dictionary<string, long>(),
                cancellationToken);
        }
        else
        {
            var issued = new MagicLinkConfirmationCapabilityIssued(new MagicLinkCapabilityId("owner-1"),
                new TenantReference("tenant-1"), new PartyReference("party-1"),
                TimeEntryTargetReference.ForProject(new ProjectReference("project-1")), new ActivityTypeId("activity-1"),
                new TimeEntryId("entry-1"), MagicLinkTargetKind.ProposedTimeEntry, MagicLinkAllowedAction.Confirm,
                new MagicLinkTokenHash("bootstrap-hash"), DateTimeOffset.UtcNow.AddDays(1), new PartyReference("issuer-1"),
                DateTimeOffset.UtcNow, new MagicLinkAuditMetadata("timesheets", "bootstrap"), true);
            var projectionEvent = new ProjectionEventDto(typeof(MagicLinkConfirmationCapabilityIssued).FullName!,
                JsonSerializer.SerializeToUtf8Bytes(issued, s_json), "json", 1, DateTimeOffset.UtcNow,
                "correlation-bootstrap", "message-bootstrap", "issuer-1", 1);
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new ProjectionRequest("tenant-1", "timesheets",
                "owner-1", [projectionEvent]), s_json);
            (await coordinator.JournalAsync(scope, lease, new SharedProjectionDelivery("tenant-1:timesheets:owner-1",
                1, payload, [], OwnerSequenceNumber: 1), cancellationToken))
                .ShouldBe(SharedProjectionJournalResult.Journaled);
        }
    }

    /// <summary>Executes either the streamed rebuild finalization or ordinary catch-up fold.</summary>
    protected async Task AttemptAsync(bool streamed, MagicLinkTokenHashCapabilityIndexProjectionHandler handler,
        SharedProjectionEpochCoordinator coordinator, SharedProjectionScope scope, CancellationToken cancellationToken)
    {
        if (streamed)
        {
            var identity = new DomainSharedProjectionRebuildIdentity("tenant-1", "timesheets", handler.ProjectionType,
                Operation, "catalog");
            _ = await coordinator.StageStreamingAsync(scope, Operation,
                handler.StreamFinalizedOperationsAsync(identity, this, cancellationToken), cancellationToken);
            await coordinator.CommitAsync(scope, Operation, cancellationToken);
        }
        else
        {
            (await coordinator.CatchUpAsync(scope, (delivery, generation, token) =>
                handler.FoldCatchUpAsync(delivery, generation, coordinator, token), cancellationToken)).ShouldBe(1);
        }
    }

    /// <summary>Verifies that V7 tree metadata and candidate lookup persisted cleanly.</summary>
    protected static async Task AssertPersistedAsync(bool streamed, IReadModelStore inner, IReadModelBatchStore batches,
        SharedProjectionScope scope)
    {
        var reader = new SharedProjectionEpochCoordinator(inner, batches);
        MagicLinkTokenHashCapabilityIndexTreeRoot root = (await reader.ReadAsync<MagicLinkTokenHashCapabilityIndexTreeRoot>(
            scope, MagicLinkTokenHashCapabilityIndexTreeReader.RootKey, TestContext.Current.CancellationToken)).Value.ShouldNotBeNull();
        root.StorageVersion.ShouldBe(7);
        (await reader.ReadAsync<MagicLinkTokenHashCapabilityIndexTreeFormat>(scope,
            MagicLinkTokenHashCapabilityIndexTreeReader.FormatKey, TestContext.Current.CancellationToken))
            .Value.ShouldNotBeNull().StorageVersion.ShouldBe(7);
        if (!streamed)
        {
            (await new MagicLinkTokenHashCapabilityIndexTreeReader(reader, scope).FindCandidatesAsync(root.TokenRoot,
                "bootstrap-hash", TestContext.Current.CancellationToken)).Count.ShouldBe(1);
        }

        SharedProjectionEpochStatus status = await reader.GetStatusAsync(scope, TestContext.Current.CancellationToken);
        status.PendingDeliveryCount.ShouldBe(0);
        status.IsBuilding.ShouldBeFalse();
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<DomainSharedProjectionRebuildPartition> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.CompletedTask;
        yield break;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DomainSharedProjectionRebuildPartition>> ReadRangeAsync(long ownerOrdinal,
        int firstChunkOrdinal, int chunkCount, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <inheritdoc />
    public Task<bool> TryWriteScratchAsync<TValue>(string key, TValue value, string batchId,
        ReadModelBatchConcurrency concurrency, CancellationToken cancellationToken) where TValue : class
        => throw new NotSupportedException();

    /// <inheritdoc />
    public string ScratchMarkerKey(string batchId) => throw new NotSupportedException();
}
