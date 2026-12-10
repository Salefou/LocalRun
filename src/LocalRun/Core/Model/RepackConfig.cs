namespace LocalRun.Core.Model;

using System.Text.Json.Serialization;

public class RepackConfig : IConfigFile
{
    public int SchemaVersion { get; init; } = IConfigFile.CurrentSchemaVersion;

    public required string LocalNugetPath { get; init; }

    public required List<RepackTree> RepackTrees { get; init; }

    public required bool Clean { get; init; }

    /// <summary>The build configuration go packs with (<c>pack --configuration</c>), or null for dotnet pack's default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Configuration { get; init; }
}