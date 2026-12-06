using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Asks an exact owner to commit its effect from durable admission, without caller-supplied event contents.</summary>
/// <param name="Tenant">The tenant bound to the workload command.</param>
/// <param name="Actor">The original actor, reauthenticated by the workload boundary.</param>
/// <param name="Contributor">The contributor bound to the admitted operation.</param>
/// <param name="PeriodId">The logical period ID.</param>
/// <param name="DecisionId">The review reservation, or null for submission.</param>
/// <param name="EntryId">The entry owner, or null for the grouped period owner.</param>
/// <param name="ExpectedSequence">The caller-replayed fence, rechecked against admission before use.</param>
public sealed record CommitTimesheetPeriodEffect(
    TenantReference Tenant,
    PartyReference Actor,
    PartyReference Contributor,
    TimesheetPeriodId PeriodId,
    TimesheetPeriodApprovalDecisionId? DecisionId,
    TimeEntryId? EntryId,
    long ExpectedSequence);
