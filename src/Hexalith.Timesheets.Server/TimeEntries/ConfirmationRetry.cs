using System.Text.Json;

using Hexalith.EventStore.Contracts.Commands;
using Hexalith.EventStore.Contracts.Results;

namespace Hexalith.Timesheets.Server.TimeEntries;

// WorkloadRetry v1 uses the existing workload wire contract. The pinned 7.5.1 gateway
// refuses the extension. It must never fall back to a newly generated transport ID.
internal static class ConfirmationRetry
{
    internal static Dictionary<string, string> Extensions()
        => new(StringComparer.Ordinal) { ["eventstore:workload-retry"] = "retry-v1" };

    internal static bool IsRetained(SubmitCommandResponse receipt, string original)
        => receipt.MessageId == original && receipt.CorrelationId == original
            && receipt.ResultPayloadOmissionReason is null
            && receipt.ResultPayload is { ValueKind: JsonValueKind.Object } payload
            && payload.TryGetProperty("workloadRetry", out JsonElement marker)
            && marker.ValueKind == JsonValueKind.String && marker.GetString() == "retained-v1";

    // Only the confirmedAtUtc audit instant may vary between attempts.
    internal sealed record AuthorityUnavailable() : DomainResult([])
    {
        public override string ResultPayload => "\"eventstore:authority-unavailable-v1:confirmedAtUtc\"";
    }
}
