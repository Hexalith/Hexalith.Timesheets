using Hexalith.EventStore.Client.Gateway;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Server.Runtime;

namespace Hexalith.Timesheets.Server.MagicLinks;

/// <summary>Validates and normalizes authoritative EventStore stream pages.</summary>
internal static class AuthoritativeStreamReplay
{
    private const int PageSize = 500;

    /// <summary>Reads and verifies a complete sequence from the tenant-scoped stream.</summary>
    internal static async Task<StreamReadEvent[]> ReadAsync(
        TenantReference tenant,
        string aggregateId,
        Func<StreamReadRequest, CancellationToken, Task<StreamReadPage>> readPage,
        CancellationToken cancellationToken,
        bool requireExactEvidence = false,
        bool allowMissingInitialStream = false)
    {
        List<StreamReadEvent> events = [];
        long fromSequence = 0;
        long latestSequence = 0;
        bool hasMore;

        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            StreamReadPage page;
            try
            {
                page = await readPage(
                    new StreamReadRequest(
                        tenant.TenantId,
                        TimesheetsEventStoreIntegration.DomainName,
                        aggregateId,
                        FromSequence: fromSequence,
                        PageSize: PageSize),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (EventStoreGatewayException exception) when (
                (requireExactEvidence || allowMissingInitialStream)
                && fromSequence == 0
                && exception.StatusCode == 404
                && string.Equals(exception.ReasonCode, StreamReplayReasonCodes.MissingStream, StringComparison.Ordinal))
            {
                return [];
            }

            if (page is null || page.Metadata is null || page.Events is null || page.Events.Any(item => item is null)
                || !string.Equals(page.Tenant, tenant.TenantId, StringComparison.Ordinal)
                || !string.Equals(page.Domain, TimesheetsEventStoreIntegration.DomainName, StringComparison.Ordinal)
                || !string.Equals(page.AggregateId, aggregateId, StringComparison.Ordinal)
                || page.Metadata.FromSequence != fromSequence
                || page.Metadata.ToSequence is not null
                || (requireExactEvidence && page.Events.Count > PageSize)
                || page.Metadata.EventCount != page.Events.Count
                || page.Events.Any(item => item.SequenceNumber <= fromSequence)
                || (page.Events.Count > 0 && page.Metadata.LastSequenceReturned is null)
                || (page.Metadata.LastSequenceReturned is { } reportedLast
                    && (page.Events.Count == 0
                        || reportedLast != page.Events.Max(static item => item.SequenceNumber)))
                || page.Metadata.LatestSequence < latestSequence
                || page.Metadata.LatestSequence < (page.Metadata.LastSequenceReturned ?? 0))
            {
                throw new InvalidOperationException("The EventStore stream response did not match the requested scope.");
            }

            events.AddRange(page.Events);
            latestSequence = Math.Max(latestSequence, page.Metadata.LatestSequence);
            long? lastReturned = page.Metadata.LastSequenceReturned;
            if (lastReturned is null || lastReturned <= fromSequence)
            {
                if (page.Metadata.IsTruncated || latestSequence > fromSequence)
                {
                    throw new InvalidOperationException("The EventStore stream page did not advance its exclusive sequence cursor.");
                }

                break;
            }

            fromSequence = lastReturned.Value;
            hasMore = page.Metadata.IsTruncated || fromSequence < latestSequence;
        }
        while (hasMore);

        long expectedSequence = 1;
        HashSet<string> messageIds = new(StringComparer.Ordinal);
        List<StreamReadEvent> normalized = [];
        foreach (IGrouping<long, StreamReadEvent> group in events
            .GroupBy(static item => item.SequenceNumber)
            .OrderBy(static group => group.Key))
        {
            StreamReadEvent streamEvent = group.First();
            if (streamEvent.SequenceNumber != expectedSequence++)
            {
                throw new InvalidOperationException("The EventStore stream history is incomplete.");
            }

            if (group.Any(item => !Equivalent(item, streamEvent, requireExactEvidence))
                || string.IsNullOrWhiteSpace(streamEvent.MessageId)
                || !messageIds.Add(streamEvent.MessageId))
            {
                throw new InvalidOperationException("The EventStore stream history is ambiguous.");
            }

            normalized.Add(streamEvent);
        }

        return normalized.ToArray();
    }

    private static bool Equivalent(StreamReadEvent left, StreamReadEvent right, bool requireExactEvidence)
        => left.SequenceNumber == right.SequenceNumber
            && string.Equals(left.EventTypeName, right.EventTypeName, StringComparison.Ordinal)
            && PayloadsEqual(left.Payload, right.Payload)
            && string.Equals(left.SerializationFormat, right.SerializationFormat, StringComparison.OrdinalIgnoreCase)
            && left.MetadataVersion == right.MetadataVersion
            && left.GlobalPosition == right.GlobalPosition
            && (requireExactEvidence
                ? left.PayloadVersion == right.PayloadVersion
                : (left.PayloadVersion ?? 1) == (right.PayloadVersion ?? 1))
            && string.Equals(left.MessageId, right.MessageId, StringComparison.Ordinal)
            && string.Equals(left.CorrelationId, right.CorrelationId, StringComparison.Ordinal)
            && string.Equals(left.CausationId, right.CausationId, StringComparison.Ordinal)
            && left.Timestamp == right.Timestamp
            && string.Equals(left.UserId, right.UserId, StringComparison.Ordinal)
            && Equals(left.ProtectionMetadata, right.ProtectionMetadata);

    private static bool PayloadsEqual(byte[]? left, byte[]? right)
        => left is null
            ? right is null
            : right is not null && left.AsSpan().SequenceEqual(right);
}
