using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.Authorization;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Internal shared carrier for submission and review command outcomes.</summary>
internal sealed record PeriodCommandRecoveryOutcome(
    TimesheetsAuthorizationDecision Authorization,
    TimesheetPeriodOperationStatus Status = TimesheetPeriodOperationStatus.NotAdmitted,
    ApprovalAuthorityResolutionResult? Authority = null,
    TimesheetsDomainResult? PeriodResult = null,
    IReadOnlyList<PeriodEntryEffect>? Effects = null,
    TimesheetPeriodPlan? Plan = null)
{
    /// <summary>Gets effects proved against exact owner history.</summary>
    internal IReadOnlyList<PeriodEntryEffect> VerifiedEffects => Effects ?? [];
}
