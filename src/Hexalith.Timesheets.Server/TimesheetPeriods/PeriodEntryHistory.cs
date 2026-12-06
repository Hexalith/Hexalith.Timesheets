using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Server.TimeEntries;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>An exact owner history and its current reconstructed state.</summary>
/// <param name="Events">The complete, scoped sequence of stored owner events.</param>
/// <param name="State">The Time Entry state folded from those events.</param>
internal sealed record PeriodEntryHistory(StreamReadEvent[] Events, TimeEntryState State);
