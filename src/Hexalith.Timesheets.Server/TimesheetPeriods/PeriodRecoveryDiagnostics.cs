using System.Text.Json;

using Hexalith.EventStore.Client.Events;
using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Streams;

using Microsoft.Extensions.Logging;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Records only low-cardinality orchestration stages and outcome categories.</summary>
internal static partial class PeriodRecoveryDiagnostics
{
    /// <summary>Distinguishes incompatible replay evidence from a failed transport read.</summary>
    internal static bool IsMalformedReplay(Exception exception)
        => exception is InvalidOperationException or JsonException or ArgumentException or FormatException
            or NotSupportedException or EventPayloadEvolutionException
            or EventStoreGatewayException { ReasonCode: StreamReplayReasonCodes.MissingEvent or StreamReplayReasonCodes.CorruptEvent }
            or EventStoreGatewayException { StatusCode: >= 200 and < 300 };

    /// <summary>Records a non-success without including identifiers, exceptions, or denial messages.</summary>
    [LoggerMessage(EventId = 6130, Level = LogLevel.Debug, Message = "Period recovery {Stage} returned {Category}.")]
    internal static partial void Observe(ILogger logger, string stage, string category);
}
