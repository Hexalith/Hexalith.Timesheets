using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hexalith.Timesheets.Server.Exports;

/// <summary>Prevents the v1 JSON writer from silently replacing lone surrogates in redacted row evidence.</summary>
internal sealed class ExportRowStringConverter : JsonConverter<string>
{
    /// <inheritdoc/>
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.GetString();

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        if (!ApprovedTimeExportReceipt.IsWellFormed(value))
        {
            throw new JsonException("Invalid UTF-16 in export row.");
        }

        writer.WriteStringValue(value);
    }
}
