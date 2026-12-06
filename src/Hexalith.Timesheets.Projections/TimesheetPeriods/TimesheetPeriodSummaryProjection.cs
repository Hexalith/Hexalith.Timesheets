using System.Globalization;
using System.Text.Json;

using Hexalith.EventStore.Contracts.Events;
using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Projections.TimeEntries;
using Hexalith.Timesheets.ReadModels.TimesheetPeriods;

namespace Hexalith.Timesheets.Projections.TimesheetPeriods;

public sealed class TimesheetPeriodSummaryProjection
{
    public const string ProjectionName = "timesheet-period-summary";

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
                complete ? evidence.ProjectionFreshness with { Cursor = "entry:" + sequence.ToString(CultureInfo.InvariantCulture) }
                    : ProjectionFreshnessMetadata.Rebuilding()));
        }

        ProjectionFreshnessMetadata freshness = incomplete.Count == 0
            ? ToFreshnessMetadata(checkpoint)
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
            ProjectedPeriodState = PeriodState(periodDecisionEvent, submitted.PeriodState),
            ProjectedPeriodDecision = ToDecisionEvidence(periodDecisionEvent)
        };
    }

    private static TimeEntryId? RejectionOwner(TimeEntryProjectionEvent item)
    {
        // This reason-free marker has no owner in its payload. Only the matching EventStore
        // envelope can establish which owner's sequence it fills without changing entry state.
        if (item.Payload is not EventEnvelope envelope
            || envelope.Metadata.EventTypeName.Split(',', 2)[0] is not
                ("Hexalith.Timesheets.Server.MagicLinks.MagicLinkCommitRejected" or "MagicLinkCommitRejected"))
        {
            return null;
        }

        var metadata = envelope.Metadata;
        if (metadata.TenantId != item.TenantId || metadata.Domain != "timesheets"
            || metadata.SequenceNumber != item.SequenceNumber || metadata.MessageId != item.MessageId
            || metadata.MetadataVersion != 1 || metadata.PayloadVersion is not (null or 1)
            || !string.Equals(metadata.SerializationFormat, "json", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Time Entry rejection envelope does not match the delivered evidence.");
        }

        using JsonDocument document = JsonDocument.Parse(envelope.Payload);
        if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().MoveNext())
        {
            throw new InvalidOperationException("Time Entry rejection envelope does not contain a reason-free marker.");
        }

        return new(metadata.AggregateId);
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
        HashSet<string> appliedMessageIds = new(StringComparer.Ordinal);
        List<TimesheetPeriodProjectionEvent> ordered = [];

        foreach (TimesheetPeriodProjectionEvent projectionEvent in events
            .OrderBy(static item => item.SequenceNumber))
        {
            if (string.IsNullOrWhiteSpace(projectionEvent.MessageId)
                || !appliedMessageIds.Add(projectionEvent.MessageId))
            {
                continue;
            }

            ordered.Add(projectionEvent);
        }

        return ordered;
    }

    private static ProjectionFreshnessMetadata ToFreshnessMetadata(TimesheetsProjectionCheckpoint checkpoint)
        => checkpoint.Freshness switch
        {
            ProjectionFreshness.Fresh => new(
                ProjectionFreshnessState.Fresh,
                checkpoint.SequenceNumber.ToString(CultureInfo.InvariantCulture),
                null,
                null),
            ProjectionFreshness.Rebuilding => ProjectionFreshnessMetadata.Rebuilding(),
            ProjectionFreshness.Stale => ProjectionFreshnessMetadata.Stale(
                checkpoint.SequenceNumber.ToString(CultureInfo.InvariantCulture)),
            ProjectionFreshness.Unavailable => ProjectionFreshnessMetadata.Unavailable(),
            _ => new(ProjectionFreshnessState.Unknown, null, null, "Projection freshness is unknown.")
        };
}
