namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Holds a fully validated admission or the existing planner's refusal and field guidance.</summary>
internal sealed record TimesheetPeriodPlan(
    TimesheetPeriodOperationAdmitted? Admission = null,
    TimesheetPeriodSubmissionCommandResult? SubmissionResult = null,
    TimesheetPeriodApprovalCommandResult? ReviewResult = null);
