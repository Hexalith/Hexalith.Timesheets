using System.Text.Json.Serialization;

using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.ValueObjects;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Records the observed owner cut and the required effect, if any, for one roster member.</summary>
/// <param name="EntryId">The roster member's Time Entry ID.</param>
/// <param name="ExpectedSequence">The exact owner sequence observed before this operation's effect.</param>
/// <param name="Submit">The expected entry submission, if any.</param>
/// <param name="Approve">The expected entry approval, if any.</param>
/// <param name="Reject">The expected entry rejection, if any.</param>
/// <param name="PreSubmitted">The submission establishing an already submitted member at the admitted cut.</param>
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
