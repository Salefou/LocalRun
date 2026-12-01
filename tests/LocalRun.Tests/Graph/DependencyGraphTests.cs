namespace LocalRun.Tests.Graph;

using LocalRun.Core.Graph;
using LocalRun.Core.Model;
using System.Xml.Linq;

public class DependencyGraphTests
{
    private static ProjectNode Project(string name, params string[] dependencies) => new()
    {
        Name = name,
        Path = $"{name}/{name}.csproj",
        Type = "library",
        Version = new ProjectVersion { Major = 1, Minor = 0, PatchAndSuffix = "0" },
        Dependencies = [.. dependencies],
    };

    private static DependencyGraph Graph(params ProjectNode[] projects)
        => DependencyGraph.FromConfig(new LocalRunConfig { Projects = [.. projects] });

    [Fact]
    public void Diamond_DependentIsDeeperThanAllItsDependencies()
    {
        // A <- B <- C, plus the shortcut A <- C: C must come after B, not alongside it.
        var graph = Graph(
            Project("A"),
            Project("B", "A"),
            Project("C", "A", "B"));

        var depth = graph.ComputeNameToDepth();

        Assert.Equal(0, depth["A"]);
        Assert.Equal(1, depth["B"]);
        Assert.Equal(2, depth["C"]);
        Assert.Equal(["A", "B", "C"], graph.TopologicalOrder().Select(p => p.Name));
    }

    [Fact]
    public void Depth_IsLongestPathFromARoot()
    {
        // D is one hop from A directly, but three hops via B and C.
        var graph = Graph(
            Project("D", "A", "C"),
            Project("C", "B"),
            Project("B", "A"),
            Project("A"));

        Assert.Equal(3, graph.ComputeNameToDepth()["D"]);
    }

    [Fact]
    public void TopologicalOrder_EveryDependencyComesBeforeItsDependents()
    {
        var projects = new[]
        {
            Project("App", "Service", "Core", "Utils"),
            Project("Service", "Core", "Data"),
            Project("Data", "Core", "Utils"),
            Project("Core", "Utils"),
            Project("Utils"),
            Project("Tool", "Utils"),
        };
        var graph = Graph(projects);

        var order = graph.TopologicalOrder().Select(p => p.Name).ToList();
        var depth = graph.ComputeNameToDepth();

        Assert.Equal(projects.Length, order.Count);
        foreach (var project in projects)
        {
            foreach (var dependency in project.Dependencies)
            {
                Assert.True(order.IndexOf(dependency) < order.IndexOf(project.Name), $"{dependency} should precede {project.Name}");
                Assert.True(depth[dependency] < depth[project.Name], $"{dependency} should be shallower than {project.Name}");
            }
        }
    }

    [Fact]
    public void TopologicalOrder_IsSortedByNameWithinALayer()
    {
        var graph = Graph(
            Project("Zeta"),
            Project("alpha"),
            Project("Mid", "Zeta"),
            Project("Beta", "alpha"));

        Assert.Equal(["alpha", "Zeta", "Beta", "Mid"], graph.TopologicalOrder().Select(p => p.Name));
    }

    [Fact]
    public void DependenciesOutsideTheGraph_AreIgnored()
    {
        var graph = Graph(
            Project("A", "Newtonsoft.Json"),
            Project("B", "A", "Serilog"));

        Assert.Equal(["A", "B"], graph.TopologicalOrder().Select(p => p.Name));
    }

    [Fact]
    public void Cycle_IsReportedInsteadOfDroppingProjects()
    {
        var graph = Graph(
            Project("Root"),
            Project("A", "Root", "B"),
            Project("B", "A"),
            Project("Downstream", "B"));

        var ex = Assert.Throws<InvalidOperationException>(() => graph.TopologicalOrder().ToList());
        Assert.Contains("A", ex.Message);
        Assert.Contains("B", ex.Message);
    }

    [Fact]
    public void SelfReference_IsACycle()
    {
        var graph = Graph(Project("A", "A"));

        Assert.Throws<InvalidOperationException>(() => graph.ComputeNameToDepth());
    }

    [Fact]
    public void RemoveCycles_LeavesTheRestOrderable()
    {
        var graph = Graph(
            Project("Root"),
            Project("A", "Root", "B"),
            Project("B", "C"),
            Project("C", "A"),
            Project("Downstream", "B", "Root"));

        var cycle = Assert.Single(graph.RemoveCycles());

        Assert.Equal(["A", "B", "C"], cycle.Projects);
        Assert.Equal(["Downstream"], cycle.Dependents);
        Assert.Equal(["Root", "Downstream"], graph.TopologicalOrder().Select(p => p.Name));
        Assert.Equal(1, graph.ComputeNameToDepth()["Downstream"]);
    }

    [Fact]
    public void RemoveCycles_ReportsEachCycleAndSelfReferenceSeparately()
    {
        var graph = Graph(
            Project("A", "B"),
            Project("B", "A"),
            Project("Self", "Self"),
            Project("X", "Y"),
            Project("Y", "X"),
            Project("Free"));

        var cycles = graph.RemoveCycles();

        Assert.Equal([["A", "B"], ["Self"], ["X", "Y"]], cycles.Select(c => c.Projects));
        Assert.Equal(["Free"], graph.TopologicalOrder().Select(p => p.Name));
    }

    [Fact]
    public void RemoveCycles_WithoutCycles_ChangesNothing()
    {
        var graph = Graph(Project("A"), Project("B", "A"), Project("C", "A", "B"));

        Assert.Empty(graph.RemoveCycles());
        Assert.Equal(["A", "B", "C"], graph.TopologicalOrder().Select(p => p.Name));
    }

    [Fact]
    public void ConnectedComponents_SplitsIndependentTrees()
    {
        var graph = Graph(
            Project("A"),
            Project("B", "A"),
            Project("X"),
            Project("Y", "X"));

        var components = graph.ConnectedComponents
            .Select(component => component.Select(p => p.Name).Order().ToList())
            .OrderBy(names => names[0])
            .ToList();

        Assert.Equal(2, components.Count);
        Assert.Equal(["A", "B"], components[0]);
        Assert.Equal(["X", "Y"], components[1]);
    }

    [Fact]
    public void RetainIsDependencyOf_KeepsTransitiveDependenciesAndRecomputesDepth()
    {
        var graph = Graph(
            Project("A"),
            Project("B", "A"),
            Project("C", "B"),
            Project("Other", "A"));

        graph.RetainIsDependencyOf(["B"]);

        Assert.Equal(["A", "B"], graph.TopologicalOrder().Select(p => p.Name));
        Assert.Equal(1, graph.ComputeNameToDepth()["B"]);
    }

    [Fact]
    public void RetainDependsOn_KeepsTransitiveDependentsAsNewRoots()
    {
        var graph = Graph(
            Project("A"),
            Project("B", "A"),
            Project("C", "B"),
            Project("Other", "A"));

        graph.RetainDependsOn(["B"]);

        Assert.Equal(["B", "C"], graph.TopologicalOrder().Select(p => p.Name));
        Assert.Equal(0, graph.ComputeNameToDepth()["B"]);
    }

    // Base <- X <- Mid <- Y, Base <- Other <- Y, X <- Side:
    // Other and Base are dependencies of Y that aren't users of X; Side is a user of X that Y doesn't need
    private static DependencyGraph FilterGraph() => Graph(
        Project("Base"),
        Project("X", "Base"),
        Project("Mid", "X"),
        Project("Other", "Base"),
        Project("Y", "Mid", "Other"),
        Project("Side", "X"));

    private static IEnumerable<string> Names(DependencyGraph graph) => graph.AllProjects.Select(p => p.Name).Order();

    [Fact]
    public void Exclude_RemovesTheProjects_AndKeepsTheirUsersWithoutThem()
    {
        var graph = FilterGraph();

        var excluded = graph.Exclude(["x"]);

        Assert.Equal(["X"], excluded.Projects);
        Assert.Equal(["Mid", "Side"], excluded.Dependents);
        Assert.Equal(["Mid", "Side", "Y"], excluded.Users); // the whole branch, Y through Mid
        Assert.Equal(["Base", "Mid", "Other", "Side", "Y"], Names(graph));
        Assert.Equal(0, graph.ComputeNameToDepth()["Mid"]);
    }

    [Fact]
    public void Exclude_IgnoresWhatAFilterLeftOutAlready()
    {
        var graph = FilterGraph();
        graph.Retain(usersOf: null, depsOf: ["Other"], union: false);

        var excluded = graph.Exclude(["Side", "Other"]);

        Assert.Equal(["Other"], excluded.Projects);
        Assert.Empty(excluded.Dependents);
        Assert.Equal(["Base"], Names(graph));
    }

    [Fact]
    public void Exclude_OfAnEndOfLineProject_KeepsNobodyWithoutIt()
    {
        var graph = FilterGraph();

        var excluded = graph.Exclude(["Y", "Side"]);

        Assert.Equal(["Side", "Y"], excluded.Projects);
        Assert.Empty(excluded.Dependents);
        Assert.Empty(excluded.Users);
    }

    [Fact]
    public void Retain_BothFlags_KeepsOnlyTheProjectsBetweenThem()
    {
        var graph = FilterGraph();

        graph.Retain(usersOf: ["X"], depsOf: ["Y"], union: false);

        Assert.Equal(["Mid", "X", "Y"], Names(graph));
    }

    [Fact]
    public void Retain_BothFlagsWithUnion_KeepsBothCones()
    {
        var graph = FilterGraph();

        graph.Retain(usersOf: ["X"], depsOf: ["Y"], union: true);

        Assert.Equal(["Base", "Mid", "Other", "Side", "X", "Y"], Names(graph));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Retain_OneFlag_KeepsItsConeInBothModes(bool union)
    {
        var users = FilterGraph();
        var dependencies = FilterGraph();

        users.Retain(usersOf: ["X"], depsOf: null, union);
        dependencies.Retain(usersOf: null, depsOf: ["Y"], union);

        Assert.Equal(["Mid", "Side", "X", "Y"], Names(users));
        Assert.Equal(["Base", "Mid", "Other", "X", "Y"], Names(dependencies));
    }

    [Fact]
    public void Retain_NamesWithinAFlag_AreOred()
    {
        var graph = FilterGraph();

        graph.Retain(usersOf: ["X", "Other"], depsOf: null, union: false);

        Assert.Equal(["Mid", "Other", "Side", "X", "Y"], Names(graph));
    }

    [Fact]
    public void Retain_DisjointFlags_LeaveNothing()
    {
        var graph = FilterGraph();

        graph.Retain(usersOf: ["Side"], depsOf: ["Y"], union: false);

        Assert.Empty(graph.AllProjects);
    }

    [Fact]
    public void FindUnknown_IgnoresCase()
    {
        Assert.Equal(["Nope"], FilterGraph().FindUnknown(["x", "Nope", "BASE"]));
    }

    [Fact]
    public void SameName_AllAreLeftOut_DependentsKeptWithoutTheEdge()
    {
        // Two "Shared" (one spelt "shared"), Consumer uses the name, Base is unrelated
        var graph = Graph(
            Project("Base"),
            Project("Shared"),
            new ProjectNode
            {
                Name = "shared",
                Path = "repo-two/shared/shared.csproj",
                Type = "library",
                Version = new ProjectVersion { Major = 2, Minor = 0, PatchAndSuffix = "0" },
                Dependencies = [],
            },
            Project("Consumer", "Shared", "Base"));

        var collision = Assert.Single(graph.Collisions);
        Assert.Equal("Shared", collision.Name, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["repo-two/shared/shared.csproj", "Shared/Shared.csproj"], collision.Paths);
        Assert.Equal(["Consumer"], collision.Dependents);

        Assert.Equal(["Base", "Consumer"], graph.TopologicalOrder().Select(p => p.Name));
        Assert.Equal(1, graph.ComputeNameToDepth()["Consumer"]);
        Assert.Equal(["shared"], graph.FindCollided(["shared", "Base", "Nope"]));
    }

    [Fact]
    public void UniqueNames_HaveNoCollision()
    {
        Assert.Empty(FilterGraph().Collisions);
    }

    private static ProjectNode Service(string name, params string[] dependencies) => new()
    {
        Name = name,
        Path = $"{name}/{name}.csproj",
        Type = "executable",
        Version = new ProjectVersion { Major = 1, Minor = 0, PatchAndSuffix = "0" },
        Dependencies = [.. dependencies],
    };

    // Base <- Lib <- Mid <- Svc (service), Lib <- Api (service), Lib <- DeadEnd (library, no service), Unrelated (service)
    private static DependencyGraph ServicesGraph() => Graph(
        Project("Base"),
        Project("Lib", "Base"),
        Project("Mid", "Lib"),
        Service("Svc", "Mid"),
        Service("Api", "Lib"),
        Project("DeadEnd", "Lib"),
        Service("Unrelated"));

    [Fact]
    public void WithServices_AddsAffectedServicesAndTheLibrariesOnTheWay()
    {
        var graph = ServicesGraph();

        var added = graph.Retain(usersOf: ["Lib"], depsOf: ["Api"], union: false, withServices: true);

        Assert.Equal(["Mid", "Svc"], added);
        Assert.Equal(["Api", "Lib", "Mid", "Svc"], Names(graph));
    }

    [Fact]
    public void WithServices_OnDepsOfAlone_KeepsWhatReachesAService()
    {
        var graph = ServicesGraph();

        var added = graph.Retain(usersOf: null, depsOf: ["Api"], union: false, withServices: true);

        Assert.Equal(["Mid", "Svc"], added);
        Assert.Equal(["Api", "Base", "Lib", "Mid", "Svc"], Names(graph));
    }

    [Fact]
    public void WithServices_WhenTheAffectedServicesAreAlreadyKept_AddsNothing()
    {
        var graph = ServicesGraph();

        var added = graph.Retain(usersOf: ["Mid"], depsOf: ["Api"], union: true, withServices: true);

        Assert.Empty(added);
        Assert.Equal(["Api", "Base", "Lib", "Mid", "Svc"], Names(graph));
    }

    [Fact]
    public void WithoutServices_NothingIsAdded()
    {
        var graph = ServicesGraph();

        var added = graph.Retain(usersOf: ["Lib"], depsOf: ["Api"], union: false);

        Assert.Empty(added);
        Assert.Equal(["Api", "Lib"], Names(graph));
    }

    [Theory]
    [InlineData("<Version>1.4.2</Version>", "1.4.2")]
    [InlineData("<VersionPrefix>2.3.0</VersionPrefix>", "2.3.0")]
    [InlineData("<VersionPrefix>2.3.0</VersionPrefix><VersionSuffix>beta</VersionSuffix>", "2.3.0-beta")]
    [InlineData("<VersionPrefix>2.3.0</VersionPrefix><VersionSuffix>$(BuildNumber)</VersionSuffix>", "2.3.0")]
    [InlineData("<VersionPrefix>2.3.0</VersionPrefix><Version>1.4.2</Version>", "1.4.2")]
    [InlineData("<Version>$(Major).0.0</Version>", "1.0.0")]
    [InlineData("", "1.0.0")]
    public void ReadVersion_FollowsTheSdkDefaults(string properties, string expected)
    {
        var csproj = XDocument.Parse($"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>{properties}</PropertyGroup></Project>""");

        Assert.Equal(expected, DependencyGraph.ReadVersion(csproj, "Lib.csproj").AsVersionString());
    }

    [Fact]
    public void ReadVersion_IgnoresThePackageReferenceVersions()
    {
        var csproj = XDocument.Parse("""
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup><PackageReference Include="Other"><Version>9.9.9</Version></PackageReference></ItemGroup>
              <PropertyGroup><VersionPrefix>2.3.0</VersionPrefix></PropertyGroup>
            </Project>
            """);

        Assert.Equal("2.3.0", DependencyGraph.ReadVersion(csproj, "Lib.csproj").AsVersionString());
    }

    [Theory]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.8.0" /></ItemGroup></Project>""", true)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="microsoft.net.test.sdk" /></ItemGroup></Project>""", true)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>""", true)]
    [InlineData("""<Project Sdk="MSTest.Sdk/3.6.4"></Project>""", true)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>false</IsTestProject></PropertyGroup></Project>""", false)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="xunit.assert" /></ItemGroup></Project>""", false)]
    public void IsTestProject_FollowsTheSdkMarkers(string csproj, bool expected)
    {
        Assert.Equal(expected, DependencyGraph.IsTestProject(XDocument.Parse(csproj)));
    }

    [Theory]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>""", true)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>""", true)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"></Project>""", false)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Library</OutputType></PropertyGroup></Project>""", false)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk.Web"></Project>""", true)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk.Worker"></Project>""", true)]
    [InlineData("""<Project Sdk="microsoft.net.sdk.web/8.0.0"></Project>""", true)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk;Microsoft.NET.Sdk.Web"></Project>""", true)]
    [InlineData("""<Project><Sdk Name="Microsoft.NET.Sdk.Web" /></Project>""", true)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><OutputType>Library</OutputType></PropertyGroup></Project>""", false)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk.Razor"></Project>""", false)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk.BlazorWebAssembly"></Project>""", true)]
    public void IsExecutable_FollowsOutputType_ElseTheSdkDefault(string csproj, bool expected)
    {
        Assert.Equal(expected, DependencyGraph.IsExecutable(XDocument.Parse(csproj)));
    }

    [Theory]
    // A library: produces a package unless IsPackable is false (MSBuild's value first, else the csproj's last one)
    [InlineData("", false, null, null)]
    [InlineData("<IsPackable>false</IsPackable>", false, null, false)]
    [InlineData("<IsPackable>true</IsPackable><IsPackable>false</IsPackable>", false, null, false)]
    [InlineData("<IsPackable>$(Pack)</IsPackable>", false, null, null)]
    [InlineData("", false, false, false)]
    [InlineData("<IsPackable>false</IsPackable>", false, true, null)]
    // A test project: produces none unless its own csproj sets IsPackable true (the test SDK's default comes from a package)
    [InlineData("", true, null, null)]
    [InlineData("", true, true, null)]
    [InlineData("<IsPackable>true</IsPackable>", true, null, true)]
    [InlineData("<IsPackable>false</IsPackable>", true, null, null)]
    public void ReadPackable_IsNull_WhenItIsTheDefault(string properties, bool test, bool? evaluated, bool? expected)
    {
        var csproj = XDocument.Parse($"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>{properties}</PropertyGroup></Project>""");

        Assert.Equal(expected, DependencyGraph.ReadPackable(csproj, test, evaluated));
    }

    [Theory]
    [InlineData("library", false, null, true)]
    [InlineData("library", false, false, false)]
    [InlineData("library", true, null, false)]
    [InlineData("library", true, true, true)]
    [InlineData("executable", false, null, false)]
    [InlineData("executable", false, true, false)]
    public void ProducesPackage_LibrariesOnly_AsPackableSays(string type, bool test, bool? packable, bool expected)
    {
        var project = new ProjectNode
        {
            Name = "P", Path = "P/P.csproj", Type = type, Test = test, Packable = packable,
            Version = ProjectVersion.Parse("1.0.0"), Dependencies = [],
        };

        Assert.Equal(expected, project.ProducesPackage);
    }

    [Theory]
    // A .NET tool produces a package unless IsPackable is false; it is no service of up's
    [InlineData("executable", true, null, true, false)]
    [InlineData("executable", true, false, false, false)]
    [InlineData("executable", false, null, false, true)]
    [InlineData("library", false, null, true, false)]
    public void Tools_ProducePackages_AndAreNoServices(string type, bool tool, bool? packable, bool producesPackage, bool isService)
    {
        var project = new ProjectNode
        {
            Name = "P", Path = "P/P.csproj", Type = type, Tool = tool, Packable = packable,
            Version = ProjectVersion.Parse("1.0.0"), Dependencies = [],
        };

        Assert.Equal(producesPackage, project.ProducesPackage);
        Assert.Equal(isService, project.IsService);
    }

    [Theory]
    [InlineData("", null, false)]
    [InlineData("<PackAsTool>true</PackAsTool>", null, true)]
    [InlineData("<PackAsTool>True</PackAsTool>", null, true)]
    [InlineData("<PackAsTool>true</PackAsTool><PackAsTool>false</PackAsTool>", null, false)]
    [InlineData("<PackAsTool>$(Tool)</PackAsTool>", null, false)]
    [InlineData("", true, true)]
    [InlineData("<PackAsTool>true</PackAsTool>", false, false)]
    public void IsTool_AsMsBuildSays_ElseTheCsprojsLastValue(string properties, bool? evaluated, bool expected)
    {
        var csproj = XDocument.Parse($"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>{properties}</PropertyGroup></Project>""");

        Assert.Equal(expected, DependencyGraph.IsTool(csproj, evaluated));
    }

    [Fact]
    public void References_KeepIncludes_LessTheRemovedOnes_IgnoringUpdates()
    {
        var csproj = XDocument.Parse("""
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="..\..\src\Kept\Kept.csproj" />
                <ProjectReference Include="..\..\src\Gone\Gone.csproj" />
                <ProjectReference Remove="$(RepoRoot)\src\Gone\Gone.csproj" />
                <ProjectReference Remove="$(RepoRoot)\src\FromProps\FromProps.csproj" />
                <PackageReference Include="Kept.Package" />
                <PackageReference Include="gone.package" />
                <PackageReference Remove="Gone.Package" />
                <PackageReference Update="Kept.Package" PrivateAssets="all" />
                <PackageReference Update="OnlyUpdated" />
              </ItemGroup>
            </Project>
            """);

        Assert.Equal(["Kept"], DependencyGraph.References(csproj, "ProjectReference", path => Path.GetFileNameWithoutExtension(path)));
        Assert.Equal(["Kept.Package"], DependencyGraph.References(csproj, "PackageReference", id => id));
    }

    [Theory]
    [InlineData(false, new[] { "Lib" })]
    [InlineData(true, new[] { "Lib", "Lib.Tests" })]
    public void FromSource_LeavesOutTestProjects_UnlessAsked(bool includeTests, string[] expected)
    {
        string root = Directory.CreateTempSubdirectory("localrun-tests-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Lib"));
            Directory.CreateDirectory(Path.Combine(root, "Lib.Tests"));
            File.WriteAllText(Path.Combine(root, "Lib", "Lib.csproj"), """<Project Sdk="Microsoft.NET.Sdk" />""");
            File.WriteAllText(Path.Combine(root, "Lib.Tests", "Lib.Tests.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.8.0" />
                    <ProjectReference Include="..\Lib\Lib.csproj" />
                  </ItemGroup>
                </Project>
                """);
            string[] csprojs = Directory.GetFiles(root, "*.csproj", SearchOption.AllDirectories);

            var graph = DependencyGraph.FromSource(root, csprojs, includeProjectsWithoutSolutions: true, includeTests);

            Assert.Equal(expected, graph.AllProjects.Select(p => p.Name).Order());
            Assert.Equal(includeTests ? [] : ["Lib.Tests"], graph.LeftOutTests);
            // Kept, they are marked, so status can tell them from the libraries
            Assert.Equal(includeTests ? ["Lib.Tests"] : [], graph.AllProjects.Where(p => p.Test).Select(p => p.Name));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("<PackageId>Acme.Lib</PackageId>", "Acme.Lib")]
    [InlineData("<AssemblyName>Acme.Lib</AssemblyName>", "Acme.Lib")]
    [InlineData("<AssemblyName>Acme.Asm</AssemblyName><PackageId>Acme.Lib</PackageId>", "Acme.Lib")]
    [InlineData("<PackageId>lib</PackageId>", null)]
    [InlineData("<PackageId>$(Prefix).Lib</PackageId>", null)]
    [InlineData("", null)]
    public void ReadPackageId_FollowsTheSdkDefaults(string properties, string? expected)
    {
        var csproj = XDocument.Parse($"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>{properties}</PropertyGroup></Project>""");

        Assert.Equal(expected, DependencyGraph.ReadPackageId(csproj, "Lib"));
    }

    [Fact]
    public void FromSource_LinksAPackageReference_ToTheProjectPackedUnderThatId()
    {
        string root = Directory.CreateTempSubdirectory("localrun-ids-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Lib"));
            Directory.CreateDirectory(Path.Combine(root, "App"));
            File.WriteAllText(Path.Combine(root, "Lib", "Lib.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><PackageId>Acme.Lib</PackageId></PropertyGroup></Project>""");
            File.WriteAllText(Path.Combine(root, "App", "App.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="acme.lib" Version="1.*" /></ItemGroup></Project>""");
            string[] csprojs = Directory.GetFiles(root, "*.csproj", SearchOption.AllDirectories);

            var graph = DependencyGraph.FromSource(root, csprojs, includeProjectsWithoutSolutions: true);

            var app = graph.AllProjects.Single(p => p.Name == "App");
            Assert.Equal(["Lib"], app.Dependencies);
            Assert.Equal("Acme.Lib", graph.AllProjects.Single(p => p.Name == "Lib").PackageIdOrName);
            Assert.Equal(["Lib", "App"], graph.TopologicalOrder().Select(p => p.Name));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
