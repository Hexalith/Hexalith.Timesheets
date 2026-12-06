using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Security;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Server.Runtime;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Validates the full, scoped history supplied by the actor holding the owner's turn.</summary>
internal static class TimesheetPeriodActorCut
{
    /// <summary>Converts a complete owner cut to the same event shape used by recovery.</summary>
    internal static StreamReadEvent[] Read(DomainServiceCurrentState? current, TenantReference tenant, string owner)
    {
        if (current is null)
        {
            return [];
        }

        if (current.LastSnapshotSequence != 0 || current.SnapshotState is not null
            || current.Events is not { } events || current.CurrentSequence != events.Count)
        {
            throw InvalidCut();
        }

        HashSet<string> messageIds = new(StringComparer.Ordinal);
        var history = new StreamReadEvent[events.Count];
        for (int i = 0; i < events.Count; i++)
        {
            var item = events[i];
            if (item?.Metadata is not { } metadata || metadata.SequenceNumber != i + 1L
                || metadata.TenantId != tenant.TenantId || metadata.Domain != TimesheetsEventStoreIntegration.DomainName
                || metadata.AggregateId != owner || string.IsNullOrWhiteSpace(metadata.EventTypeName)
                || string.IsNullOrWhiteSpace(metadata.MessageId) || !messageIds.Add(metadata.MessageId))
            {
                throw InvalidCut();
            }

            history[i] = new(metadata.SequenceNumber, metadata.EventTypeName, item.Payload,
                metadata.SerializationFormat, metadata.MetadataVersion, metadata.MessageId, metadata.CorrelationId,
                metadata.CausationId, metadata.Timestamp, metadata.UserId, EventStorePayloadProtectionMetadataCarrier.Read(item.Extensions))
            {
                PayloadVersion = metadata.PayloadVersion,
                GlobalPosition = metadata.GlobalPosition
            };
        }

        return history;
    }

    private static InvalidOperationException InvalidCut() => new("Incompatible Timesheet Period actor cut.");
}
