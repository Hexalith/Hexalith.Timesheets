using System.Text.Json.Serialization;

namespace Hexalith.Timesheets.Contracts.ValueObjects;

/// <summary>Describes the durable verification of a whole-period operation.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TimesheetPeriodOperationStatus>))]
public enum TimesheetPeriodOperationStatus
{
    /// <summary>No admitted operation was found.</summary>
    NotAdmitted = 0,

    /// <summary>An operation was admitted, but one or more matching effects were not found.</summary>
    Pending = 1,

    /// <summary>Every expected owner effect was verified in history.</summary>
    Completed = 2,

    /// <summary>The request or an owner's history conflicts with the admitted operation.</summary>
    Conflict = 3,

    /// <summary>Authoritative evidence could not be read.</summary>
    Unavailable = 4
}
