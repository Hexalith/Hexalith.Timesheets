namespace Hexalith.Timesheets.Projections.Tests;

/// <summary>Verifies real gateway-budget cancellation during the ordinary selected inventory phase.</summary>
public sealed class MagicLinkBootstrapOrdinarySelectedCancellationTests(ITestOutputHelper output)
    : MagicLinkBootstrapLatencyTestBase(output)
{
    /// <summary>Uses the real default gateway attempt budget, preserves durable pending work and recovers on retry.</summary>
    [Fact]
    public Task GatewayBudgetCancellationInOrdinarySelectedInventoryPreservesPendingWorkAndRetrySucceeds()
        => AssertGatewayBudgetCancellationPreservesPendingWorkAndRetrySucceedsAsync(streamed: false, phase: "selected");
}
