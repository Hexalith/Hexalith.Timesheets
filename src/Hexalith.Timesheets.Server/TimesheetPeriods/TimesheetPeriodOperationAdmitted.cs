using Hexalith.EventStore.Contracts.Events;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.TimesheetPeriods;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>The operation's immutable intent, full roster, original attribution, and owner fences.</summary>
internal sealed record TimesheetPeriodOperationAdmitted(
    AdmitTimesheetPeriodOperation Intent,
    TenantLocalPeriodBoundary Boundary,
    long ExpectedPeriodSequence,
    StoredTimesheetPeriodDecision PeriodDecision,
    IReadOnlyList<PeriodEntryEffect> Entries) : IEventPayload;
