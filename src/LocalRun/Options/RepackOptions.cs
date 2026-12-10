using LocalRun.Core.Model;

namespace LocalRun.Options;

public class RepackOptions
{
    public required bool CleanBeforeRestore { get; init; }

    public required BumpOptions? BumpOptions { get; init; }

    /// <summary>The build configuration to pack with, or null for dotnet pack's default (Release on SDK 8).</summary>
    public string? Configuration { get; init; }
}
