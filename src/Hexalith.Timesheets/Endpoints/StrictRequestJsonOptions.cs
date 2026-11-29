using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Hexalith.Timesheets.Endpoints;

/// <summary>Preserves host JSON settings while requiring unique request property names.</summary>
internal static class StrictRequestJsonOptions
{
    private static readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> _options = new();

    /// <summary>Gets cached request options that reject duplicate property names.</summary>
    internal static JsonSerializerOptions Get(JsonSerializerOptions source)
        => _options.GetValue(source, static options => new JsonSerializerOptions(options)
        {
            AllowDuplicateProperties = false
        });
}
