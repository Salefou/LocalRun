namespace LocalRun.Tests.Processing;

using LocalRun.Core.Model;
using LocalRun.Core.Processing;
using LocalRun.Options;

public class RunProcessorTests
{
    private static ProjectNode Project(string name, string type, params string[] dependencies) => new()
    {
        Name = name,
        Path = $"{name}/{name}.csproj",
        Type = type,
        Version = ProjectVersion.Parse("1.0.0"),
        Dependencies = [.. dependencies],
    };

    private static LocalRunConfig Config() => new()
    {
        Projects =
        [
            Project("Gateway", "executable", "Pricing", "Risk"),
            Project("Pricing", "library"),
            Project("Risk", "executable", "Pricing"),
            Project("Reports", "executable", "Pricing"),
            Project("Batch", "executable"),
        ],
    };

    [Fact]
    public void PlanRun_KeepsExecutablesInDependencyOrder()
    {
        Assert.Equal(["Batch", "Reports", "Risk", "Gateway"], RunProcessor.PlanRun(Config()).Select(p => p.Name));
    }

    [Fact]
    public void PlanRun_LeavesOutExcludedExecutables_InAnyCase()
    {
        Assert.Equal(["Batch", "Reports", "Gateway"], RunProcessor.PlanRun(Config(), ["risk"]).Select(p => p.Name));
        Assert.Equal(["Batch", "Gateway"], RunProcessor.PlanRun(Config(), ["Reports", "RISK"]).Select(p => p.Name));
    }

    [Theory]
    [InlineData("Pricing")] // a library
    [InlineData("Nope")]
    public void PlanRun_RejectsExcludingWhatIsNotAnExecutable(string name)
    {
        var ex = Assert.Throws<UsageException>(() => RunProcessor.PlanRun(Config(), [name]));

        Assert.Contains($"'--exclude': not an executable of this config: {name}.", ex.Message);
        Assert.Contains("Executables: Batch, Reports, Risk, Gateway.", ex.Message);
    }

    [Fact]
    public void PlanRun_KeepsOnlyTheGivenExecutables_InDependencyOrder()
    {
        Assert.Equal(["Risk"], RunProcessor.PlanRun(Config(), only: ["risk"]).Select(p => p.Name));
        Assert.Equal(["Batch", "Gateway"], RunProcessor.PlanRun(Config(), only: ["GATEWAY", "Batch"]).Select(p => p.Name));
    }

    [Fact]
    public void PlanRun_ExcludesFromTheOnlyOnes()
    {
        Assert.Equal(["Batch", "Gateway"],
            RunProcessor.PlanRun(Config(), exclude: ["Risk"], only: ["Gateway", "Risk", "Batch"]).Select(p => p.Name));
    }

    [Theory]
    [InlineData("Pricing")] // a library
    [InlineData("Nope")]
    [InlineData("Risk,Batch")] // names are separated by spaces, not commas
    public void PlanRun_RejectsOnlyWhatIsNotAnExecutable(string name)
    {
        var ex = Assert.Throws<UsageException>(() => RunProcessor.PlanRun(Config(), only: [name]));

        Assert.Contains($"'--only': not an executable of this config: {name}.", ex.Message);
    }

    private static LocalRunConfig WithTool()
    {
        var config = Config();
        config.Projects.Add(new ProjectNode
        {
            Name = "Cli", Path = "Cli/Cli.csproj", Type = "executable", Tool = true,
            Version = ProjectVersion.Parse("1.0.0"), Dependencies = ["Pricing"],
        });
        return config;
    }

    [Fact]
    public void PlanRun_LeavesToolsOut_UnlessNamedInOnly()
    {
        Assert.Equal(["Batch", "Reports", "Risk", "Gateway"], RunProcessor.PlanRun(WithTool()).Select(p => p.Name));
        Assert.Equal(["Cli"], RunProcessor.PlanRun(WithTool(), only: ["cli"]).Select(p => p.Name));
        // Excluding a tool is no error: it names an executable of the config
        Assert.Equal(["Batch", "Reports", "Risk"], RunProcessor.PlanRun(WithTool(), exclude: ["Gateway", "Cli"]).Select(p => p.Name));
    }

    [Fact]
    public void ToolsNotRun_AreTheToolsNeitherExcludedNorAskedFor()
    {
        Assert.Equal(["Cli"], RunProcessor.ToolsNotRun(WithTool(), exclude: null, only: null));
        Assert.Empty(RunProcessor.ToolsNotRun(WithTool(), exclude: ["cli"], only: null));
        Assert.Empty(RunProcessor.ToolsNotRun(WithTool(), exclude: null, only: ["Risk"]));
        Assert.Empty(RunProcessor.ToolsNotRun(Config(), exclude: null, only: null));
    }

    [Fact]
    public void ExistingLocalFeed_IsAddedToTheRestoreSources()
    {
        string feed = Directory.CreateTempSubdirectory("localrun-feed-").FullName;
        try
        {
            Assert.Equal($" -p:RestoreAdditionalProjectSources=\"{feed}\"",
                RunProcessor.LocalFeedRestoreArgument(new LocalRunConfig { LocalNugetPath = feed }));
        }
        finally
        {
            Directory.Delete(feed);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("does-not-exist-feed")]
    public void MissingLocalFeed_IsNotAdded(string feed)
    {
        Assert.Equal(string.Empty, RunProcessor.LocalFeedRestoreArgument(new LocalRunConfig { LocalNugetPath = feed }));
    }

    private static string Excluding(IReadOnlyCollection<string> names) => $"lrun up --exclude {string.Join(' ', names)}";

    [Fact]
    public void ExcludeHint_SuggestsTheCommandWithoutTheFailedOnes()
    {
        Assert.Equal("To start the others: lrun up --exclude A B",
            RunProcessor.ExcludeHint(Excluding, ["A", "B"], executableCount: 3, "To start the others"));
    }

    [Theory]
    [InlineData(2)] // every executable failed: nothing would be left to run
    [InlineData(1)]
    public void ExcludeHint_IsNull_WhenNoOtherWouldRun(int executableCount)
    {
        Assert.Null(RunProcessor.ExcludeHint(Excluding, ["A", "B"], executableCount, "To start the others"));
    }

    [Fact]
    public void ExcludeHint_IsNull_WithoutACommandLine()
    {
        Assert.Null(RunProcessor.ExcludeHint(null, ["A"], executableCount: 3, "To start the others"));
    }
}
