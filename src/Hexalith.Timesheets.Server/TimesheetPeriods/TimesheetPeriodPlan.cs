namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Holds a fully validated admission or the existing planner's refusal and field guidance.</summary>
/// <param name="Admission">The admission to reserve in the period journal, when validation succeeded.</param>
/// <param name="SubmissionResult">The submission planner's refusal or guidance, if applicable.</param>
/// <param name="ReviewResult">The review planner's refusal or guidance, if applicable.</param>
internal sealed record TimesheetPeriodPlan(
    TimesheetPeriodOperationAdmitted? Admission = null,
    TimesheetPeriodSubmissionCommandResult? SubmissionResult = null,
    TimesheetPeriodApprovalCommandResult? ReviewResult = null);
