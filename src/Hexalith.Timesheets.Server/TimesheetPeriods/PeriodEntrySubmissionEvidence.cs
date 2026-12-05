using Hexalith.Timesheets.Contracts.Events.TimeEntries;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Captures the historical event establishing an entry was already submitted at admission.</summary>
internal sealed record PeriodEntrySubmissionEvidence(
    long Sequence, string MessageId, string? CorrelationId, string? CausationId, string? UserId, TimeEntrySubmitted Event);
