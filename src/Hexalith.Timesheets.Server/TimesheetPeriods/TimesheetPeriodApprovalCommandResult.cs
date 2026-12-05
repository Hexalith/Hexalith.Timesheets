using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.Authorization;
using Hexalith.Timesheets.Server.TimeEntries;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

public sealed record TimesheetPeriodApprovalCommandResult(
    TimesheetsAuthorizationDecision Authorization,
    ApprovalAuthorityResolutionResult? AuthorityResolution,
    TimesheetsDomainResult? PeriodResult,
    IReadOnlyList<TimeEntryApprovalCommandResult> EntryResults,
    IReadOnlyList<TimesheetPeriodBlockingEntryGuidance> BlockingGuidance)
{
    /// <summary>Gets the authoritative whole-period outcome, or NotAdmitted for a planning result.</summary>
    public TimesheetPeriodOperationStatus RecoveryStatus { get; init; }

    /// <summary>Gets whether all expected owner effects were verified in durable history.</summary>
    public bool IsCompleted => RecoveryStatus == TimesheetPeriodOperationStatus.Completed;

    public bool WasPeriodDispatched => Authorization.IsAuthorized
        && AuthorityResolution is { IsAllowed: true }
        && PeriodResult is { IsSuccess: true };

    public bool HasAcceptedEntryEvents => EntryResults.Any(static entry =>
        entry.DomainResult is { IsSuccess: true });

    public bool HasBlockedEntries => BlockingGuidance.Count > 0;
}
