namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Describes whether an authorized period summary was available for disclosure.</summary>
public enum TimesheetPeriodSummaryQueryOutcome
{
    /// <summary>The requested period was not found or cannot be disclosed to the caller.</summary>
    NotFoundOrDenied = 0,

    /// <summary>The response carries an authorized summary shaped by the available owner evidence.</summary>
    Disclosed = 1,

    /// <summary>The tenant gate passed, but the authoritative owner could not be reached.</summary>
    Unavailable = 2
}
