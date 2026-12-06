using System.Globalization;
using System.Text.Json;

using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Security;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.TimesheetPeriods;
using Hexalith.Timesheets.Server.TimeEntries;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Replays the period owner and enforces the single submission and review reservations.</summary>
internal sealed class TimesheetPeriodJournal
{
    /// <summary>Gets the latest replayed owner sequence.</summary>
    internal long Sequence { get; private set; }

    /// <summary>Gets the submission intent, even before the period decision has been written.</summary>
    internal TimesheetPeriodOperationAdmitted? Submission { get; private set; }

    /// <summary>Gets the single admitted review, when present.</summary>
    internal TimesheetPeriodOperationAdmitted? Review { get; private set; }

    /// <summary>Gets whether the grouped submission matches its admission and scoped lineage.</summary>
    internal bool SubmissionWritten { get; private set; }

    /// <summary>Gets whether the grouped review matches its admission and scoped lineage.</summary>
    internal bool ReviewWritten { get; private set; }

    /// <summary>Gets pure aggregate state reconstructed only from grouped decisions.</summary>
    internal TimesheetPeriodState State { get; } = new();

    /// <summary>Gets the contributor bound by the period admission.</summary>
    internal PartyReference? Contributor => Submission?.Intent.Contributor;

    /// <summary>Uses the currently serialized actor turn instead of querying its locked owner stream.</summary>
    internal static TimesheetPeriodJournal FoldCurrent(DomainServiceCurrentState? current, TenantReference tenant, TimesheetPeriodId id,
        string domain)
    {
        if (current is null)
        {
            return new();
        }

        string owner = TimesheetPeriodLineage.Owner(id);
        if (current.LastSnapshotSequence != 0 || current.SnapshotState is not null
            || current.CurrentSequence != current.Events.Count
            || current.Events.Where((item, index) => item.Metadata.SequenceNumber != index + 1
                || item.Metadata.TenantId != tenant.TenantId || item.Metadata.Domain != domain
                || item.Metadata.AggregateId != owner).Any())
        {
            throw InvalidJournal();
        }

        return Fold(current.Events.Select(item => new StreamReadEvent(item.Metadata.SequenceNumber,
            item.Metadata.EventTypeName, item.Payload, item.Metadata.SerializationFormat, item.Metadata.MetadataVersion,
            item.Metadata.MessageId, item.Metadata.CorrelationId, item.Metadata.CausationId, item.Metadata.Timestamp,
            item.Metadata.UserId, EventStorePayloadProtectionMetadataCarrier.Read(item.Extensions))
        {
            PayloadVersion = item.Metadata.PayloadVersion,
            GlobalPosition = item.Metadata.GlobalPosition
        }).ToArray(), tenant, id);
    }

    /// <summary>Validates journal order, binding and the kind and exact payload of each grouped effect.</summary>
    internal static TimesheetPeriodJournal Fold(StreamReadEvent[] events, TenantReference tenant, TimesheetPeriodId id)
    {
        var journal = new TimesheetPeriodJournal();
        foreach (StreamReadEvent item in events)
        {
            if (item is null || item.SequenceNumber != journal.Sequence + 1
                || string.IsNullOrWhiteSpace(item.EventTypeName))
            {
                throw InvalidJournal();
            }

            journal.Sequence = item.SequenceNumber;
            switch (item.EventTypeName.Split(',', 2)[0])
            {
                case var type when type == typeof(TimesheetPeriodOperationAdmitted).FullName:
                    var admitted = Decode<TimesheetPeriodOperationAdmitted>(item);
                    if (admitted.Intent is not { Actor: not null, Contributor: not null } intent
                        || intent.Tenant != tenant || intent.PeriodId != id
                        || admitted.PeriodDecision is null || admitted.Boundary is null || admitted.Entries is null
                        || admitted.ExpectedPeriodSequence != item.SequenceNumber
                        || !TimesheetPeriodLineage.IsStep(item,
                            TimesheetPeriodLineage.Step(tenant, id, intent.DecisionId, "admit"), intent.Actor))
                    {
                        throw InvalidJournal();
                    }

                    if (item.SequenceNumber == 1 && intent.Submission is { Period: { } period } submission
                        && admitted.PeriodDecision.Event is TimesheetPeriodSubmitted submitted
                        && submission.Contributor == intent.Contributor && submitted.Contributor == submission.Contributor
                        && submitted.Tenant == tenant && submitted.TimesheetPeriodId == id
                        && submitted.Submitter == intent.Actor && submitted.SubmittedAtUtc.Offset == TimeSpan.Zero
                        && submitted.PeriodState == TimesheetPeriodApprovalState.Submitted
                        && period.PeriodKind is TimesheetPeriodKind.Weekly or TimesheetPeriodKind.Monthly
                        && period.PeriodKind == submitted.PeriodKind && period.LocalAnchorDate >= submitted.LocalStartDate
                        && period.LocalAnchorDate <= submitted.LocalEndDate
                        && HasCanonicalBoundary(submitted) && !string.IsNullOrWhiteSpace(submitted.TenantTimeZoneId)
                        && admitted.Boundary == new TenantLocalPeriodBoundary(submitted.PeriodKind, submitted.PeriodKey,
                            submitted.LocalStartDate, submitted.LocalEndDate, submitted.TenantTimeZoneId)
                        && HasRoster(admitted, submission.TimeEntryIds)
                        && submitted.IncludedTimeEntryIds is { } submittedIds && submittedIds.SequenceEqual(submission.TimeEntryIds)
                        && HasSubmissionEffects(admitted, submitted))
                    {
                        journal.Submission = admitted;
                    }
                    else if (item.SequenceNumber == 3 && journal.SubmissionWritten && admitted.Intent.DecisionId is not null
                        && admitted.Intent.Contributor == journal.Contributor && admitted.Boundary == journal.State.Boundary
                        && HasRoster(admitted, journal.State.IncludedTimeEntryIds)
                        && MatchesReview(admitted, journal.State))
                    {
                        journal.Review = admitted;
                    }
                    else
                    {
                        throw InvalidJournal();
                    }

                    break;
                case var type when type == typeof(StoredTimesheetPeriodDecision).FullName:
                    var decision = Decode<StoredTimesheetPeriodDecision>(item);
                    TimesheetPeriodOperationAdmitted? expected = item.SequenceNumber switch
                    {
                        2 => journal.Submission,
                        4 => journal.Review,
                        _ => null
                    };
                    if (expected is null || item.SequenceNumber != expected.ExpectedPeriodSequence + 1
                        || !TimesheetPeriodLineage.Same(expected.PeriodDecision, decision)
                        || !TimesheetPeriodLineage.IsStep(item,
                            TimesheetPeriodLineage.Step(tenant, id, expected.Intent.DecisionId, "period"), expected.Intent.Actor))
                    {
                        throw InvalidJournal();
                    }

                    switch (decision.Event)
                    {
                        case TimesheetPeriodSubmitted committedSubmission:
                            journal.State.Apply(committedSubmission);
                            journal.SubmissionWritten = true;
                            break;
                        case TimesheetPeriodApproved approved:
                            journal.State.Apply(approved);
                            journal.ReviewWritten = true;
                            break;
                        case TimesheetPeriodRejected rejected:
                            journal.State.Apply(rejected);
                            journal.ReviewWritten = true;
                            break;
                    }

                    break;
                default:
                    // A legacy grouped decision with no admitted effects is not proof of completion.
                    throw InvalidJournal();
            }
        }

        return journal;
    }

    private static bool HasCanonicalBoundary(TimesheetPeriodSubmitted submitted)
    {
        var start = submitted.LocalStartDate;
        var end = submitted.LocalEndDate;
        return submitted.PeriodKind switch
        {
            TimesheetPeriodKind.Weekly => end.DayNumber - start.DayNumber == 6
                && submitted.PeriodKey == string.Create(CultureInfo.InvariantCulture, $"{start:yyyy-MM-dd}/{end:yyyy-MM-dd}"),
            TimesheetPeriodKind.Monthly => start.Day == 1
                && end == new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month))
                && submitted.PeriodKey == string.Create(CultureInfo.InvariantCulture, $"{start:yyyy-MM}"),
            _ => false
        };
    }

    private static bool HasRoster(TimesheetPeriodOperationAdmitted admitted, IReadOnlyList<TimeEntryId>? ids)
        => ids is { Count: > 0 } && admitted.Entries.Count == ids.Count && ids.Distinct().Count() == ids.Count
            && admitted.Entries.All(item => item is not null && item.ExpectedSequence > 0 && TimesheetPeriodLineage.IsEntryOwner(item.EntryId))
            && admitted.Entries.Select(item => item.EntryId).SequenceEqual(ids);

    private static bool HasSubmissionEffects(TimesheetPeriodOperationAdmitted admitted, TimesheetPeriodSubmitted submitted)
        => admitted.Entries.All(effect => effect.Approve is null && effect.Reject is null
            && (effect.PreSubmitted is { } preSubmitted
                ? effect.Submit is null && preSubmitted is { Event: not null, Sequence: > 0 }
                    && preSubmitted.Sequence <= effect.ExpectedSequence && !string.IsNullOrWhiteSpace(preSubmitted.MessageId)
                    && preSubmitted.Event.TimeEntryId == effect.EntryId
                    && preSubmitted.Event.Tenant == submitted.Tenant && preSubmitted.Event.ApprovalState == TimeEntryApprovalState.Submitted
                : effect.Submit == new TimeEntrySubmitted(effect.EntryId, submitted.Submitter, submitted.Tenant,
                    submitted.SubmittedAtUtc, new(submitted.TimesheetPeriodId.Value),
                    TimeEntrySubmissionScope.TimesheetPeriod, TimeEntryApprovalState.Submitted)));

    private static bool MatchesReview(TimesheetPeriodOperationAdmitted admitted, TimesheetPeriodState state)
    {
        var intent = admitted.Intent;
        var decision = admitted.PeriodDecision.Event;
        // Check the persisted decision against the pure aggregate as well as against each
        // entry's expected transition. Equality by itself also accepts matching nulls.
        var planned = decision switch
        {
            TimesheetPeriodApproved approved when intent.Approval is { } command =>
                TimesheetPeriod.Handle(command, state, intent.Actor, intent.Tenant, approved.DecidedAtUtc, approved.AuthoritySource),
            TimesheetPeriodRejected rejected when intent.Rejection is { RejectedEntries: { Count: > 0 } } command =>
                TimesheetPeriod.Handle(command, state, intent.Actor, intent.Tenant, rejected.DecidedAtUtc, rejected.AuthoritySource),
            _ => null
        };
        if (planned?.Events is not [var replayed] || !TimesheetPeriodLineage.Same(replayed, decision))
        {
            return false;
        }

        return decision switch
        {
            TimesheetPeriodApproved approved => admitted.Entries.All(effect =>
                effect.Submit is null && effect.Reject is null && effect.PreSubmitted is null
                    && effect.Approve == new TimeEntryApproved(effect.EntryId, approved.Approver, approved.Tenant,
                        approved.DecidedAtUtc, new(approved.TimesheetPeriodApprovalDecisionId.Value),
                        TimeEntryApprovalState.Approved, approved.AuthoritySource, TimeEntryApprovalScope.TimesheetPeriod)),
            TimesheetPeriodRejected rejected => admitted.Entries.All(effect =>
                effect.Submit is null && effect.Approve is null && effect.PreSubmitted is null
                    && effect.Reject == (rejected.RejectedEntries.SingleOrDefault(item => item.TimeEntryId == effect.EntryId) is { } selected
                        ? new TimeEntryRejected(effect.EntryId, rejected.Approver, rejected.Tenant,
                            rejected.DecidedAtUtc, new(rejected.TimesheetPeriodApprovalDecisionId.Value),
                            TimeEntryApprovalState.Rejected, rejected.AuthoritySource, TimeEntryApprovalScope.TimesheetPeriod, selected.Reason)
                        : null)),
            _ => false
        };
    }

    private static T Decode<T>(StreamReadEvent item) where T : class
        => string.Equals(item.SerializationFormat, "json", StringComparison.OrdinalIgnoreCase)
            && item.Payload is not null && TimeEntryOwnerReplay.HasSupportedEventMetadata(item)
            ? JsonSerializer.Deserialize<T>(item.Payload, TimeEntryOwnerReplay.StrictJsonOptions) ?? throw InvalidJournal()
            : throw InvalidJournal();

    private static InvalidOperationException InvalidJournal() => new("Incompatible Timesheet Period owner history.");
}
