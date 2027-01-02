using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Hexalith.EventStore.Client.Projections;
using Hexalith.EventStore.Testing.Fakes;
using Hexalith.Timesheets.Projections.MagicLinks;
using Hexalith.Timesheets.Server.MagicLinks;

using Shouldly;

namespace Hexalith.Timesheets.Projections.Tests;

/// <summary>Qualifies the local bootstrap envelope without claiming deployed latency acceptance.</summary>
[Collection(nameof(MagicLinkBootstrapLatencyCollection))]
public sealed class MagicLinkBootstrapLatencyTests(ITestOutputHelper output) : MagicLinkBootstrapLatencyTestBase(output)
{
    /// <summary>Includes setup latency and freezes one snapshot independently of later cleanup reads.</summary>
    [Fact]
    public async Task LogicalSnapshotIncludesSetupAndRemainsFrozenAfterIndependentMetadataReads()
    {
        var store = new BootstrapObservingReadModelStore(new InMemoryReadModelStore())
        {
            ReadDelay = TimeSpan.FromMilliseconds(20)
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        store.Start(cancellation.Token);
        _ = await store.GetAsync<object>("profile", "setup", cancellation.Token);
        _ = await store.GetAsync<object>("profile", "cleanup", CancellationToken.None);
        BootstrapReadMeasurement measurement = store.Freeze();
        measurement.Elapsed.ShouldBeGreaterThanOrEqualTo(store.ReadDelay);
        measurement.Reads["metadata"].ShouldBe(1);
        measurement.IndependentMetadataReads.ShouldBe(1);
        _ = await store.GetAsync<object>("profile", "later-cleanup", CancellationToken.None);
        store.Freeze().ShouldBeSameAs(measurement);
        measurement.Reads["metadata"].ShouldBe(1);
        measurement.IndependentMetadataReads.ShouldBe(1);
    }

    /// <summary>Measures logical inventory and metadata API calls, including setup, under the gateway budget.</summary>
    /// <param name="streamed">Whether to finalize a streamed tenant rebuild.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedCombinedInventoryPersistsV7WithinGatewayAttemptBudget(bool streamed)
    {
        var inner = new InMemoryReadModelStore();
        var store = new BootstrapObservingReadModelStore(inner) { ReadDelay = TimeSpan.FromMilliseconds(2) };
        var coordinator = new SharedProjectionEpochCoordinator(store, inner);
        var handler = new MagicLinkTokenHashCapabilityIndexProjectionHandler(store, epochCoordinator: coordinator);
        SharedProjectionScope scope = handler.CreateScope("tenant-1");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        TimeSpan budget = GatewayAttemptBudget();
        cancellation.CancelAfter(budget);
        store.Start(cancellation.Token);
        await PrepareAsync(streamed, handler, coordinator, scope, cancellation.Token);
        long generation = (await coordinator.GetStatusAsync(scope, cancellation.Token)).ActiveGeneration;
        await AttemptAsync(streamed, handler, coordinator, scope, cancellation.Token);

        BootstrapReadMeasurement measurement = store.Freeze();
        WriteMeasurement(streamed, "completed", measurement, store.ReadDelay, budget);
        measurement.Reads["direct"].ShouldBe(257);
        measurement.Reads["selected"].ShouldBe(257);
        string[] legacyKeys =
        [
            MagicLinkTokenHashCapabilityIndexProjection.StateKey,
            .. Enumerable.Range(0, 256).Select(MagicLinkTokenHashCapabilityIndexProjection.ShardKey)
        ];
        measurement.IndexKeys["direct"].Order(StringComparer.Ordinal).ShouldBe(legacyKeys.Order(StringComparer.Ordinal));
        measurement.IndexKeys["selected"].Order(StringComparer.Ordinal).ShouldBe(legacyKeys.Select(key =>
            "shared-generation:" + scope.ComputeHash() + ":" + generation + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))))
            .Order(StringComparer.Ordinal));
        measurement.Reads["metadata"].ShouldBeGreaterThan(257);
        measurement.Maximum["direct"].ShouldBe(16);
        measurement.Maximum["selected"].ShouldBe(streamed ? 1 : 16);
        // SDK scratch cleanup may continue reading metadata after commit. Both
        // inventories must have drained before the foreground operation returns.
        measurement.ActiveIndexReads.ShouldBe(0);
        measurement.Elapsed.ShouldBeLessThan(budget);
        await AssertPersistedAsync(streamed, inner, inner, scope);
    }

    /// <summary>Profiles every raw SDK state read, including envelope/marker/batch IO and setup.</summary>
    /// <param name="streamed">Whether to finalize a streamed tenant rebuild.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteRawSdkStateReadProfilePersistsV7(bool streamed)
    {
        using var backend = new InMemoryDaprStateClient();
        var store = new DaprReadModelStore(backend);
        var coordinator = new SharedProjectionEpochCoordinator(store, store);
        var handler = new MagicLinkTokenHashCapabilityIndexProjectionHandler(store, epochCoordinator: coordinator);
        SharedProjectionScope scope = handler.CreateScope("tenant-1");
        var gate = new object();
        var reads = new Dictionary<string, int>(StringComparer.Ordinal);
        int writes = 0;
        bool collecting = true;
        var elapsed = Stopwatch.StartNew();
        // This synchronous seam sees the real SDK byte-state and batch reads.
        // Serial bounded spin waits conservatively add cost even when SDK logical
        // reads would overlap a real transport. This is not an HTTP cancellation test.
        const int waitMicroseconds = 25;
        backend.BeforeRead = key =>
        {
            lock (gate)
            {
                if (!collecting)
                {
                    return;
                }

                reads[key] = reads.GetValueOrDefault(key) + 1;
            }

            long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency * waitMicroseconds / 1_000_000;
            while (Stopwatch.GetTimestamp() < until)
            {
                Thread.SpinWait(16);
            }
        };
        backend.BeforeWrite = _ =>
        {
            lock (gate)
            {
                if (collecting)
                {
                    writes++;
                }
            }
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        TimeSpan budget = GatewayAttemptBudget();
        cancellation.CancelAfter(budget);

        await PrepareAsync(streamed, handler, coordinator, scope, cancellation.Token);
        await AttemptAsync(streamed, handler, coordinator, scope, cancellation.Token);

        Dictionary<string, int> frozen;
        int frozenWrites;
        TimeSpan frozenElapsed;
        lock (gate)
        {
            collecting = false;
            elapsed.Stop();
            frozen = new(reads, StringComparer.Ordinal);
            frozenWrites = writes;
            frozenElapsed = elapsed.Elapsed;
        }

        int batchReads = frozen.Where(pair => pair.Key.StartsWith("hxrmb:", StringComparison.Ordinal)).Sum(pair => pair.Value);
        frozen.Values.Sum().ShouldBeGreaterThan(514);
        batchReads.ShouldBeGreaterThan(0);
        frozenWrites.ShouldBeGreaterThan(0);
        frozen.Keys.ShouldContain(key => key.StartsWith("shared-generation:", StringComparison.Ordinal));
        frozenElapsed.ShouldBeLessThan(budget);
        Output.WriteLine(JsonSerializer.Serialize(new
        {
            profile = "raw DaprReadModelStore SDK state IO",
            path = streamed ? "streamed" : "ordinary",
            includesSetup = true,
            waitMicroseconds,
            elapsedSeconds = frozenElapsed.TotalSeconds,
            budgetSeconds = budget.TotalSeconds,
            rawReads = frozen.Values.Sum(),
            distinctRawKeys = frozen.Count,
            batchReads,
            rawWrites = frozenWrites,
            cleanup = "includes concurrent cleanup reads started before foreground return; later cleanup excluded",
            composedHttpCancellation = "deferred"
        }));
        await AssertPersistedAsync(streamed, store, store, scope);
    }
}
