namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Describes whether an authorized period summary was available for disclosure.</summary>
public enum TimesheetPeriodSummaryQueryOutcome
{
    NotFoundOrDenied = 0,
    Disclosed = 1,

    /// <summary>The tenant gate passed, but the authoritative owner could not be reached.</summary>
    Unavailable = 2
}
