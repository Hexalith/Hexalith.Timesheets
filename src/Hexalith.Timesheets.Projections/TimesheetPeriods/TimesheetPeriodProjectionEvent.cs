namespace Hexalith.Timesheets.Projections.TimesheetPeriods;

/// <summary>One period or entry delivery, with the original EventStore envelope for ownerless rejection markers.</summary>
public sealed record TimesheetPeriodProjectionEvent(
    string MessageId,
    long SequenceNumber,
    object Payload,
    string? TenantId);
