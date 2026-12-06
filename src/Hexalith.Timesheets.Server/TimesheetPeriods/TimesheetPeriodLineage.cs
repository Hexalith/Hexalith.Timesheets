using System.Text.Json;

using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.Server.Exports;
using Hexalith.Timesheets.Server.MagicLinks;
using Hexalith.Timesheets.Server.TimeEntries;

namespace Hexalith.Timesheets.Server.TimesheetPeriods;

/// <summary>Separates logical period and effect identities from EventStore transport attempts.</summary>
internal static class TimesheetPeriodLineage
{
    private const string Prefix = "period-workflow-";

    /// <summary>Gets the period's disjoint owner address.</summary>
    internal static string Owner(TimesheetPeriodId id)
        => Prefix + MagicLinkDurableSubmissionService.CreateMessageId(id.Value);

    /// <summary>Checks whether the aggregate address is reserved for period workflow.</summary>
    internal static bool IsPeriodOwner(string? owner) => owner?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Rejects entry addresses that collide with reserved streams or are not valid EventStore IDs.</summary>
    internal static bool IsEntryOwner(TimeEntryId? id)
        => id?.Value is { Length: > 0 and <= 256 } value
            && char.IsAsciiLetterOrDigit(value[0]) && char.IsAsciiLetterOrDigit(value[^1])
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')
            && !IsPeriodOwner(value) && !ApprovedTimeExportReceipt.IsReceiptOwner(value);

    /// <summary>Gets the stable correlation identity for this tenant, operation, and step.</summary>
    internal static string Step(TenantReference tenant, TimesheetPeriodId period, TimesheetPeriodApprovalDecisionId? decision,
        string stage, TimeEntryId? entry = null)
        => MagicLinkDurableSubmissionService.CreateMessageId(JsonSerializer.Serialize(
            new[] { "period-workflow-v1", tenant.TenantId, period.Value, decision?.Value, stage, entry?.Value }));

    /// <summary>Matches exact event metadata to the scoped operation and its authenticated actor.</summary>
    internal static bool IsStep(StreamReadEvent item, string step, PartyReference actor)
        => TimeEntryOwnerReplay.HasSupportedEventMetadata(item)
            && item.CorrelationId == step && item.UserId == actor.PartyId
            && !string.IsNullOrWhiteSpace(item.CausationId);

    /// <summary>Compares typed payloads, including value equality for sequence members.</summary>
    internal static bool Same<T>(T left, T right)
        => JsonSerializer.SerializeToUtf8Bytes(left, JsonSerializerOptions.Web).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(right, JsonSerializerOptions.Web));
}
