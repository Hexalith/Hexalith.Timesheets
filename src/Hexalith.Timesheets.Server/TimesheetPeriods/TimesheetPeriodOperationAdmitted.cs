using Hexalith.EventStore.Contracts.Events;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.TimesheetPeriods;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>The operation's immutable intent, full roster, original attribution, and owner fences.</summary>
/// <param name="Intent">The canonical, actor-bound operation.</param>
/// <param name="Boundary">The admitted tenant-local period window.</param>
/// <param name="ExpectedPeriodSequence">The period owner fence for the grouped decision.</param>
/// <param name="PeriodDecision">The exact grouped event with its original attribution.</param>
/// <param name="Entries">The complete roster and expected evidence for each member.</param>
internal sealed record TimesheetPeriodOperationAdmitted(
    AdmitTimesheetPeriodOperation Intent,
    TenantLocalPeriodBoundary Boundary,
    long ExpectedPeriodSequence,
    StoredTimesheetPeriodDecision PeriodDecision,
    IReadOnlyList<PeriodEntryEffect> Entries) : IEventPayload;
