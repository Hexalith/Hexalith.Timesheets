using System.Text.Json;

using Hexalith.EventStore.Contracts.Security;
using Hexalith.EventStore.Contracts.Streams;
using Hexalith.Timesheets.Contracts.Events.MagicLinks;
using Hexalith.Timesheets.Contracts.Events.TimeEntries;
using Hexalith.Timesheets.Contracts.References;
using Hexalith.Timesheets.Contracts.ValueObjects;
using Hexalith.Timesheets.ReadModels.TimeEntries;
using Hexalith.Timesheets.Server.MagicLinks;

namespace Hexalith.Timesheets.Server.TimeEntries;

/// <summary>Reads and folds the supported EventStore payloads for Time Entry and capability history.</summary>
internal static class TimeEntryOwnerReplay
{
    private static readonly JsonSerializerOptions _legacyJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly EventStorePayloadProtectionMetadata _unprotected = EventStorePayloadProtectionMetadata.Unprotected();
    private static readonly EventStorePayloadProtectionMetadata _legacyUnprotected = EventStorePayloadProtectionMetadataCarrier.Legacy();

    private static readonly Type[] _capabilityEventTypes =
    [
        typeof(MagicLinkConfirmationCapabilityIssued), typeof(MagicLinkConfirmationCapabilityUsed),
        typeof(MagicLinkConfirmationCapabilityRevoked), typeof(MagicLinkConfirmationCapabilityExpired),
        typeof(MagicLinkCommitRejected)
    ];

    private static readonly Type[] _ownerEventTypes =
    [
        typeof(TimeEntryRecorded), typeof(TimeEntrySubmitted), typeof(TimeEntryContributorConfirmed),
        typeof(TimeEntryAdjustedThroughMagicLink), typeof(TimeEntryApproved), typeof(TimeEntryRejected),
        typeof(TimeEntryCorrected), typeof(TimeEntryApprovedCorrected),
        typeof(MagicLinkConfirmationCapabilityUsed), typeof(MagicLinkConfirmationCapabilityRevoked),
        typeof(MagicLinkConfirmationCapabilityExpired), typeof(MagicLinkCommitRejected)
    ];

    /// <summary>Gets the serializer options for exact external confirmation evidence.</summary>
    internal static JsonSerializerOptions StrictJsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };

    /// <summary>Decodes one event from a dedicated capability stream.</summary>
    internal static object ReadCapabilityEvent(StreamReadEvent streamEvent)
        => Deserialize(streamEvent, _capabilityEventTypes, requireExactEvidence: false);

    /// <summary>Decodes a Time Entry event and verifies its owner scope, or returns null for a rejection.</summary>
    internal static object? ReadOwnerEvent(
        StreamReadEvent streamEvent,
        TenantReference tenant,
        TimeEntryId timeEntryId,
        bool requireExactEvidence = false)
    {
        object payload = Deserialize(streamEvent, _ownerEventTypes, requireExactEvidence);
        if (payload is MagicLinkCommitRejected)
        {
            return null;
        }

        if (!MatchesTimeEntryIdentity(payload, tenant, timeEntryId))
        {
            throw new InvalidOperationException("A Time Entry event does not match the requested stream identity.");
        }

        return payload;
    }

    /// <summary>Folds the complete authoritative history for one Time Entry owner.</summary>
    internal static TimeEntryState Fold(
        StreamReadEvent[] events,
        TenantReference tenant,
        TimeEntryId timeEntryId,
        bool requireExactEvidence = false)
    {
        TimeEntryState state = new();
        foreach (StreamReadEvent streamEvent in events)
        {
            switch (ReadOwnerEvent(streamEvent, tenant, timeEntryId, requireExactEvidence))
            {
                case TimeEntryRecorded recorded:
                    state.Apply(recorded);
                    break;
                case TimeEntrySubmitted submitted:
                    state.Apply(submitted);
                    break;
                case TimeEntryContributorConfirmed confirmed:
                    state.Apply(confirmed);
                    break;
                case TimeEntryAdjustedThroughMagicLink adjusted:
                    if ((adjusted.PreviousValues.ActivityTypeScope is { } previousScope
                            && previousScope != state.ActivityTypeScope)
                        || (adjusted.AdjustedValues.ActivityTypeScope is { } adjustedScope
                            && adjustedScope != adjusted.ActivityTypeScope))
                    {
                        throw new InvalidOperationException(
                            "A Time Entry adjustment's explicit nested scopes do not match its authoritative scope lineage.");
                    }

                    state.Apply(adjusted);
                    break;
                case TimeEntryApproved approved:
                    state.Apply(approved);
                    break;
                case TimeEntryRejected rejected:
                    state.Apply(rejected);
                    break;
                case TimeEntryCorrected corrected:
                    state.Apply(corrected);
                    break;
                case TimeEntryApprovedCorrected corrected:
                    state.Apply(corrected);
                    break;
                case MagicLinkConfirmationCapabilityUsed used:
                    state.Apply(used);
                    break;
                case MagicLinkConfirmationCapabilityRevoked revoked:
                    state.Apply(revoked);
                    break;
                case MagicLinkConfirmationCapabilityExpired expired:
                    state.Apply(expired);
                    break;
            }
        }

        return state;
    }

    /// <summary>Checks supported event and payload versions and canonical unprotected metadata.</summary>
    internal static bool HasSupportedEventMetadata(StreamReadEvent streamEvent)
        => streamEvent.MetadataVersion == 1
            && (streamEvent.PayloadVersion is null or 1)
            && (streamEvent.ProtectionMetadata is null
                || _unprotected.Equals(streamEvent.ProtectionMetadata)
                || _legacyUnprotected.Equals(streamEvent.ProtectionMetadata));

    private static object Deserialize(StreamReadEvent streamEvent, Type[] eventTypes, bool requireExactEvidence)
    {
        string unqualifiedEventTypeName = streamEvent.EventTypeName.Split(',', 2)[0];
        (Type Stored, Type Domain)? stored = unqualifiedEventTypeName switch
        {
            var name when name == typeof(StoredMagicLinkIssued).FullName || name == nameof(StoredMagicLinkIssued) =>
                (typeof(StoredMagicLinkIssued), typeof(MagicLinkConfirmationCapabilityIssued)),
            var name when name == typeof(StoredMagicLinkUsed).FullName || name == nameof(StoredMagicLinkUsed) =>
                (typeof(StoredMagicLinkUsed), typeof(MagicLinkConfirmationCapabilityUsed)),
            var name when name == typeof(StoredMagicLinkRevoked).FullName || name == nameof(StoredMagicLinkRevoked) =>
                (typeof(StoredMagicLinkRevoked), typeof(MagicLinkConfirmationCapabilityRevoked)),
            var name when name == typeof(StoredMagicLinkExpired).FullName || name == nameof(StoredMagicLinkExpired) =>
                (typeof(StoredMagicLinkExpired), typeof(MagicLinkConfirmationCapabilityExpired)),
            var name when name == typeof(StoredTimeEntryConfirmed).FullName || name == nameof(StoredTimeEntryConfirmed) =>
                (typeof(StoredTimeEntryConfirmed), typeof(TimeEntryContributorConfirmed)),
            var name when name == typeof(StoredTimeEntryAdjusted).FullName || name == nameof(StoredTimeEntryAdjusted) =>
                (typeof(StoredTimeEntryAdjusted), typeof(TimeEntryAdjustedThroughMagicLink)),
            var name when name == typeof(StoredTimeEntryRecorded).FullName || name == nameof(StoredTimeEntryRecorded) =>
                (typeof(StoredTimeEntryRecorded), typeof(TimeEntryRecorded)),
            var name when name == typeof(StoredTimeEntrySubmitted).FullName || name == nameof(StoredTimeEntrySubmitted) =>
                (typeof(StoredTimeEntrySubmitted), typeof(TimeEntrySubmitted)),
            var name when name == typeof(StoredTimeEntryApproved).FullName || name == nameof(StoredTimeEntryApproved) =>
                (typeof(StoredTimeEntryApproved), typeof(TimeEntryApproved)),
            var name when name == typeof(StoredTimeEntryRejected).FullName || name == nameof(StoredTimeEntryRejected) =>
                (typeof(StoredTimeEntryRejected), typeof(TimeEntryRejected)),
            var name when name == typeof(StoredTimeEntryApprovedCorrected).FullName || name == nameof(StoredTimeEntryApprovedCorrected) =>
                (typeof(StoredTimeEntryApprovedCorrected), typeof(TimeEntryApprovedCorrected)),
            _ => null
        };
        Type? eventType = stored is { } matched && eventTypes.Contains(matched.Domain)
            ? matched.Stored
            : eventTypes.FirstOrDefault(type =>
            string.Equals(unqualifiedEventTypeName, type.Name, StringComparison.Ordinal)
            || string.Equals(unqualifiedEventTypeName, type.FullName, StringComparison.Ordinal));
        if (eventType is null)
        {
            throw new InvalidOperationException("The authoritative stream contains an unknown event type.");
        }

        if (!string.Equals(streamEvent.SerializationFormat, "json", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("A recognized EventStore event does not use JSON serialization.");
        }

        if (streamEvent.Payload is not { Length: > 0 })
        {
            throw new InvalidOperationException("A recognized EventStore event has an empty payload.");
        }

        if (requireExactEvidence && !HasSupportedEventMetadata(streamEvent))
        {
            throw new InvalidOperationException("A recognized EventStore event has unsupported metadata.");
        }

        if (requireExactEvidence && eventType == typeof(MagicLinkCommitRejected))
        {
            using JsonDocument document = JsonDocument.Parse(streamEvent.Payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().MoveNext())
            {
                throw new InvalidOperationException("An EventStore rejection does not contain a reason-free marker.");
            }

            return new MagicLinkCommitRejected();
        }

        object payload = (requireExactEvidence
            ? JsonSerializer.Deserialize(streamEvent.Payload, eventType, StrictJsonOptions)
            : DeserializeLegacy(streamEvent.Payload, eventType))
            ?? throw new InvalidOperationException("A recognized EventStore event has a null payload.");
        return payload switch
        {
            StoredMagicLinkIssued item => RequiredStoredEvent(item.Event),
            StoredMagicLinkUsed item => RequiredStoredEvent(item.Event),
            StoredMagicLinkRevoked item => RequiredStoredEvent(item.Event),
            StoredMagicLinkExpired item => RequiredStoredEvent(item.Event),
            StoredTimeEntryConfirmed item => RequiredStoredEvent(item.Event),
            StoredTimeEntryAdjusted item => RequiredStoredEvent(item.Event),
            StoredTimeEntryRecorded item => RequiredStoredEvent(item.Event),
            StoredTimeEntrySubmitted item => RequiredStoredEvent(item.Event),
            StoredTimeEntryApproved item => RequiredStoredEvent(item.Event),
            StoredTimeEntryRejected item => RequiredStoredEvent(item.Event),
            StoredTimeEntryApprovedCorrected item => RequiredStoredEvent(item.Event),
            _ => payload
        };
    }

    private static object? DeserializeLegacy(byte[] payload, Type eventType)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        return JsonSerializer.Deserialize(document.RootElement, eventType, _legacyJsonOptions);
    }

    private static T RequiredStoredEvent<T>(T? value)
        where T : class
        => value ?? throw new InvalidOperationException("An EventStore payload has no domain event.");

    private static bool MatchesTimeEntryIdentity(
        object payload,
        TenantReference tenant,
        TimeEntryId timeEntryId)
        => payload switch
        {
            TimeEntryRecorded item => item.TimeEntryId == timeEntryId,
            TimeEntrySubmitted item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            TimeEntryContributorConfirmed item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            TimeEntryAdjustedThroughMagicLink item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            TimeEntryApproved item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            TimeEntryRejected item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            TimeEntryCorrected item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            TimeEntryApprovedCorrected item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            MagicLinkConfirmationCapabilityUsed item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            MagicLinkConfirmationCapabilityRevoked item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            MagicLinkConfirmationCapabilityExpired item => item.Tenant == tenant && item.TimeEntryId == timeEntryId,
            _ => false
        };
}
