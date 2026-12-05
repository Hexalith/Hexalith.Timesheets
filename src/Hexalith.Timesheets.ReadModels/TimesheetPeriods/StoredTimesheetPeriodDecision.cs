using System.Text.Json.Serialization;

using Hexalith.EventStore.Contracts.Events;
using Hexalith.Timesheets.Contracts.Events.TimesheetPeriods;
using Hexalith.Timesheets.Contracts.Models;

namespace Hexalith.Timesheets.ReadModels.TimesheetPeriods;

/// <summary>A grouped owner decision, separate from verification of its entry effects.</summary>
/// <param name="Submitted">The submission, when this is a submission decision.</param>
/// <param name="Approved">The approval, when this is an approval decision.</param>
/// <param name="Rejected">The rejection, when this is a rejection decision.</param>
public sealed record StoredTimesheetPeriodDecision(
    TimesheetPeriodSubmitted? Submitted = null,
    TimesheetPeriodApproved? Approved = null,
    TimesheetPeriodRejected? Rejected = null) : IEventPayload
{
    /// <summary>Unwraps the single grouped decision.</summary>
    [JsonIgnore]
    public object Event => (Submitted, Approved, Rejected) switch
    {
        ({ } item, null, null) => item,
        (null, { } item, null) => item,
        (null, null, { } item) => item,
        _ => throw new InvalidOperationException("The stored period payload must carry exactly one decision.")
    };

    /// <summary>Shapes the grouped review as display evidence, without asserting completion.</summary>
    public TimesheetPeriodApprovalDecisionEvidence? ToReviewEvidence() => Event switch
    {
        TimesheetPeriodApproved item => new(item.TimesheetPeriodId, item.TimesheetPeriodApprovalDecisionId,
            item.Approver, item.Tenant, item.DecidedAtUtc, item.PeriodState, item.AuthoritySource, item.IncludedTimeEntryIds),
        TimesheetPeriodRejected item => new TimesheetPeriodApprovalDecisionEvidence(item.TimesheetPeriodId,
            item.TimesheetPeriodApprovalDecisionId, item.Approver, item.Tenant, item.DecidedAtUtc, item.PeriodState,
            item.AuthoritySource, item.AffectedTimeEntryIds)
        {
            PeriodRejectionReason = item.Reason,
            RejectedEntries = item.RejectedEntries
        },
        _ => null
    };
}
