using System.Reflection;
using System.Runtime.Loader;

namespace Hexalith.Timesheets.IntegrationTests;

/// <summary>Loads split owner catalog artifacts from one host output closure while sharing SDK contract assemblies.</summary>
internal sealed class SplitOwnerCatalogLoadContext(string rootTargetPath) : AssemblyLoadContext(isCollectible: true)
{
    private readonly AssemblyDependencyResolver _resolver = new(rootTargetPath);

    /// <inheritdoc />
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (IsSharedContract(assemblyName.Name))
        {
            return null;
        }

        string? resolved = _resolver.ResolveAssemblyToPath(assemblyName);
        return resolved is not null ? LoadFromAssemblyPath(resolved) : null;
    }

    private static bool IsSharedContract(string? name)
        => name is "System.Text.Json" or "System.Text.Encodings.Web" or "System.IO.Pipelines"
            || (name is not null && name.StartsWith("Hexalith.EventStore.", StringComparison.Ordinal));
}
