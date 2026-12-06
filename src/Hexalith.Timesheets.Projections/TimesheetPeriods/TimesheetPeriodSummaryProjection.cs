using System.Globalization;
using System.Text.Json;

using Hexalith.EventStore.Contracts.Events;
using Hexalith.EventStore.Contracts.Security;
using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.TimeEntries;
using Hexalith.Timesheets.ReadModels.TimesheetPeriods;

namespace Hexalith.Timesheets.Projections.TimesheetPeriods;

public sealed class TimesheetPeriodSummaryProjection
{
    public const string ProjectionName = "timesheet-period-summary";

    private static readonly EventStorePayloadProtectionMetadata _unprotected = EventStorePayloadProtectionMetadata.Unprotected();
    private static readonly EventStorePayloadProtectionMetadata _legacyUnprotected = EventStorePayloadProtectionMetadataCarrier.Legacy();
    private readonly TimeEntryEvidenceProjection _entryProjection = new();

    public TimesheetPeriodSummaryReadModel? Project(
        string tenantId,
        TimesheetPeriodId timesheetPeriodId,
        IEnumerable<TimesheetPeriodProjectionEvent> events,
        TimesheetsProjectionCheckpoint checkpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(timesheetPeriodId);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(checkpoint);

        checkpoint.ValidateTenant(tenantId);

        TimesheetPeriodProjectionEvent[] delivered = [.. events.Select(item =>
            item.Payload is StoredTimesheetPeriodDecision stored ? item with { Payload = stored.Event } : item)];
        if (delivered.Any(item => !StringComparer.Ordinal.Equals(item.TenantId, tenantId)
            || item.Payload is TimesheetPeriodSubmitted submittedPayload
                && submittedPayload.Tenant.TenantId != tenantId
            || item.Payload is TimesheetPeriodApproved approvedPayload
                && approvedPayload.Tenant.TenantId != tenantId
            || item.Payload is TimesheetPeriodRejected rejectedPayload
                && rejectedPayload.Tenant.TenantId != tenantId))
        {
            throw new InvalidOperationException("Timesheet Period delivery tenant does not match the requested projection.");
        }
        var normalizedEntries = TimeEntryStoredEventNormalizer.Normalize(delivered.Select(static item => new TimeEntryProjectionEvent(
            item.MessageId, item.SequenceNumber, item.Payload, item.TenantId)));
        if (normalizedEntries.Any(item => !TimeEntryEvidenceProjection.MatchesTenant(item.Payload, tenantId)))
        {
            throw new InvalidOperationException("Time Entry event tenant does not match the requested period projection.");
        }
        List<TimesheetPeriodProjectionEvent> ordered = Deduplicate(delivered);
        TimesheetPeriodSubmitted? submitted = ordered
            .Select(static item => item.Payload)
            .OfType<TimesheetPeriodSubmitted>()
            .LastOrDefault(item => item.TimesheetPeriodId == timesheetPeriodId);

        if (submitted is null)
        {
            return null;
        }

        object? periodDecisionEvent = ordered
            .Select(static item => item.Payload)
            .Where(item => IsPeriodDecision(item, timesheetPeriodId))
            .LastOrDefault();

        List<TimeEntryProjectionEvent> entryEvents = ordered
            .Select(static item => new TimeEntryProjectionEvent(
                item.MessageId,
                item.SequenceNumber,
                item.Payload,
                item.TenantId))
            .ToList();
        var ownerSequences = TimeEntryStoredEventNormalizer.Normalize(entryEvents)
            .Select(item => (Owner: TimeEntryStoredEventNormalizer.OwnerOf(item.Payload) ?? RejectionOwner(item), item.SequenceNumber))
            .ToLookup(item => item.Owner, item => item.SequenceNumber);
        List<TimesheetPeriodEntrySummary> entrySummaries = [];
        List<TimeEntryId> incomplete = [];

        foreach (TimeEntryId entryId in submitted.IncludedTimeEntryIds)
        {
            TimeEntryEvidenceReadModel? evidence = _entryProjection.Project(
                tenantId,
                entryId,
                entryEvents,
                checkpoint);

            if (evidence is null)
            {
                incomplete.Add(entryId);
                continue;
            }

            // The overall checkpoint is not an entry sequence. A fresh entry must represent a contiguous owner prefix.
            long sequence = 0;
            bool complete = ownerSequences[entryId].All(current => current == ++sequence) && sequence > 0;
            if (!complete)
            {
                incomplete.Add(entryId);
            }

            entrySummaries.Add(new(
                entryId,
                evidence.ApprovalState,
                evidence.CorrectionState,
                evidence.LockEvidence.LockState,
                !complete ? ProjectionFreshnessMetadata.Rebuilding()
                    : checkpoint.Freshness is ProjectionFreshness.Fresh or ProjectionFreshness.Stale
                        ? evidence.ProjectionFreshness with { Cursor = "entry:" + sequence.ToString(CultureInfo.InvariantCulture) }
                        : evidence.ProjectionFreshness with { Cursor = null }));
        }

        ProjectionFreshnessMetadata freshness = incomplete.Count == 0
            ? ProjectionFreshnessMetadataMapper.ToMetadata(checkpoint)
            : ProjectionFreshnessMetadata.Rebuilding("Projection is rebuilding.");

        return new(
            submitted.TimesheetPeriodId,
            submitted.Tenant,
            submitted.Contributor,
            submitted.Submitter,
            submitted.SubmittedAtUtc,
            submitted.PeriodKind,
            submitted.PeriodKey,
            submitted.LocalStartDate,
            submitted.LocalEndDate,
            submitted.TenantTimeZoneId,
            submitted.IncludedTimeEntryIds,
            TimesheetPeriodApprovalState.Unknown,
            freshness)
        {
            EntrySummaries = entrySummaries,
            IncompleteEntryEvidenceIds = incomplete,
            SubmissionStatus = TimesheetPeriodOperationStatus.Unavailable,
            ReviewStatus = TimesheetPeriodOperationStatus.Unavailable,
            ProjectedPeriodState = PeriodState(periodDecisionEvent, submitted.PeriodState),
            ProjectedPeriodDecision = ToDecisionEvidence(periodDecisionEvent)
        };
    }

    private static TimeEntryId? RejectionOwner(TimeEntryProjectionEvent item)
    {
        // This reason-free marker has no owner in its payload. Only the matching EventStore
        // envelope can establish which owner's sequence it fills without changing entry state.
        if (RejectionEnvelope(item.Payload) is not { } envelope)
        {
            return null;
        }

        var metadata = envelope.Metadata;
        if (metadata.TenantId != item.TenantId || metadata.Domain != "timesheets"
            || metadata.SequenceNumber != item.SequenceNumber || metadata.MessageId != item.MessageId
            || string.IsNullOrWhiteSpace(item.MessageId)
            || string.IsNullOrWhiteSpace(metadata.AggregateId)
            || metadata.MetadataVersion != 1 || metadata.PayloadVersion is not (null or 1)
            || !string.Equals(metadata.SerializationFormat, "json", StringComparison.OrdinalIgnoreCase)
            || !HasUnprotectedPayload(envelope.Extensions))
        {
            throw new InvalidOperationException("Time Entry rejection envelope does not match the delivered evidence.");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(envelope.Payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.EnumerateObject().MoveNext())
            {
                return new(metadata.AggregateId);
            }
        }
        catch (JsonException)
        {
            // Report the same failure for malformed JSON without retaining payload details.
        }

        throw new InvalidOperationException("Time Entry rejection envelope does not contain a reason-free marker.");
    }

    private static EventEnvelope? RejectionEnvelope(object payload)
        => payload is EventEnvelope envelope && envelope.Metadata.EventTypeName?.Split(',', 2)[0] is
            ("Hexalith.Timesheets.Server.MagicLinks.MagicLinkCommitRejected" or "MagicLinkCommitRejected")
            ? envelope : null;

    private static bool HasUnprotectedPayload(IReadOnlyDictionary<string, string> extensions)
    {
        if (!extensions.TryGetValue(EventStorePayloadProtectionMetadataCarrier.ExtensionKey, out string? serialized))
        {
            return true; // An envelope without the extension uses legacy unprotected storage.
        }

        if (string.IsNullOrWhiteSpace(serialized))
        {
            return false;
        }

        var metadata = EventStorePayloadProtectionMetadataCarrier.Read(serialized);
        return _unprotected.Equals(metadata) || _legacyUnprotected.Equals(metadata);
    }

    private static bool IsPeriodDecision(object payload, TimesheetPeriodId timesheetPeriodId)
        => payload switch
        {
            TimesheetPeriodApproved approved => approved.TimesheetPeriodId == timesheetPeriodId,
            TimesheetPeriodRejected rejected => rejected.TimesheetPeriodId == timesheetPeriodId,
            _ => false
        };

    private static TimesheetPeriodApprovalState PeriodState(
        object? periodDecisionEvent,
        TimesheetPeriodApprovalState submittedState)
        => periodDecisionEvent switch
        {
            TimesheetPeriodApproved approved => approved.PeriodState,
            TimesheetPeriodRejected rejected => rejected.PeriodState,
            _ => submittedState
        };

    private static TimesheetPeriodApprovalDecisionEvidence? ToDecisionEvidence(object? periodDecisionEvent)
        => periodDecisionEvent switch
        {
            TimesheetPeriodApproved approved => new StoredTimesheetPeriodDecision(Approved: approved).ToReviewEvidence(),
            TimesheetPeriodRejected rejected => new StoredTimesheetPeriodDecision(Rejected: rejected).ToReviewEvidence(),
            _ => null
        };

    private static List<TimesheetPeriodProjectionEvent> Deduplicate(
        IEnumerable<TimesheetPeriodProjectionEvent> events)
    {
        Dictionary<string, object> appliedMessages = new(StringComparer.Ordinal);
        List<TimesheetPeriodProjectionEvent> ordered = [];

        foreach (TimesheetPeriodProjectionEvent projectionEvent in events
            .OrderBy(static item => item.SequenceNumber))
        {
            var marker = RejectionEnvelope(projectionEvent.Payload);
            if (marker is not null)
            {
                // Validate before a duplicate delivery can hide incompatible evidence.
                _ = RejectionOwner(new(projectionEvent.MessageId, projectionEvent.SequenceNumber,
                    marker, projectionEvent.TenantId));
            }

            if (string.IsNullOrWhiteSpace(projectionEvent.MessageId))
            {
                continue;
            }

            if (appliedMessages.TryGetValue(projectionEvent.MessageId, out var previous))
            {
                var previousMarker = RejectionEnvelope(previous);
                if ((marker is not null || previousMarker is not null)
                    && (marker is null || previousMarker is null || !SameMarker(marker, previousMarker)))
                {
                    throw new InvalidOperationException("Time Entry rejection message has conflicting deliveries.");
                }

                continue;
            }

            appliedMessages.Add(projectionEvent.MessageId, projectionEvent.Payload);
            ordered.Add(projectionEvent);
        }

        return ordered;
    }

    private static bool SameMarker(EventEnvelope first, EventEnvelope second)
        => first.Metadata == second.Metadata && first.Payload.AsSpan().SequenceEqual(second.Payload)
            && first.Extensions.Count == second.Extensions.Count
            && first.Extensions.All(item => second.Extensions.TryGetValue(item.Key, out var value) && value == item.Value);
}
