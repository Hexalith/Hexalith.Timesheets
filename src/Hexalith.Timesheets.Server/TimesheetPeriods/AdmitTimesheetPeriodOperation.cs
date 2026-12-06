using System.Text.Json.Serialization;

using Hexalith.Timesheets.Contracts.Commands.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>The typed workload intent for admitting one whole-period operation.</summary>
/// <param name="Tenant">The tenant bound to the workload command.</param>
/// <param name="Actor">The actor authenticated at the workload boundary.</param>
/// <param name="Contributor">The contributor bound to the operation.</param>
/// <param name="Submission">The submission intent, if applicable.</param>
/// <param name="Approval">The approval intent, if applicable.</param>
/// <param name="Rejection">The rejected entries and reasons, if applicable.</param>
public sealed record AdmitTimesheetPeriodOperation(
    TenantReference Tenant,
    PartyReference Actor,
    PartyReference Contributor,
    SubmitTimesheetPeriod? Submission = null,
    ApproveTimesheetPeriod? Approval = null,
    RejectTimesheetPeriod? Rejection = null)
{
    /// <summary>Gets the period identified by the one supplied action.</summary>
    [JsonIgnore]
    internal TimesheetPeriodId PeriodId => (Submission, Approval, Rejection) switch
    {
        ({ } item, null, null) => item.TimesheetPeriodId,
        (null, { } item, null) => item.TimesheetPeriodId,
        (null, null, { } item) => item.TimesheetPeriodId,
        _ => throw new InvalidOperationException("Exactly one period action is required.")
    };

    /// <summary>Gets the review reservation, or null for a submission.</summary>
    [JsonIgnore]
    internal TimesheetPeriodApprovalDecisionId? DecisionId =>
        Approval?.TimesheetPeriodApprovalDecisionId ?? Rejection?.TimesheetPeriodApprovalDecisionId;

    /// <summary>Checks the shape required at the workload boundary before reading any owner.</summary>
    [JsonIgnore]
    internal bool IsWellFormed => Tenant is not null && Actor is not null && Contributor is not null
        && (Submission, Approval, Rejection) switch
        {
            ({ TimesheetPeriodId: not null, Period: not null, TimeEntryIds: { Count: > 0 } ids } submission, null, null)
                => submission.Contributor == Contributor && ids.All(TimesheetPeriodLineage.IsEntryOwner)
                    && ids.Distinct().Count() == ids.Count,
            (null, { TimesheetPeriodId: not null, TimesheetPeriodApprovalDecisionId: not null }, null) => true,
            (null, null, { TimesheetPeriodId: not null, TimesheetPeriodApprovalDecisionId: not null,
                Reason: not null, RejectedEntries: { Count: > 0 } entries })
                => entries.All(entry => entry is { Reason: not null } && TimesheetPeriodLineage.IsEntryOwner(entry.TimeEntryId))
                    && entries.Select(entry => entry.TimeEntryId).Distinct().Count() == entries.Count,
            _ => false
        };

    /// <summary>Normalizes only the dimensions where order is not part of intent.</summary>
    internal AdmitTimesheetPeriodOperation Canonicalize() => this with
    {
        Submission = Submission is { TimeEntryIds: { } entries } && !entries.Any(item => item is null)
            ? Submission with { TimeEntryIds = entries.OrderBy(item => item.Value, StringComparer.Ordinal).ToArray() }
            : Submission,
        Rejection = Rejection is { RejectedEntries: { } entriesToReject } && !entriesToReject.Any(item => item?.TimeEntryId is null)
            ? Rejection with { RejectedEntries = entriesToReject.OrderBy(item => item.TimeEntryId.Value, StringComparer.Ordinal).ToArray() }
            : Rejection
    };
}
