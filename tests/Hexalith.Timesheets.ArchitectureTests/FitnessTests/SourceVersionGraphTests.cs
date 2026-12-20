using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

using Shouldly;

namespace Hexalith.Timesheets.ArchitectureTests.FitnessTests;

/// <summary>Verifies actual restore, build and runtime identities across a consumer-owned source graph.</summary>
public sealed class SourceVersionGraphTests
{
    /// <summary>Checks that restore, build and execution agree on the consumer's EventStore and Commons versions.</summary>
    /// <param name="solution">Whether to enter through a solution.</param>
    /// <param name="suppliedVersion">An optional EventStore override.</param>
    /// <param name="suppliedCommonsVersion">An optional Commons override.</param>
    /// <param name="pollutedEnvironment">Whether inherited lowercase MSBuild properties try to replace the graph.</param>
    [Theory]
    [InlineData(true, null, null, false)]
    [InlineData(true, "9.8.7", null, false)]
    [InlineData(false, null, null, false)]
    [InlineData(false, "9.8.7", null, false)]
    [InlineData(true, null, "8.7.6", true)]
    [InlineData(true, "9.8.7", "8.7.6", true)]
    [InlineData(false, null, "8.7.6", true)]
    [InlineData(false, "9.8.7", "8.7.6", true)]
    public async Task ConsumerVersionsSurviveRestoreBuildAndRuntimeAsync(
        bool solution, string? suppliedVersion, string? suppliedCommonsVersion, bool pollutedEnvironment)
    {
        DirectoryInfo temporary = Directory.CreateTempSubdirectory("timesheets-source-graph-");
        try
        {
            string root = temporary.FullName;
            string consumer = Path.Combine(root, "consumer");
            string works = Path.Combine(root, "works");
            string platform = Path.Combine(root, "platform");
            string commons = Path.Combine(root, "commons");
            Directory.CreateDirectory(consumer);
            Directory.CreateDirectory(works);
            Directory.CreateDirectory(platform);
            Directory.CreateDirectory(commons);
            foreach (string file in new[] { "global.json", "Directory.Build.targets", "Directory.Solution.props", "Directory.Solution.targets", "Timesheets.SourceVersions.targets" })
            {
                File.Copy(RepositoryRoot.PathTo(file), Path.Combine(root, file));
            }
            File.WriteAllText(Path.Combine(root, "Directory.Build.props"), """
                <Project>
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <UseHexalithProjectReferences Condition="'$(Configuration)' == 'Debug'">true</UseHexalithProjectReferences>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(root, "Directory.Packages.props"), """
                <Project>
                  <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                    <HexalithEventStoreVersion Condition="'$(HexalithEventStoreVersion)' == ''">4.5.6</HexalithEventStoreVersion>
                    <HexalithCommonsVersion Condition="'$(HexalithCommonsVersion)' == ''">3.4.5</HexalithCommonsVersion>
                  </PropertyGroup>
                </Project>
                """);
            foreach (string sibling in new[] { works, platform, commons })
            {
                File.WriteAllText(Path.Combine(sibling, "Directory.Build.props"), """
                    <Project>
                      <PropertyGroup>
                        <TargetFramework>net10.0</TargetFramework>
                        <HexalithEventStoreVersion Condition="'$(HexalithEventStoreVersion)' == ''">1.2.3</HexalithEventStoreVersion>
                        <HexalithCommonsVersion Condition="'$(HexalithCommonsVersion)' == ''">1.0.0</HexalithCommonsVersion>
                        <Version>$(HexalithEventStoreVersion)</Version>
                      </PropertyGroup>
                      <ItemDefinitionGroup>
                        <ProjectReference>
                          <AdditionalProperties>HexalithEventStoreVersion=$(HexalithEventStoreVersion)</AdditionalProperties>
                        </ProjectReference>
                      </ItemDefinitionGroup>
                    </Project>
                    """);
                File.WriteAllText(Path.Combine(sibling, "Directory.Packages.props"), """
                    <Project>
                      <PropertyGroup>
                        <HexalithEventStoreVersion Condition="'$(HexalithEventStoreVersion)' == ''">1.2.3</HexalithEventStoreVersion>
                        <HexalithCommonsVersion Condition="'$(HexalithCommonsVersion)' == ''">1.0.0</HexalithCommonsVersion>
                      </PropertyGroup>
                    </Project>
                    """);
            }
            const string probeName = "Hexalith.Timesheets.GraphProbe";
            string probe = Path.Combine(consumer, probeName + ".csproj");
            File.WriteAllText(probe, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
                  <ItemGroup><ProjectReference Include="../works/Hexalith.Works.Contracts.csproj" /></ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(consumer, "Program.cs"), "System.Console.WriteLine(Stub.Works.WorkVersion.Value);");
            File.WriteAllText(Path.Combine(works, "Hexalith.Works.Contracts.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><Version>2.0.0</Version></PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../platform/Hexalith.EventStore.Contracts.csproj" />
                    <ProjectReference Include="../commons/Hexalith.Commons.UniqueIds.csproj" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(works, "WorkVersion.cs"), """
                namespace Stub.Works;
                public static class WorkVersion
                {
                    public static string Value => typeof(Stub.EventStore.Marker).Assembly.GetName().Version + " "
                        + typeof(Stub.Commons.Marker).Assembly.GetName().Version;
                }
                """);
            File.WriteAllText(Path.Combine(platform, "Hexalith.EventStore.Contracts.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(Path.Combine(platform, "Marker.cs"), "namespace Stub.EventStore; public sealed class Marker { }");
            File.WriteAllText(Path.Combine(commons, "Hexalith.Commons.UniqueIds.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><Version>$(HexalithCommonsVersion)</Version></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(commons, "Marker.cs"), "namespace Stub.Commons; public sealed class Marker { }");
            string solutionPath = Path.Combine(root, "Graph.slnx");
            File.WriteAllText(solutionPath, "<Solution><Project Path=\"consumer/Hexalith.Timesheets.GraphProbe.csproj\" /></Solution>");
            string entry = solution ? solutionPath : probe;
            List<string> properties = ["-p:Configuration=Debug", "-p:UseHexalithProjectReferences=true", "-m:1", "/nr:false"];
            if (suppliedVersion is not null)
            {
                properties.Add("-p:HexalithEventStoreVersion=" + suppliedVersion);
            }
            if (suppliedCommonsVersion is not null)
            {
                properties.Add("-p:HexalithCommonsVersion=" + suppliedCommonsVersion);
            }
            _ = await RunDotnetAsync(root, ["restore", entry, .. properties], pollutedEnvironment);
            string expected = suppliedVersion ?? "4.5.6";
            string expectedCommons = suppliedCommonsVersion ?? "3.4.5";
            (string Name, string Version)[] dependencies =
                [("Hexalith.EventStore.Contracts", expected), ("Hexalith.Commons.UniqueIds", expectedCommons)];
            foreach (string projectDirectory in new[] { consumer, works })
            {
                using JsonDocument assets = JsonDocument.Parse(File.ReadAllText(Path.Combine(projectDirectory, "obj", "project.assets.json")));
                foreach ((string name, string version) in dependencies)
                {
                    string[] identities = assets.RootElement.GetProperty("targets").EnumerateObject()
                        .SelectMany(target => target.Value.EnumerateObject())
                        .Where(item => item.Name.StartsWith(name + "/", StringComparison.Ordinal))
                        .Select(item => item.Name).Distinct().ToArray();
                    identities.ShouldBe([name + "/" + version]);
                }
            }
            _ = await RunDotnetAsync(root, ["build", entry, "--no-restore", .. properties], pollutedEnvironment);
            string binaryDirectory = Path.Combine(consumer, "bin", "Debug", "net10.0");
            using (FileStream stream = File.OpenRead(Path.Combine(works, "bin", "Debug", "net10.0", "Hexalith.Works.Contracts.dll")))
            using (PEReader image = new(stream))
            {
                MetadataReader metadata = image.GetMetadataReader();
                foreach ((string name, string version) in dependencies)
                {
                    Version assemblyVersion = Version.Parse(version + ".0");
                    AssemblyName.GetAssemblyName(Path.Combine(binaryDirectory, name + ".dll")).Version.ShouldBe(assemblyVersion);
                    AssemblyReference reference = metadata.AssemblyReferences.Select(metadata.GetAssemblyReference)
                        .Single(item => metadata.GetString(item.Name) == name);
                    reference.Version.ShouldBe(assemblyVersion);
                }
            }
            string runtime = await RunDotnetAsync(root, [Path.Combine(binaryDirectory, probeName + ".dll")], pollutedEnvironment);
            runtime.Trim().ShouldBe($"{expected}.0 {expectedCommons}.0");
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    private static async Task<string> RunDotnetAsync(string directory, string[] arguments, bool pollutedEnvironment)
    {
        using Process process = new();
        ProcessStartInfo start = process.StartInfo;
        start.FileName = "dotnet";
        start.WorkingDirectory = directory;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        start.Environment["DOTNET_CLI_HOME"] = Path.Combine(Path.GetTempPath(), "dotnet-cli-home");
        HashSet<string> propertyNames = new(
            ["HexalithEventStoreVersion", "HexalithCommonsVersion", "UseHexalithProjectReferences",
                "DirectoryBuildPropsPath", "DirectoryBuildTargetsPath", "DirectoryPackagesPropsPath"],
            StringComparer.OrdinalIgnoreCase);
        if (pollutedEnvironment)
        {
            foreach (string name in propertyNames)
                start.Environment[name.ToLowerInvariant()] = name switch
                {
                    "HexalithEventStoreVersion" or "HexalithCommonsVersion" => "0.0.1",
                    "UseHexalithProjectReferences" => "false",
                    _ => Path.Combine(directory, "missing-" + name + ".props"),
                };
        }
        foreach (string name in start.Environment.Keys.Where(propertyNames.Contains).ToArray())
            start.Environment.Remove(name);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        process.Start().ShouldBeTrue();
        Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        string standardOutput = await output;
        process.ExitCode.ShouldBe(0, string.Join(' ', arguments) + Environment.NewLine + standardOutput + await error);
        return standardOutput;
    }
}
