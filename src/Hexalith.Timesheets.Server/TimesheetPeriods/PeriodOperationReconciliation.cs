using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.ValueObjects;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Reports independently verified grouped and entry evidence for an admission.</summary>
/// <param name="Status">The operation status supported by the authorized owner evidence.</param>
/// <param name="PeriodWritten">Whether the exact admitted decision was verified on the period owner.</param>
/// <param name="MissingEffects">Authorized effects that have not yet been observed at the expected fence.</param>
/// <param name="VerifiedEntries">Authorized entry summaries backed by compatible owner histories.</param>
internal sealed record PeriodOperationReconciliation(
    TimesheetPeriodOperationStatus Status,
    bool PeriodWritten,
    IReadOnlyList<TimeEntryId> MissingEffects,
    IReadOnlyList<TimesheetPeriodEntrySummary> VerifiedEntries)
{
    /// <summary>Gets whether only retryable transport errors or safe readback lag caused this proof's unavailability.</summary>
    internal bool HasOnlyTransientUnavailability { get; init; }

    /// <summary>Gets previously proved effects that may be disclosed without establishing fresh completion.</summary>
    internal IReadOnlyList<TimeEntryId> RetainedEffectIds { get; init; } = [];
}
