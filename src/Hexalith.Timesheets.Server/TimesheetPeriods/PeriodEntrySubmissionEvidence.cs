using Hexalith.Timesheets.Contracts.Events.TimeEntries;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Captures the historical event establishing an entry was already submitted at admission.</summary>
/// <param name="Sequence">The submission's owner sequence.</param>
/// <param name="MessageId">The stored event's unique message ID.</param>
/// <param name="CorrelationId">The stored event's operation correlation.</param>
/// <param name="CausationId">The stored event's causation lineage.</param>
/// <param name="UserId">The stored event's user attribution.</param>
/// <param name="Event">The exact stored submission payload.</param>
internal sealed record PeriodEntrySubmissionEvidence(
    long Sequence, string MessageId, string? CorrelationId, string? CausationId, string? UserId, TimeEntrySubmitted Event);
