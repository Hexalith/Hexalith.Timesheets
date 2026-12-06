using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.ActivityTypes;
using Hexalith.Timesheets.Server.ApprovalAuthority;
using Hexalith.Timesheets.Server.Authorization;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Internal shared carrier for submission and review command outcomes.</summary>
/// <param name="Authorization">The authorized scope or sanitized denial.</param>
/// <param name="Status">The whole-period status supported by owner evidence.</param>
/// <param name="Authority">The current review authority before admission or the original admitted attribution.</param>
/// <param name="PeriodResult">A verified grouped decision or a validation result.</param>
/// <param name="Effects">The verified entry effects, if any.</param>
/// <param name="Plan">A non-admitting planner result, if any.</param>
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
