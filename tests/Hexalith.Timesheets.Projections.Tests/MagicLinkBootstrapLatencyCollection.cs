namespace Hexalith.Timesheets.Projections.Tests;

/// <summary>Runs bootstrap latency measurements without competing projection tests.</summary>
[CollectionDefinition(nameof(MagicLinkBootstrapLatencyCollection), DisableParallelization = true)]
public sealed class MagicLinkBootstrapLatencyCollection
{
}
