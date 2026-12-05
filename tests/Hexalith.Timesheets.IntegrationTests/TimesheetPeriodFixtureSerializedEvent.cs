using Hexalith.EventStore.Contracts.Events;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Seeds an existing bare event shape through the EventStore actor.</summary>
internal sealed record TimesheetPeriodFixtureSerializedEvent(string EventTypeName, byte[] PayloadBytes) : ISerializedEventPayload
{
    public string SerializationFormat => "json";
}
