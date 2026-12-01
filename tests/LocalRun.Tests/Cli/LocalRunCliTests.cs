namespace LocalRun.Tests.Cli;

using LocalRun.Cli;

public class LocalRunCliTests
{
    [Theory]
    [InlineData("build-config")]
    [InlineData("repack-preview")]
    [InlineData("repack-go")]
    [InlineData("visualize")]
    [InlineData("run")]
    public async Task FormerCommandNames_AreUnknown(string command)
    {
        Assert.Equal(LocalRunCli.ExitUsage, await LocalRunCli.RunAsync([command]));
    }

    [Theory]
    [InlineData("build", "--nope")]
    [InlineData("build", "--plot", "yes")]
    [InlineData("list", "--nope")]
    [InlineData("list", "--plot")]
    [InlineData("list", "--config", "x.json")]
    [InlineData("list", "--union", "--users-of", "A")]
    [InlineData("verify", "--nope")]
    [InlineData("verify", "--root", ".")]
    [InlineData("build", "--verify", "yes")]
    [InlineData("plot", "--nope")]
    [InlineData("pack", "--nope")]
    [InlineData("pack", "--go", "yes")]
    [InlineData("pack", "--dry-run", "--verify")]
    [InlineData("go", "--nope")]
    [InlineData("go", "--config", "x.json")]
    [InlineData("changelog", "--breaking-only", "yes")]
    [InlineData("status", "--nope")]
    [InlineData("status", "stray")]
    [InlineData("up", "--nope")]
    [InlineData("up", "--stop-timeout", "-1")]
    [InlineData("up", "--stop-timeout", "10s")]
    [InlineData("up", "--stop-timeout")]
    [InlineData("version", "--log-level", "Loud")]
    [InlineData("version", "--log-level", "2")]
    [InlineData("version", "--log-level")]
    [InlineData("--log-level", "Debug", "version", "--log-level", "Debug")]
    [InlineData("version", "--nope")]
    [InlineData("settings", "--nope")]
    [InlineData("settings", "--path", "yes")]
    [InlineData("help", "--nope")]
    [InlineData("help", "build")]
    [InlineData("version", "stray")]
    [InlineData("schema")]
    [InlineData("schema", "nope")]
    [InlineData("schema", "config", "repack")]
    [InlineData("schema", "--nope", "config")]
    public async Task Commands_RejectBadOptionsBeforeDoingAnyWork(params string[] args)
    {
        Assert.Equal(LocalRunCli.ExitUsage, await LocalRunCli.RunAsync(args));
    }

    [Fact]
    public async Task PackGo_IsGone_PackPacks()
    {
        Assert.Equal(LocalRunCli.ExitUsage, await LocalRunCli.RunAsync(["pack", "--go"]));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("--version")]
    public async Task Version_Succeeds(string command)
    {
        Assert.Equal(LocalRunCli.ExitSuccess, await LocalRunCli.RunAsync([command]));
    }

    [Fact]
    public void Version_IsThePackageVersion()
    {
        // VersionPrefix in the csproj, then the prerelease label and/or '+<commit>' the build adds
        Assert.Matches(@"^\d+\.\d+\.\d+([-+].*)?$", LocalRunCli.Version);
    }

    [Fact]
    public void VisualsPath_IsTimestamped_AndNeverOverwritesAGraph()
    {
        string folder = Directory.CreateTempSubdirectory("localrun-visuals-").FullName;
        try
        {
            var now = new DateTime(2026, 10, 24, 3, 15, 2);
            string first = LocalRunCli.UniqueVisualsPath(folder, now);
            Assert.Equal(Path.Combine(folder, "dependencies-20261024-031502"), first);

            File.WriteAllText($"{first}.html", "");
            string second = LocalRunCli.UniqueVisualsPath(folder, now);
            Assert.Equal($"{first}-2", second);

            File.WriteAllText($"{second}.html", "");
            Assert.Equal($"{first}-3", LocalRunCli.UniqueVisualsPath(folder, now));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void WorkFolder_IgnoresItselfInGit_WithoutTouchingAnyOtherFolder()
    {
        string cwd = Directory.CreateTempSubdirectory("localrun-cwd-").FullName;
        try
        {
            string gitignore = Path.Combine(cwd, LocalRunCli.WorkFolder, ".gitignore");

            LocalRunCli.PrepareFolderOf(Path.Combine(cwd, "elsewhere", "localrun.config.json"), cwd);
            Assert.True(Directory.Exists(Path.Combine(cwd, "elsewhere")));
            Assert.False(File.Exists(Path.Combine(cwd, "elsewhere", ".gitignore")));
            Assert.False(File.Exists(gitignore));

            LocalRunCli.PrepareFolderOf(Path.Combine(cwd, LocalRunCli.WorkFolder, "plots", "dependencies"), cwd);
            Assert.True(Directory.Exists(Path.Combine(cwd, LocalRunCli.WorkFolder, "plots")));
            Assert.Contains("\n*\n", File.ReadAllText(gitignore));

            // A .gitignore of the user's is kept
            File.WriteAllText(gitignore, "plots/\n");
            LocalRunCli.PrepareFolderOf(Path.Combine(cwd, LocalRunCli.WorkFolder, "localrun.config.json"), cwd);
            Assert.Equal("plots/\n", File.ReadAllText(gitignore));
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    [Fact]
    public void UpCommandLine_ExcludesTheFailedOnes()
    {
        Assert.Equal("lrun up --exclude AotTestApp", LocalRunCli.UpCommandLine(null, null, ["AotTestApp"], null, null));
    }

    [Fact]
    public void PackExcludeHint_NamesTheOptionToAdd_NotACommandLine()
    {
        Assert.Equal("To pack the others: add '--exclude Mid \"My Lib\"' to your 'lrun build', then run 'lrun pack' again.",
            LocalRunCli.PackExcludeHint(["Mid", "My Lib"]));
    }

    [Fact]
    public void ToolInstallHint_UninstallsThenInstallsThePackedVersion_FromTheFeed()
    {
        var tool = new LocalRun.Core.Modules.PackedPackage("Acme.Cli", NuGet.Versioning.NuGetVersion.Parse("1.2.0-local.3"), Tool: true);

        Assert.Equal("To try Acme.Cli 1.2.0-local.3: 'dotnet tool uninstall -g Acme.Cli' if installed, then " +
            "'dotnet tool install -g Acme.Cli --version 1.2.0-local.3 --add-source \"C:\\my feed\"' (or a tool manifest instead of -g).",
            LocalRunCli.ToolInstallHint(tool, "C:\\my feed"));
    }

    [Fact]
    public void UpCommandLine_KeepsTheRunsOptions_AndEachExcludedNameOnce()
    {
        Assert.Equal("lrun up --config \"my configs/a.json\" --only A B --exclude C B --logs logs --stop-timeout 5",
            LocalRunCli.UpCommandLine("my configs/a.json", ["A", "B"], ["C", "B", "b"], "logs", "5"));
    }
}
