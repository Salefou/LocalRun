namespace LocalRun.Core.Graph;

using LocalRun.Core.Model;
using LocalRun.Core.Modules;
using LocalRun.Logger;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Xml.Linq;

public class DependencyGraph
{
    private static readonly ILogger<DependencyGraph> logger = Log.For<DependencyGraph>();

    private class Node
    {
        public ProjectNode Project { get; }

        public HashSet<Node> DependsOn { get; } = new();

        public HashSet<Node> Dependents { get; } = new();

        public Node(ProjectNode project) => Project = project;

        public override string ToString()
        {
            return Project.ToString();
        }
    }

    private readonly Dictionary<string, Node> _nodesPerName = new(StringComparer.OrdinalIgnoreCase);

    private IEnumerable<Node> RootsNodes => _nodesPerName.Values.Where(n => n.DependsOn.Count == 0);

    public IEnumerable<ProjectNode> Roots => [.. RootsNodes.Select(n => n.Project)];

    /// <summary>A name shared by several projects, and the kept projects that depended on that name.</summary>
    public sealed record NameCollision(string Name, IReadOnlyList<string> Paths, IReadOnlyList<string> Dependents);

    /// <summary>
    /// Names shared by several projects. Dependencies are matched by name, so none of those projects can be
    /// told apart: they are all left out of the graph, and projects depending on the name keep no edge to it.
    /// </summary>
    public IReadOnlyList<NameCollision> Collisions { get; }

    private DependencyGraph(List<ProjectNode> projects)
    {
        var byName = projects.GroupBy(proj => proj.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var proj in byName.Where(group => group.Count() == 1).Select(group => group.Single()))
        {
            Node projNode = new(proj);
            _nodesPerName[proj.Name] = projNode;
        }
        Collisions = [.. byName.Where(group => group.Count() > 1)
            .Select(group => new NameCollision(
                group.Key,
                [.. group.Select(proj => proj.Path).Order(StringComparer.OrdinalIgnoreCase)],
                [.. _nodesPerName.Values
                    .Where(node => node.Project.Dependencies.Contains(group.Key, StringComparer.OrdinalIgnoreCase))
                    .Select(node => node.Project.Name).Order(StringComparer.OrdinalIgnoreCase)]))
            .OrderBy(collision => collision.Name, StringComparer.OrdinalIgnoreCase)];

        foreach (var node in _nodesPerName.Values)
        {
            foreach (var depName in node.Project.Dependencies)
            {
                if (_nodesPerName.TryGetValue(depName, out var depNode))
                {
                    node.DependsOn.Add(depNode);
                    depNode.Dependents.Add(node);
                }
            }
        }
    }

    /// <summary>Test projects left out by <see cref="FromSource"/> (without <c>--tests</c>), by name.</summary>
    public IReadOnlyList<string> LeftOutTests { get; private init; } = [];

    /// <param name="evaluate">
    /// Asks MSBuild for the version and package id of the projects whose csproj XML cannot tell them
    /// (<see cref="MsBuildEvaluator.NeedsEvaluation"/>), in parallel; null reads the csproj XML only (<c>--csproj</c>).
    /// A null result for a project falls back to the XML, with its warning.
    /// </param>
    public static DependencyGraph FromSource(string rootPath, string[] csprojs, bool includeProjectsWithoutSolutions, bool includeTests = false,
        Func<string, EvaluatedProject?>? evaluate = null)
    {
        var projectToSolution = SolutionScanner.BuildProjectToSolutionMap(rootPath);
        var scanned = new List<(ProjectNode Project, List<string> PackageReferences)>();
        var leftOutTests = new List<string>();

        var kept = new List<(string Csproj, XDocument Doc, bool Test)>();
        foreach (var csproj in csprojs.Order())
        {
            var doc = XDocument.Load(csproj);
            string name = Path.GetFileNameWithoutExtension(csproj);
            bool test = IsTestProject(doc);
            if (!includeTests && test)
            {
                leftOutTests.Add(name);
                continue;
            }
            kept.Add((csproj, doc, test));
        }
        var evaluated = EvaluateWhereNeeded([.. kept.Select(project => (project.Csproj, project.Doc))], evaluate);

        foreach (var (csproj, doc, test) in kept)
        {
            var ns = doc.Root!.Name.Namespace;
            string name = Path.GetFileNameWithoutExtension(csproj);
            string type = IsExecutable(doc) ? "executable" : "library";

            string? packageId;
            ProjectVersion version;
            bool? evaluatedPackable = null;
            bool? evaluatedTool = null;
            if (evaluated.TryGetValue(csproj, out var fromMsBuild))
            {
                version = ProjectVersion.Parse(fromMsBuild.Version);
                packageId = string.Equals(fromMsBuild.PackageId, name, StringComparison.OrdinalIgnoreCase) ? null : fromMsBuild.PackageId;
                evaluatedPackable = fromMsBuild.IsPackable;
                evaluatedTool = fromMsBuild.PackAsTool;
            }
            else
            {
                version = ReadVersion(doc, csproj);
                packageId = ReadPackageId(doc, name);
            }

            if (!projectToSolution.TryGetValue(name, out var solutionPath))
            {
                logger.LogWarning(DiagnosticEvents.NoSolution, "Did not find any solution referencing project {Project}", csproj);
            }

            scanned.Add((new ProjectNode
            {
                Name = name,
                PackageId = packageId,
                Path = Path.GetRelativePath(rootPath, csproj),
                SolutionPath = solutionPath,
                Type = type,
                Test = test,
                Packable = ReadPackable(doc, test, evaluatedPackable),
                Tool = type == "executable" && IsTool(doc, evaluatedTool),
                Version = version,
                Dependencies = References(doc, "ProjectReference", path => Path.GetFileNameWithoutExtension(path)),
            }, References(doc, "PackageReference", id => id)));
        }

        // A package reference names a package id: the project packed under that id, when it isn't the project's name
        var packageIdToName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (project, _) in scanned.Where(entry => entry.Project.PackageId != null))
            packageIdToName.TryAdd(project.PackageId!, project.Name);
        var projects = new List<ProjectNode>();
        foreach (var (project, packageReferences) in scanned)
        {
            var deps = project.Dependencies
                .Concat(packageReferences.Select(id => packageIdToName.GetValueOrDefault(id, id)))
                .Where(dep => includeProjectsWithoutSolutions || projectToSolution.TryGetValue(dep, out _))
                .ToList();
            projects.Add(new ProjectNode
            {
                Name = project.Name,
                PackageId = project.PackageId,
                Path = project.Path,
                SolutionPath = project.SolutionPath,
                Type = project.Type,
                Test = project.Test,
                Packable = project.Packable,
                Tool = project.Tool,
                Version = project.Version,
                Dependencies = deps,
            });
        }
        return new DependencyGraph(projects) { LeftOutTests = leftOutTests };
    }

    /// <summary>Projects asked of MSBuild at once: each is a process of about a second.</summary>
    private const int MaxConcurrentEvaluations = 8;

    private static Dictionary<string, EvaluatedProject> EvaluateWhereNeeded(
        List<(string Csproj, XDocument Doc)> projects, Func<string, EvaluatedProject?>? evaluate)
    {
        var results = new Dictionary<string, EvaluatedProject>();
        if (evaluate == null)
            return results;

        var folderCache = new Dictionary<string, bool>();
        var needed = projects.Where(p => MsBuildEvaluator.NeedsEvaluation(p.Doc, p.Csproj, folderCache))
            .Select(p => p.Csproj).ToList();
        if (needed.Count == 0)
            return results;

        logger.LogInformation(LogEvents.Progress, "Asking MSBuild for the version, package id, IsPackable and PackAsTool of {Count} project(s) whose csproj does not tell them ('--csproj' skips this)...", needed.Count);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var answers = new EvaluatedProject?[needed.Count];
        Parallel.For(0, needed.Count, new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentEvaluations },
            i => answers[i] = evaluate(needed[i]));

        for (int i = 0; i < needed.Count; i++)
        {
            if (answers[i] is { } answer)
                results[needed[i]] = answer;
            else
                logger.LogWarning(DiagnosticEvents.EvaluationFailed, "MSBuild could not evaluate {Project}, its csproj is read as is (version and package id may be wrong)", needed[i]);
        }
        logger.LogDebug("Evaluated {Count} projects in {ElapsedMs}ms", needed.Count, stopwatch.ElapsedMilliseconds);
        return results;
    }

    /// <summary>
    /// The id the project is packed under, as the SDK derives it: <c>PackageId</c>, else <c>AssemblyName</c>, else the
    /// project name. Null when it is the project name, or when MSBuild would have to evaluate it (<c>$(Prefix).Lib</c>).
    /// </summary>
    internal static string? ReadPackageId(XDocument doc, string name)
    {
        var ns = doc.Root!.Name.Namespace;
        string? Property(string property) => doc.Root.Elements(ns + "PropertyGroup").Elements(ns + property)
            .Select(elem => elem.Value.Trim())
            .FirstOrDefault(value => value.Length != 0);

        string? id = Property("PackageId") ?? Property("AssemblyName");
        if (id == null || string.Equals(id, name, StringComparison.OrdinalIgnoreCase))
            return null;
        if (id.Contains("$("))
        {
            logger.LogWarning(DiagnosticEvents.UnevaluatedPackageId, "Package id {PackageId} of {Project} needs MSBuild to evaluate it, the project name is used instead", id, name);
            return null;
        }
        return id;
    }

    /// <summary>
    /// The references of a kind the csproj includes, in order, as <paramref name="key"/> gives them (a project's name from
    /// its path, a package id as is): the <c>Include</c> items, less those a <c>Remove</c> of the same csproj takes out,
    /// matched by key (case-insensitive), so <c>$(RepoRoot)\src\X.csproj</c> removes <c>..\..\src\X.csproj</c>. An
    /// <c>Update</c> changes metadata only and adds no reference. A <c>Remove</c> of an item added elsewhere (a
    /// <c>Directory.Build.props</c>) has nothing to take out: those are not read.
    /// </summary>
    internal static List<string> References(XDocument doc, string kind, Func<string, string> key)
    {
        var ns = doc.Root!.Name.Namespace;
        var items = doc.Descendants(ns + kind).ToList();
        var removed = items.Select(item => item.Attribute("Remove")?.Value)
            .OfType<string>()
            .Select(key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. items.Select(item => item.Attribute("Include")?.Value)
            .OfType<string>()
            .Select(key)
            .Where(reference => !removed.Contains(reference))];
    }

    /// <summary>
    /// The project SDKs whose default <c>OutputType</c> is <c>Exe</c> (ASP.NET Core services, worker services, Blazor
    /// WebAssembly apps). A Razor class library (<c>Microsoft.NET.Sdk.Razor</c>) is a library.
    /// </summary>
    private static readonly string[] ExecutableSdks = ["Microsoft.NET.Sdk.Web", "Microsoft.NET.Sdk.Worker", "Microsoft.NET.Sdk.BlazorWebAssembly"];

    /// <summary>
    /// An executable: an explicit <c>OutputType</c> of <c>Exe</c> or <c>WinExe</c>, or, without any <c>OutputType</c>,
    /// a project SDK that defaults to <c>Exe</c> (<see cref="ExecutableSdks"/>), named in the <c>Sdk</c> attribute
    /// (<c>Name/version</c>, <c>;</c>-separated) or an <c>&lt;Sdk Name&gt;</c> element.
    /// </summary>
    internal static bool IsExecutable(XDocument doc)
    {
        var ns = doc.Root!.Name.Namespace;
        var outputTypes = doc.Descendants(ns + "OutputType").Select(elem => elem.Value.Trim()).ToList();
        if (outputTypes.Count > 0)
        {
            return outputTypes.Any(outputType => string.Equals(outputType, "Exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(outputType, "WinExe", StringComparison.OrdinalIgnoreCase));
        }

        var sdks = (doc.Root.Attribute("Sdk")?.Value ?? "").Split(';')
            .Concat(doc.Root.Elements(ns + "Sdk").Select(elem => elem.Attribute("Name")?.Value ?? ""))
            .Select(sdk => sdk.Split('/')[0].Trim());
        return sdks.Any(sdk => ExecutableSdks.Contains(sdk, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A test project, as the SDK knows it: <c>IsTestProject</c> set to true, or a reference to
    /// <c>Microsoft.NET.Test.Sdk</c> (xUnit, NUnit and MSTest projects all have one), or the <c>MSTest.Sdk</c> project SDK.
    /// </summary>
    internal static bool IsTestProject(XDocument doc)
    {
        var ns = doc.Root!.Name.Namespace;
        return (doc.Root.Attribute("Sdk")?.Value.StartsWith("MSTest.Sdk", StringComparison.OrdinalIgnoreCase) ?? false)
            || doc.Root.Elements(ns + "PropertyGroup").Elements(ns + "IsTestProject")
                .Any(elem => string.Equals(elem.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            || doc.Descendants(ns + "PackageReference")
                .Any(elem => string.Equals(elem.Attribute("Include")?.Value, "Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// <see cref="ProjectNode.Packable"/>, null when it is the default. A library produces a package unless <c>IsPackable</c>
    /// is false: MSBuild's value when it evaluated the project, else the csproj's last one (a <c>$(…)</c> counts as unknown,
    /// so the library is kept: <c>go</c>'s <c>not-packed</c> check is the safety net). A test project produces none unless
    /// its own csproj sets <c>IsPackable</c> to true: the test SDK's default false comes from a package, which an
    /// evaluation before restore doesn't see.
    /// </summary>
    internal static bool? ReadPackable(XDocument doc, bool test, bool? evaluated)
    {
        var ns = doc.Root!.Name.Namespace;
        var declared = doc.Root.Elements(ns + "PropertyGroup").Elements(ns + "IsPackable")
            .Select(elem => bool.TryParse(elem.Value.Trim(), out bool value) ? value : (bool?)null)
            .LastOrDefault();
        if (test)
            return declared == true ? true : null;
        return (evaluated ?? declared) == false ? false : null;
    }

    /// <summary>
    /// A .NET tool (<see cref="ProjectNode.Tool"/>): <c>PackAsTool</c> true, as MSBuild evaluated it, else the csproj's last
    /// value (a <c>$(…)</c> counts as false: the executable stays a service, as before tools were packed).
    /// </summary>
    internal static bool IsTool(XDocument doc, bool? evaluated)
    {
        var ns = doc.Root!.Name.Namespace;
        var declared = doc.Root.Elements(ns + "PropertyGroup").Elements(ns + "PackAsTool")
            .Select(elem => bool.TryParse(elem.Value.Trim(), out bool value) ? value : (bool?)null)
            .LastOrDefault();
        return (evaluated ?? declared) == true;
    }

    /// <summary>
    /// The version written in the csproj, as the SDK derives it: <c>Version</c>, else <c>VersionPrefix</c> with
    /// its <c>VersionSuffix</c>, else 1.0.0. Only properties count, not a <c>&lt;Version&gt;</c> child of a
    /// <c>PackageReference</c>. A value MSBuild would have to evaluate (<c>$(Major).0.0</c>) is left out with a warning,
    /// except a suffix (<c>$(BuildNumber)</c>, usually empty outside CI), which is just dropped.
    /// </summary>
    internal static ProjectVersion ReadVersion(XDocument doc, string csproj)
    {
        var ns = doc.Root!.Name.Namespace;
        string? Property(string name) => doc.Root.Elements(ns + "PropertyGroup").Elements(ns + name)
            .Select(elem => elem.Value.Trim())
            .FirstOrDefault(value => value.Length != 0);

        string? version = Property("Version");
        if (version == null && Property("VersionPrefix") is { } prefix)
            version = Property("VersionSuffix") is { } suffix && !suffix.Contains("$(") ? $"{prefix}-{suffix}" : prefix;
        if (version == null)
            return ProjectVersion.Parse(null);
        if (version.Contains("$("))
        {
            logger.LogWarning(DiagnosticEvents.UnevaluatedVersion, "Version {Version} of {Project} needs MSBuild to evaluate it, 1.0.0 used instead", version, csproj);
            return ProjectVersion.Parse(null);
        }
        return ProjectVersion.Parse(version);
    }

    public static DependencyGraph FromConfig(LocalRunConfig config)
    {
        return new DependencyGraph(config.Projects);
    }

    public void RetainDependsOn(IEnumerable<string> names) => Retain(usersOf: names, depsOf: null, union: false);

    public void RetainIsDependencyOf(IEnumerable<string> names) => Retain(usersOf: null, depsOf: names, union: false);

    /// <summary>
    /// Keeps the given projects with all their users (<paramref name="usersOf"/>) and/or with all their
    /// dependencies (<paramref name="depsOf"/>), transitively. Names within one list are OR'ed. When both
    /// lists are given, the two sets are intersected (the projects between them), or united with
    /// <paramref name="union"/>. Both sets come from the full graph, before anything is pruned.
    /// </summary>
    /// <param name="withServices">
    /// Also keep every executable that has a kept project in its dependency tree, with the libraries between
    /// them: those executables would otherwise not run the change (a library they get as a package would
    /// not be repacked). Libraries using the kept projects but leading to no executable stay out.
    /// </param>
    /// <returns>The projects added by <paramref name="withServices"/>, sorted by name.</returns>
    public List<string> Retain(IEnumerable<string>? usersOf, IEnumerable<string>? depsOf, bool union, bool withServices = false)
    {
        HashSet<Node>? users = usersOf == null ? null : Collect(usersOf, CollectDependents);
        HashSet<Node>? dependencies = depsOf == null ? null : Collect(depsOf, CollectDependencies);

        HashSet<Node> keep;
        if (users == null || dependencies == null)
        {
            keep = users ?? dependencies ?? [.. _nodesPerName.Values];
        }
        else
        {
            keep = users;
            if (union)
                keep.UnionWith(dependencies);
            else
                keep.IntersectWith(dependencies);
        }

        List<string> added = [];
        if (withServices)
        {
            var usersOfKept = new HashSet<Node>();
            foreach (var node in keep)
                CollectDependents(node, usersOfKept);
            var neededByServices = new HashSet<Node>();
            foreach (var service in usersOfKept.Where(node => node.Project.Type == "executable"))
                CollectDependencies(service, neededByServices);

            usersOfKept.IntersectWith(neededByServices);
            added = [.. usersOfKept.Where(node => !keep.Contains(node))
                .Select(node => node.Project.Name).Order(StringComparer.OrdinalIgnoreCase)];
            keep.UnionWith(usersOfKept);
        }
        Prune(keep);
        return added;
    }

    /// <summary>The names, among those given, that match no project of the graph (including collided names).</summary>
    public List<string> FindUnknown(IEnumerable<string> names) => [.. names.Where(name => !_nodesPerName.ContainsKey(name))];

    /// <summary>The names, among those given, that were left out because several projects share them.</summary>
    public List<string> FindCollided(IEnumerable<string> names)
        => [.. names.Where(name => Collisions.Any(collision => collision.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))];

    private HashSet<Node> Collect(IEnumerable<string> names, Action<Node, HashSet<Node>> collect)
    {
        var collected = new HashSet<Node>();
        foreach (var name in names)
        {
            if (_nodesPerName.TryGetValue(name, out var target))
            {
                collect(target, collected);
            }
        }
        return collected;
    }

    private void Traverse(Node start, Func<Node, IEnumerable<Node>> neighborSelector, HashSet<Node> visited)
    {
        var queue = new Queue<Node>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current))
            {
                continue;
            }

            foreach (var neighbor in neighborSelector(current))
            {
                queue.Enqueue(neighbor);
            }
        }
    }

    private void CollectDependencies(Node node, HashSet<Node> visited)
        => Traverse(node, n => n.DependsOn, visited);

    private void CollectDependents(Node node, HashSet<Node> visited)
        => Traverse(node, n => n.Dependents, visited);

    private void Prune(HashSet<Node> keep)
    {
        var all = _nodesPerName.Values.ToList();
        foreach (var node in all)
        {
            if (!keep.Contains(node))
            {
                _nodesPerName.Remove(node.Project.Name);
            }
            else
            {
                node.DependsOn.RemoveWhere(d => !keep.Contains(d));
                node.Dependents.RemoveWhere(d => !keep.Contains(d));
            }
        }
    }

    /// <summary>Projects left out by <c>--exclude</c>, each list sorted by name.</summary>
    /// <param name="Projects">The projects removed (those named and still in the graph).</param>
    /// <param name="Dependents">The projects kept without their direct dependency on them.</param>
    /// <param name="Users">Every project kept that uses them, directly or not: the rest of their branch.</param>
    public sealed record ExcludedProjects(IReadOnlyList<string> Projects, IReadOnlyList<string> Dependents, IReadOnlyList<string> Users);

    /// <summary>
    /// Removes the given projects; names not in the graph (left out by a filter already) are ignored. The projects
    /// depending on them are kept, without those dependencies.
    /// </summary>
    public ExcludedProjects Exclude(IEnumerable<string> names)
    {
        var excluded = names.Select(name => _nodesPerName.GetValueOrDefault(name)).OfType<Node>().ToHashSet();
        var users = new HashSet<Node>();
        foreach (var node in excluded)
            CollectDependents(node, users);
        users.ExceptWith(excluded);

        static List<string> Sorted(IEnumerable<Node> nodes)
            => [.. nodes.Select(node => node.Project.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        var result = new ExcludedProjects(Sorted(excluded),
            Sorted(excluded.SelectMany(node => node.Dependents).Where(node => !excluded.Contains(node))), Sorted(users));
        Prune([.. _nodesPerName.Values.Where(node => !excluded.Contains(node))]);
        return result;
    }

    /// <summary>A dependency cycle that was left out of the graph, and the projects that depended on it.</summary>
    public sealed record DependencyCycle(IReadOnlyList<string> Projects, IReadOnlyList<string> Dependents);

    /// <summary>
    /// Removes every project that is part of a dependency cycle, so the rest of the graph can still be
    /// ordered. Projects depending on a cycle are kept, without those dependencies.
    /// </summary>
    public List<DependencyCycle> RemoveCycles()
    {
        // A cycle is a strongly connected component of more than one project, or a project referencing itself
        List<HashSet<Node>> cycles = [.. FindStronglyConnectedComponents()
            .Where(component => component.Count > 1 || component.Single().DependsOn.Contains(component.Single()))];
        if (cycles.Count == 0)
            return [];

        var inCycle = cycles.SelectMany(cycle => cycle).ToHashSet();
        var removed = cycles
            .Select(cycle => new DependencyCycle(
                [.. cycle.Select(node => node.Project.Name).Order(StringComparer.OrdinalIgnoreCase)],
                [.. cycle.SelectMany(node => node.Dependents).Where(node => !inCycle.Contains(node))
                    .Select(node => node.Project.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase)]))
            .OrderBy(cycle => cycle.Projects[0], StringComparer.OrdinalIgnoreCase)
            .ToList();
        Prune([.. _nodesPerName.Values.Where(node => !inCycle.Contains(node))]);
        return removed;
    }

    /// <summary>Tarjan's algorithm over the DependsOn edges.</summary>
    private List<HashSet<Node>> FindStronglyConnectedComponents()
    {
        var index = new Dictionary<Node, int>();
        var lowLink = new Dictionary<Node, int>();
        var stack = new Stack<Node>();
        var onStack = new HashSet<Node>();
        var components = new List<HashSet<Node>>();

        void Visit(Node node)
        {
            index[node] = lowLink[node] = index.Count;
            stack.Push(node);
            onStack.Add(node);

            foreach (var dependency in node.DependsOn)
            {
                if (!index.ContainsKey(dependency))
                {
                    Visit(dependency);
                    lowLink[node] = Math.Min(lowLink[node], lowLink[dependency]);
                }
                else if (onStack.Contains(dependency))
                {
                    lowLink[node] = Math.Min(lowLink[node], index[dependency]);
                }
            }

            if (lowLink[node] == index[node])
            {
                var component = new HashSet<Node>();
                Node member;
                do
                {
                    member = stack.Pop();
                    onStack.Remove(member);
                    component.Add(member);
                }
                while (member != node);
                components.Add(component);
            }
        }

        foreach (var node in _nodesPerName.Values)
        {
            if (!index.ContainsKey(node))
                Visit(node);
        }
        return components;
    }

    public Dictionary<string, int> ComputeNameToDepth()
    {
        Dictionary<string, int> nameToDepth = new();
        int depth = 0;
        List<List<Node>> projectsClasses = TopologicalClassOrder();
        foreach (var projectsClass in projectsClasses)
        {
            foreach (var proj in projectsClass)
            {
                nameToDepth[proj.Project.Name] = depth;
            }
            depth++;
        }

        return nameToDepth;
    }

    public IEnumerable<IEnumerable<ProjectNode>> ConnectedComponents => GetConnectedComponents().Select(component => component.Select(node => node.Project));

    private List<HashSet<Node>> GetConnectedComponents()
    {
        var components = new List<HashSet<Node>>();
        var visited = new HashSet<Node>();

        foreach (var node in _nodesPerName.Values)
        {
            if (visited.Contains(node))
                continue;

            var component = new HashSet<Node>();
            var queue = new Queue<Node>();
            queue.Enqueue(node);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!visited.Add(current))
                    continue;

                component.Add(current);

                foreach (var neighbor in current.Dependents.Concat(current.DependsOn))
                {
                    if (!visited.Contains(neighbor))
                        queue.Enqueue(neighbor);
                }
            }

            components.Add(component);
        }

        return components;
    }

    /// <summary>
    /// Kahn's algorithm, layered: a node lands in the layer right after its deepest dependency,
    /// so its depth is the longest path from a root and every dependency sits in a strictly lower layer.
    /// Layers are sorted by name to keep the output deterministic.
    /// </summary>
    private List<List<Node>> TopologicalClassOrder()
    {
        var remainingDependencies = _nodesPerName.Values.ToDictionary(node => node, node => node.DependsOn.Count);
        List<List<Node>> topologicalClassOrder = [];

        List<Node> currentClass = [.. RootsNodes];
        while (currentClass.Count != 0)
        {
            currentClass.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Project.Name, b.Project.Name));
            topologicalClassOrder.Add(currentClass);

            List<Node> nextClass = [];
            foreach (var node in currentClass)
            {
                foreach (var dependent in node.Dependents)
                {
                    if (--remainingDependencies[dependent] == 0)
                    {
                        nextClass.Add(dependent);
                    }
                }
            }
            currentClass = nextClass;
        }

        var unordered = remainingDependencies.Where(kv => kv.Value > 0).Select(kv => kv.Key.Project.Name).Order().ToList();
        if (unordered.Count != 0)
        {
            throw new InvalidOperationException($"Dependency cycle detected, cannot order: {string.Join(", ", unordered)}");
        }

        return topologicalClassOrder;
    }

    public IEnumerable<ProjectNode> TopologicalOrder()
    {
        return TopologicalClassOrder().SelectMany(level => level.Select(node => node.Project));
    }

    public IEnumerable<ProjectNode> AllProjects => _nodesPerName.Values.Select(n => n.Project);

    public override string ToString()
    {
        return $"Size={_nodesPerName.Count}, Nodes=[{string.Join(", ", _nodesPerName.Select(_node => _node.Key))}]";
    }

    internal bool TryGetFromName(string name, out ProjectNode? projectNode)
    {
        if (!_nodesPerName.TryGetValue(name, out var node))
        {
            projectNode = null;
            return false;
        }
        projectNode = node.Project;
        return true;
    }
}

