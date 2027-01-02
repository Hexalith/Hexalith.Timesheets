namespace Hexalith.Timesheets.Projections.Tests;

/// <summary>Verifies real gateway-budget cancellation during the streamed direct inventory phase.</summary>
public sealed class MagicLinkBootstrapStreamedDirectCancellationTests(ITestOutputHelper output)
    : MagicLinkBootstrapLatencyTestBase(output)
{
    /// <summary>Uses the real default gateway attempt budget, preserves durable pending work and recovers on retry.</summary>
    [Fact]
    public Task GatewayBudgetCancellationInStreamedDirectInventoryPreservesPendingWorkAndRetrySucceeds()
        => AssertGatewayBudgetCancellationPreservesPendingWorkAndRetrySucceedsAsync(streamed: true, phase: "direct");
}
