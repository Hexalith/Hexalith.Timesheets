using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Server.TimeEntries;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>An exact owner history and its current reconstructed state.</summary>
internal sealed record PeriodEntryHistory(StreamReadEvent[] Events, TimeEntryState State);
