using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;

namespace Hexalith.Timesheets.Contracts.Models;

public sealed record TimesheetPeriodSummaryReadModel(
    TimesheetPeriodId TimesheetPeriodId,
    TenantReference Tenant,
    PartyReference Contributor,
    PartyReference Submitter,
    DateTimeOffset SubmittedAtUtc,
    TimesheetPeriodKind PeriodKind,
    string PeriodKey,
    DateOnly LocalStartDate,
    DateOnly LocalEndDate,
    string TenantTimeZoneId,
    IReadOnlyList<TimeEntryId> IncludedTimeEntryIds,
    TimesheetPeriodApprovalState PeriodState,
    ProjectionFreshnessMetadata ProjectionFreshness)
{
    /// <summary>Gets the grouped state seen by the projection, without implying the entry effects completed.</summary>
    public TimesheetPeriodApprovalState ProjectedPeriodState { get; init; }

    /// <summary>Gets the raw grouped decision seen by the projection, when present.</summary>
    public TimesheetPeriodApprovalDecisionEvidence? ProjectedPeriodDecision { get; init; }

    /// <summary>Gets the submission verification state from authoritative owner history.</summary>
    public TimesheetPeriodOperationStatus SubmissionStatus { get; init; }

    /// <summary>Gets the review verification state from authoritative owner history.</summary>
    public TimesheetPeriodOperationStatus ReviewStatus { get; init; }

    public IReadOnlyList<TimesheetPeriodBlockingEntryGuidance> BlockingGuidance { get; init; } = [];

    public IReadOnlyList<TimesheetPeriodEntrySummary> EntrySummaries { get; init; } = [];

    public IReadOnlyList<TimeEntryId> IncompleteEntryEvidenceIds { get; init; } = [];

    public TimesheetPeriodApprovalDecisionEvidence? PeriodDecision { get; init; }

    public IReadOnlyList<TimeEntryId> AffectedEntryIds { get; init; } = [];
}
