using System.Text.Json.Serialization;

using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.ValueObjects;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Records the observed owner cut and the required effect, if any, for one roster member.</summary>
internal sealed record PeriodEntryEffect(
    TimeEntryId EntryId,
    long ExpectedSequence,
    TimeEntrySubmitted? Submit,
    TimeEntryApproved? Approve,
    TimeEntryRejected? Reject,
    PeriodEntrySubmissionEvidence? PreSubmitted)
{
    /// <summary>Gets the typed expected transition, if this member needs one.</summary>
    [JsonIgnore]
    internal object? Event => (object?)Submit ?? (object?)Approve ?? Reject;
}
