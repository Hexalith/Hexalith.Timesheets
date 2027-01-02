namespace Hexalith.Timesheets.Projections.Tests;

/// <summary>Verifies real gateway-budget cancellation during the ordinary direct inventory phase.</summary>
public sealed class MagicLinkBootstrapOrdinaryDirectCancellationTests(ITestOutputHelper output)
    : MagicLinkBootstrapLatencyTestBase(output)
{
    /// <summary>Uses the real default gateway attempt budget, preserves durable pending work and recovers on retry.</summary>
    [Fact]
    public Task GatewayBudgetCancellationInOrdinaryDirectInventoryPreservesPendingWorkAndRetrySucceeds()
        => AssertGatewayBudgetCancellationPreservesPendingWorkAndRetrySucceedsAsync(streamed: false, phase: "direct");
}
