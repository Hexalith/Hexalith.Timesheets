using Hexalith.Timesheets.Contracts.Models;
using Hexalith.Timesheets.Contracts.ValueObjects;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Reports independently verified grouped and entry evidence for an admission.</summary>
internal sealed record PeriodOperationReconciliation(
    TimesheetPeriodOperationStatus Status,
    bool PeriodWritten,
    IReadOnlyList<TimeEntryId> MissingEffects,
    IReadOnlyList<TimesheetPeriodEntrySummary> VerifiedEntries);
