# LocalRun

[![NuGet](https://img.shields.io/nuget/v/LocalRun)](https://www.nuget.org/packages/LocalRun)

**Rebuild and run only what matters locally.**

LocalRun is a .NET command-line tool for working across many repositories whose projects depend on
each other through NuGet packages. It scans a directory tree of repositories, builds the dependency
graph between their projects, and then:

- **plots** that graph as an interactive HTML page, projects framed by solution,
- **bumps versions** and **repacks** the libraries you changed into a local NuGet feed, in dependency order,
- **runs** the executables that consume them, in dependency order.

Typical use: you change a shared library deep in the stack and want to test it end to end in the
services that consume it — without publishing to a shared feed, and without hand-packing a dozen
packages in the right order.

LocalRun is the `lrun` command-line tool (`src/LocalRun/`): one command per invocation, exit codes,
no prompts, so it works the same from your shell, scripts, CI jobs and other programs.

```sh
dotnet tool install -g LocalRun
lrun help
```

LocalRun is young (`0.x`): commands and file formats may still change between minor versions, as listed in
[CHANGELOG.md](CHANGELOG.md). Issues and feedback are welcome on GitHub; please include `lrun --version`.

---

## Contents

- [How it works](#how-it-works)
- [Requirements](#requirements)
- [Installation](#installation)
- [Quick start](#quick-start)
- [Command reference](#command-reference)
- [The files LocalRun reads and writes](#the-files-localrun-reads-and-writes)
- [Versioning rules](#versioning-rules)
- [Calling LocalRun from other code](#calling-localrun-from-other-code)
- [Logging](#logging)
- [Repository layout](#repository-layout)
- [Development](#development)
- [Troubleshooting](#troubleshooting)
- [Known limitations](#known-limitations)
- [Licence](#licence)

---

## How it works

LocalRun is a pipeline of small commands. Each step writes a JSON file that the next step reads,
so you can **inspect or hand-edit** the plan between steps.

```
              build                     pack --dry-run                      go
 repos/ ───────────────► localrun.config.json ───────────────► repack.config.json ──────────► local NuGet feed
                               │      │         └─────────────── pack ───────────────┘        (~/.localnuget)
                          plot │      │ up
                               ▼      ▼
               dependencies.html    dotnet run, executables in dependency order
```

1. **`build`** finds every `*.csproj` under the root, reads its name, type (executable for an `OutputType` of `Exe`/`WinExe`, or a Web, Worker or Blazor WebAssembly SDK without one),
   version (`<Version>`, else `<VersionPrefix>`-`<VersionSuffix>`), `ProjectReference`s and `PackageReference`s, and maps projects to the `*.sln` / `*.slnx` files
   that reference them. Optional filters keep only the part of the graph you care about. It also records
   each library's latest version on your NuGet sources and in the local feed (unless `--csproj`). The result
   is written in topological order to `localrun.config.json`.
2. **`plot`** renders that graph as a self-contained interactive HTML page (no internet access needed).
3. **`pack`** decides, for every library and .NET tool that produces a package, the version it will be packed as (other
   executables are left out, as `up` builds them from source, and so are libraries with `IsPackable` false and test projects): the config's version (the
   latest one when recorded, else the csproj's), bumped, with your suffix and an iteration number that
   goes up each time you pack the same versions again. The plan is written to `repack.config.json`, then
   executed as `go` does. With `--dry-run`, it stops there, for you to review or edit the plan.
4. **`go`** executes a plan: `dotnet restore` with the local feed added to your sources, then
   `dotnet pack --no-restore -o <feed>`, each project getting its planned version.
5. **`up`** builds the executables of the config (not its .NET tools, unless named), then starts them all side by side, dependencies
   first, until they exit or you press Ctrl+C (or run `lrun down` from another shell).

### The dependency graph

- A **node** is a project. Its **dependencies** are the names of its `ProjectReference`s and the ids
  of its `PackageReference`s. A package id is matched to the project packed under it: its `<PackageId>`,
  else `<AssemblyName>`, else its name (as the SDK does), so `Acme.Lib` finds the project `Lib`.
- A dependency is kept only if **some solution under the root references a project with that name**,
  i.e. it is one of *your* projects. Third-party packages (`Newtonsoft.Json`, …) are dropped.
  `--include-external` keeps every dependency, including projects that no solution references.
- **Test projects** (referencing `Microsoft.NET.Test.Sdk`, `<IsTestProject>true</IsTestProject>`, or the
  `MSTest.Sdk` SDK) are left out, as nothing is packed from or run with them; `--tests` keeps them.
- Projects are ordered with a **layered Kahn's algorithm**. A project's **depth** is the length of
  the longest path from a root (a project with no dependencies), so every dependency sits at a strictly
  lower depth than its dependents. Within a depth, projects are sorted by name so output is deterministic.
- A **dependency cycle** cannot be ordered, so `build` leaves its projects out of the config, with a
  warning naming them, and carries on with the rest. Projects that depended on the cycle are kept
  without that dependency, and named in a second warning: packing or running them may fail.
  (A cycle written into a config by hand still fails the command that reads it.)
- Projects are identified **by file name**, since that's all a dependency names. When several projects
  share a name (e.g. a library copied into two repos), `build` can't tell which one a dependency means,
  so it logs an **error** listing their paths and leaves all of them out. The rest of the config is
  still written, and projects that depended on the name are kept without it, named in a warning.
  Naming such a project in `--users-of` or `--deps-of` fails with exit code `2`.
- Independent sub-graphs (**connected components**) are repacked in parallel; within a component,
  all projects of the same depth are packed in parallel, depth by depth.

---

## Requirements

- **.NET SDK 8.0 or later** (`dotnet` on the `PATH`). LocalRun itself targets `net8.0`, and it shells
  out to `dotnet restore`, `dotnet pack`, `dotnet clean` and `dotnet run`.
- **Tested on Windows x64**, which is what CI runs. It is written to run on Linux and macOS too, but that
  is untested. `plot` needs nothing native: its page opens in any recent browser.
- For `build` (unless `--csproj`): the NuGet sources that apply to each project, as for a restore from its folder,
  plus the local feed.

---

## Installation

### From nuget.org (recommended)

```sh
dotnet tool install -g LocalRun     # then: dotnet tool update -g LocalRun
lrun --version
```

If you installed a build from source before 0.1.0 (`1.0.0-local-…` in `dotnet tool list -g`), run
`dotnet tool uninstall -g LocalRun` first: that version sorts above the releases.

### Run from source

```sh
git clone https://github.com/Salefou/LocalRun.git
cd LocalRun
dotnet run --project src/LocalRun -- help
```

Note the `--`: everything after it is passed to LocalRun rather than to `dotnet run`.

### Install your working copy as the tool

When working on LocalRun itself, one script builds, packs and installs your checkout as the `lrun` tool,
replacing whatever version is installed (a release included):

```bat
scripts\install-tools.cmd                        :: global install: lrun on the PATH
scripts\install-tools.cmd -ToolPath C:\tools     :: or into a folder of your choice
lrun help
```

The script also uninstalls `lrun-repl`, the interactive prompt LocalRun used to ship, if it finds it.

Re-run it after pulling or changing code to update the tool. On Windows, use **`install-tools.cmd`**:
it works from cmd, any terminal or a double-click in Explorer, and runs the PowerShell script with
`-ExecutionPolicy Bypass` for that one process, so you don't have to change your machine's execution
policy. From a PowerShell prompt, `./scripts/install-tools.ps1` also works if your policy allows
scripts. On Linux/macOS, run `pwsh ./scripts/install-tools.ps1` (PowerShell 7).
From automation, call `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\install-tools.ps1`
directly: the `.cmd` waits for a key press when it thinks it was double-clicked.

**Why use the installed tool rather than `bin/`?** The tool runs from the .NET tool store
(`~/.dotnet/tools`), and the script builds in `artifacts/` rather than `bin/`. So the LocalRun you
*use* never locks the build output of the LocalRun you're *working on*: you can keep an `lrun up`
going while you build, test or debug in Visual Studio. The only thing that can block an update is a
running installed `lrun` — exit it and re-run the script.

What the script does, if you prefer doing it by hand:

```sh
dotnet pack src/LocalRun -c Release -o ./nupkg -p:VersionSuffix=local-0001-1a2b3c4
dotnet tool uninstall --global LocalRun
dotnet tool install --global LocalRun --add-source ./nupkg --version 0.1.1-local-0001-1a2b3c4
```

Every pack needs a **new** version. The script builds it as `<next release>-local-<build>-<commit>`,
e.g. `0.1.1-local-0042-1a2b3c4`, where the next release is `<VersionPrefix>` in the csproj
(see [Releasing](#releasing)), so `dotnet tool list` shows what you're running:

- **build**: the build number of the installed tool plus one, `0001` when none is installed. The
  installed version is the only state needed, so there's no counter file to lose. It is zero-padded
  because NuGet compares `local-0042-…` as text, where `local-10` would sort before `local-9`.
- **commit**: the short hash of `HEAD`, with `-dirty` appended when tracked files have uncommitted
  changes (`nogit` outside a git checkout).

Re-installing the same version number could reuse a stale cached copy instead of your new build.
Uninstall with `dotnet tool uninstall --global LocalRun`.

### Publish a standalone executable

```sh
dotnet publish src/LocalRun -c Release -r win-x64 --self-contained false -o ./publish
./publish/LocalRun.exe help
```

---

## Quick start

> To try every command on dummy projects first, see [`samples/`](samples/README.md): a ready-made
> multi-repo workspace with a walkthrough and the expected results.

Say your repositories are checked out under `~/work/repos`, and you changed `Shared.Pricing`, which
`OrderGateway` (an executable) consumes through two intermediate libraries.

```sh
# 0. Once per machine: set what differs from one user to the next (your local feed, your repos folder...).
#    Opens ~/.lrun/settings.json, all commented out; skip it if the defaults suit you.
lrun settings

cd ~/work

# 0b. Just asking: what uses the library, and which services would the change reach? (writes nothing)
lrun list --root ./repos --users-of Shared.Pricing --with-services

# 1. Graph everything that depends on the library you changed, and plot it (the page opens in your browser)
lrun build --root ./repos --users-of Shared.Pricing --plot

# 2. Or open the graph of the current config again, or read it as text (how it was built, versions, the plan)
lrun plot --open
lrun status

# 3. Pack everything into ~/.localnuget with a patch bump and a "dev" suffix, in dependency order
lrun pack --patch --suffix dev
#    (to review .lrun/repack.config.json first: lrun pack --patch --suffix dev --dry-run, then lrun go)

# 4. Start the executables (lrun verify first, if unsure the feed is up to date: exit code 6 means pack again)
lrun up
```

For your consumers to pick the new packages up, the local feed must be one of their NuGet sources,
e.g. once per machine:

```sh
dotnet nuget add source ~/.localnuget --name local
```

---

## Command reference

General form: `lrun <command> [options]`.

> Commands and options were renamed before the first release (e.g. `visualize` is now `plot`, `run` is now
> `up`); the old names are gone. See [CHANGELOG.md](CHANGELOG.md) for the full list and for every change since.

- Options are `--name` followed by zero or more values; values run until the next `--option`. The one command
  taking an argument, `schema <name>`, takes it before any option.
- Unknown options, repeated options, missing values and extra values are **rejected** (exit code `2`)
  rather than ignored, so typos never silently change what runs.
- **Relative paths are resolved against the current directory** — not against the location of the
  tool or of the config file.
- Values containing spaces must be quoted by your shell: `--root "C:\My Repos"`.
- Every command also takes `--json`, `--strict` and `--log-level <level>`, before or after the command name: see
  [Machine output](#machine-output---json), [Diagnostic codes](#diagnostic-codes) and [Logging](#logging).

### `build`

Scan a directory tree and write its dependency graph to a config file. It prints what it scanned, what a
filter kept, what it left out and why (name collisions, cycles, test projects), the executables `up` would
start (then, on a line of their own, the .NET tools `pack` plans and `up` doesn't run), and the config's path:

```
Scanned C:\…\samples\workspace: 11 projects in 5 solutions, 7 libraries and 4 executables
--with-services added: LrSample.OrderGateway, LrSample.Pricing, LrSample.ReportCli, LrSample.Reports
Kept 6 of 11 (--users-of LrSample.Pricing.Models, --deps-of LrSample.RiskService, --with-services)
Latest versions found for all 3 packages
Services: LrSample.RiskService, LrSample.OrderGateway, LrSample.ReportCli
Config: C:\…\samples\.lrun\localrun.config.json
Next: lrun pack
```

| Option | Default | Description |
|---|---|---|
| `--root <dir>` | your [settings](#settings), else current directory | Directory scanned recursively for `*.csproj` and `*.sln`. |
| `--local-nuget <dir>` | your [settings](#settings), else `~/.localnuget` | Local NuGet feed that `go` will pack into. Stored in the config. |
| `--config <file>` | `.lrun/localrun.config.json` | Config file to write. Parent directories are created. |
| `--users-of <names…>` | — | Keep only the given projects and everything that depends on them, directly or transitively. "What do I need to repack if I change X?" |
| `--deps-of <names…>` | — | Keep only the given projects and everything they depend on, directly or transitively. "What does executable Y need?" |
| `--union` | off | With both filters: keep the users of `--users-of` **or** the dependencies of `--deps-of`, instead of the projects between them. |
| `--git-changes` | off | Add the projects with pending git changes to the `--users-of` names (see below), so they're kept with everything that uses them. |
| `--with-services` | off | After filtering, also keep every executable that has a kept project in its dependency tree, with the libraries in between. Needs `--users-of`, `--git-changes` and/or `--deps-of`. |
| `--exclude <names…>` | — | Leave the given projects out, after the other filters (see below). |
| `--include-external` | off | Keep dependencies on projects that no solution references. |
| `--tests` | off | Keep the test projects. By default `build` leaves them out (and lists them): projects referencing `Microsoft.NET.Test.Sdk`, setting `<IsTestProject>true</IsTestProject>`, or using the `MSTest.Sdk` project SDK. |
| `--csproj` | off | Read the csproj files as they are: skip the MSBuild evaluation of versions, package ids and `IsPackable` (below), and don't query the NuGet sources: `pack` starts from the csproj versions. By default `build` reads each csproj's version, package id and `IsPackable` from its XML, and asks MSBuild (`dotnet msbuild -getProperty`, about a second per project, 8 at a time) only for the projects whose XML can't tell: a `$(…)` value, an `<Import>`, or a `Directory.Build.props` / `.targets` above it that sets `Version`, `VersionPrefix`, `VersionSuffix`, `PackageId`, `AssemblyName` or `IsPackable` or imports other files. If MSBuild fails on a project, its csproj is read as is, with a warning. `build` also records each library's highest version (prerelease included) across the NuGet sources that apply to its folder and the local feed (`--local-nuget`, queried even when no `NuGet.Config` lists it, since `go` restores with it), as `LatestVersion`; `pack` starts from it, and `plot` shows it when it differs. When a csproj version is higher than that latest (a `11.0.0-preview` in development while `10.7.0` is released), `pack` starts from the csproj version and warns once. That csproj already is the version in development, so a bump flag is ignored for it and only the suffix applies (`11.0.0-local.1`, with or without `--patch`). Projects not found keep the csproj version. To leave a source out, disable it in your `NuGet.Config` (`dotnet nuget disable source <name>`). |
| `--plot` | off | Then plot the graph just written, as [`plot`](#plot) does with its defaults (a new `.lrun/plots/dependencies-<date-time>.html`), and open it in the browser. Only on a terminal: with output redirected, the page is written and its path printed. |
| `--verify` | off | Then check the local feed against the config just written, as [`verify`](#verify) does: exit code `6` when a package is missing or stale (the config is written all the same). |

**Combining the filters**: names within one flag are OR'ed (`--users-of A B` = users of A or of B).
The two flags are AND'ed: with `--users-of X --deps-of Y` you get **the projects between X and Y**,
which are exactly what you need to repack to try your change to X in Y. Y's other dependencies haven't
changed, and other users of X aren't loaded by Y. Add `--union` to get both cones instead: everything
your change may affect **and** everything Y needs. If X and Y aren't connected, the intersection is
empty and `build` warns.

```sh
lrun build --root ./repos --users-of Shared.Pricing --deps-of OrderGateway          # between them
lrun build --root ./repos --users-of Shared.Pricing --deps-of OrderGateway --union  # both cones
lrun build --root ./repos --deps-of OrderGateway RiskService                        # what both need
lrun build --root ./repos --users-of Shared.Pricing --deps-of OrderGateway --with-services
```

**`--with-services`** answers "which other services does this touch?". It adds every executable using
any kept project, **and the libraries between them**, so `pack` repacks those libraries and the
added services really run the change. (A service getting a library as a package would otherwise keep
the old build.) Libraries that use the kept projects but lead to no service stay out. `build` logs
what the flag added.

**`--exclude`** leaves out what you don't want to pack or run, typically a sample or a test harness that doesn't build
on your machine. It applies after the other filters, so `--deps-of OrderGateway --exclude AotTestApp` keeps what
OrderGateway needs, less AotTestApp. Excluding a project that others use (a library in the middle of a chain) keeps its
users without it: they'd pack or build against the published package. `build` warns `kept-without-dependency`
(refused by `--strict`) and names the whole branch to exclude instead:

```
Excluded Shared.Pricing.Models
[WRN]   Kept without their dependency on the excluded projects (packing or running them may fail): Shared.Pricing. To leave out the whole branch: --exclude Shared.Pricing.Models OrderGateway Shared.Pricing
```

Names are matched case-insensitively against the scanned projects. An unknown name fails with exit code `2`.

**`--git-changes`** answers "what did I change, and what does it affect?" without naming anything:

```sh
lrun build --root ./repos --git-changes --plot              # my changes and all their users
lrun build --root ./repos --git-changes --deps-of OrderGateway  # only what OrderGateway needs of them
```

A project counts as **changed** when its repository has, under the project's folder:

- uncommitted changes, staged or not, or untracked files (git-ignored files don't count), or
- changes in commits that are on `HEAD` but not on origin's default branch (`origin/HEAD`, else
  `origin/main`, else `origin/master`), pushed or not. Being *behind* that branch is not a change.

When in doubt it counts more, not less: an extra project is easy to spot in the plot and delete from
`localrun.config.json` before `pack`, a missing one isn't. So a change **outside every project folder**
(`Directory.Build.props`, `global.json`, …) marks every project of that repository, and so does a
repository with no origin default branch to compare with, or one LocalRun can't read (with a warning).
A project in no git repository counts as changed too.
`build` logs, for each changed repository, why and which projects (`…\repo-two: 2 uncommitted
file(s), 1 commit(s) on feature not on origin/main -> LrSample.Pricing`).
Nothing is fetched: run `git fetch` first if origin may have moved. With no change at all, `build`
warns and writes an empty config.

### `list`

Print the projects `build` would keep, **without writing anything**: a question about the graph rather than a
step of the pipeline. It scans like `build` and takes the same filters with the same meaning, so `list --users-of X`
answers "what uses X?", `list --deps-of Y` "what does Y need?", and `list --git-changes --with-services` "which services
do my changes reach?". The projects are listed by depth (the order `go` packs in), with their type, version and
solution:

```
> lrun list --root workspace --users-of LrSample.Pricing.Models
Scanned …\workspace: 11 projects in 5 solutions, 7 libraries and 4 executables
Kept 6 of 11 (--users-of LrSample.Pricing.Models)
Depth 1/3:
  LrSample.Pricing.Models  library     1.4.2.7         Pricing.sln
Depth 2/3:
  LrSample.Pricing         library     1.4.0           Pricing.sln
  LrSample.Reports         library     1.1.0           Reporting.sln
  LrSample.RiskService     executable  0.9.0-rc.1      Trading.sln
Depth 3/3:
  LrSample.OrderGateway    executable  3.0.0           Trading.sln
  LrSample.ReportCli       executable  1.1.0           Reporting.sln
```

Options: `--root`, `--users-of`, `--deps-of`, `--union`, `--git-changes`, `--with-services`, `--exclude`, `--include-external`,
`--tests` and `--csproj`, as for [`build`](#build); unknown names fail the same way (exit code `2`). The options about
the files `build` writes (`--local-nuget`, `--config`, `--plot`) are rejected. `list` never queries the NuGet sources, so
the versions are the csproj ones (evaluated by MSBuild where needed, unless `--csproj`); depths count within the listed
projects. With `--json`, the result carries every project with its dependencies (see
[Machine output](#machine-output---json)).

### `plot`

Render the graph of a config file as `<output>.html`, a single self-contained page (the layout library,
elkjs, is inlined: no internet access needed). Nodes show the project name and version (and the latest
version when it differs), edges point from a dependency to its dependent, and colours darken with depth:
libraries are blue, executables green.

- **Groups**: projects are framed by solution, by top folder (the repository, when the root holds one
  folder per repository), or not at all (*Group by*). Projects referenced by no solution share a
  `(no solution)` frame.
- **Collapse**: click a frame's header to collapse it into one node (double-click the node to expand it).
  *Collapse all* gives the solution-level graph; `×N` on an edge means it stands for N project edges.
- **Group cycles**, in red: groups that depend on each other both ways (`A.Lib1 → B.Lib → A.Lib2`). The
  project graph has no cycle, but these solutions can't be built one after the other.
- **Cones**: hovering a node highlights the projects using it (orange, `--users-of`) and the ones it
  depends on (blue, `--deps-of`); a collapsed group stands for all its projects. Click to pin it and open a
  panel listing them, with the matching filter flags to copy, and the full `lrun build … --union --plot` command
  giving exactly what is highlighted (both cones).
- **Layout**: by default, *one band per group*: each solution is a full-width band, stacked; columns are the
  project depths, shared by all bands, so left to right is the order `go` packs in and every project edge points
  right. Related solutions stay together, dependencies above their users (roughly: by first column), each part's
  outside dependencies on a band above it; unrelated parts follow after a wider gap. *Free* is the layered layout
  of the whole graph (ELK), where unrelated parts are laid out separately and placed side by side, never inside
  another part's frame or edge loops.
- Search (Enter focuses the first match), wheel to zoom, drag anywhere to pan (boxes included: a click pins,
  a drag pans), *Fit*, Escape to clear.

Dependencies that aren't projects of the config are drawn with a grey dashed outline and dashed
edges: projects a `build` filter left out, a name collision or a cycle, and with `--include-external`
packages outside every solution. The other commands leave them alone; the projects of the config
consume them as they are (the published package, for a project left out). The solid part of the
plot is what `pack`, `go` and `up` act on.

| Option | Default | Description |
|---|---|---|
| `--config <file>` | `.lrun/localrun.config.json` | Config file to read. |
| `--output <path>` | `.lrun/plots/dependencies-<yyyyMMdd-HHmmss>` | Output path **without extension**. The default never overwrites an earlier graph (`-2`, `-3`, … within the same second). |
| `--open` | off | Open the page with the default browser (Windows, macOS `open`, Linux `xdg-open`). |

The path of the page is printed. `build --plot` opens it too, but only on a terminal: with output redirected
(CI, a script, an agent), the page is written and its path printed, and no browser starts.

### `pack`

Compute the version every library of the config will be packed as (executables are left out: nothing consumes them
as packages, and [`up`](#up) builds them from source), write the plan to a repack config, then execute it
as [`go`](#go) does. Only libraries that produce a package are planned: not those with `<IsPackable>false</IsPackable>`
(as MSBuild evaluates it when `build` asked it, a `Directory.Build.props` included, else as the csproj says), nor test
projects kept with `--tests`, unless their csproj sets `<IsPackable>true</IsPackable>`. They stay in the graph: their
users build them from source, as project references. The plan is written first, so a failed or surprising repack can be inspected. With
`--dry-run`, `pack` stops there and prints the depths `go` would go through.

**.NET tools** (`<PackAsTool>true</PackAsTool>`, read like `IsPackable`) are the executables `pack` does plan: a tool is
meant to be a package, and trying a change to it, or to a library it uses, means installing it from the feed. It is
packed after the libraries it uses, under the plan's version. `go` doesn't touch the installed tool: after a run, it
prints a hint line per tool packed, from the package's own type, e.g.

```
HINT To try LrEdge.Tool 1.0.0-local.1: 'dotnet tool uninstall -g LrEdge.Tool' if installed, then 'dotnet tool install -g LrEdge.Tool --version 1.0.0-local.1 --add-source C:\Users\me\.localnuget' (or a tool manifest instead of -g).
```

Uninstall then install, because the planned prerelease sorts below an installed release, which `dotnet tool update`
refuses on SDK 8. [`up`](#up) doesn't run tools unless named in `--only`.

| Option | Default | Description |
|---|---|---|
| `--config <file>` | `.lrun/localrun.config.json` | Config file to read. |
| `--repack-config <file>` | `.lrun/repack.config.json` | Repack config file to write. |
| `--patch` / `--minor` / `--major` | no bump | Version component to increment. At most one. |
| `--suffix <text>` | your [settings](#settings), else `local` | Prerelease label to set, without the dash, followed by the iteration number: `--suffix dev` → `1.4.3-dev.1`, then `1.4.3-dev.2` the next time. Letters, digits, `-` and `.`-separated parts. Never empty: see [why](#versioning-rules). |
| `--next` | — | Continue a prerelease: `1.5.0-alpha.9` → `1.5.0-alpha.10` (with `--suffix alpha`). A release, or a prerelease whose label sorts above the new one, is patch-bumped instead: `1.4.2` → `1.4.3-alpha.1`. |
| `--alpha` | — | Shorthand for `--next --suffix alpha`. Cannot be combined with another bump or `--suffix`. |
| `--clean` | off | Make `go` run `dotnet clean` before restoring. |
| `--configuration <name>` | `dotnet pack`'s (Release) | Build configuration to pack with, written into the plan so `go` uses it too. `Debug` lets you step into a library's code from a service you debug, with nothing optimized away. Letters, digits, `_`, `-` and `.`. [`verify`](#verify) ignores it. |
| `--dry-run` | off | Only write the plan and print what would run. Run it later with `go`, edited or not. |
| `--verify` | off | Once packed, check the local feed against the config, as [`verify`](#verify) does: exit code `6` when a package is missing or stale. Not with `--dry-run` (exit code `2`). |

```sh
lrun pack --patch --suffix dev             # plan and pack
lrun pack --patch --suffix dev --dry-run   # write the plan, review or edit it, then `lrun go`
lrun build --users-of Lib --deps-of Service && lrun pack --configuration Debug   # debug Lib from Service, the rest as packed
```

The versions are printed once for the whole plan, since the iteration number is shared: the change most
projects make, then a line for each project that differs (the full plan is in the repack config):

```
Versions: patch bump, release -> dev.1, 5 projects; 2 other(s):
  LrSample.Island.Core: 0.1.0-rc.1 -> 0.1.1-dev.1
  LrSample.Logging: 2.3.1-beta -> 2.3.2-dev.1
```

Since 0.4.0, `pack` packs: `pack --go` is rejected (exit code `2`) with a pointer to `--dry-run`. Since 0.2.0,
`build` reads the versions on your NuGet sources: `pack --remote` is rejected the same way.

See [Versioning rules](#versioning-rules) for exactly how versions are computed.

### `go`

Execute a repack config, as written by `pack --dry-run` and possibly edited by hand (to leave out a
project, or change a version). Depth by depth, all projects of a depth in parallel, every tree of the plan
together (a depth starts once the previous one is packed everywhere):

1. `dotnet clean <csproj> --verbosity minimal` (only if the plan was made with `--clean`)
2. `dotnet restore <csproj> --force -p:RestoreAdditionalProjectSources=<local feed> --verbosity minimal`:
   the local feed is used **in addition to** the sources of your `NuGet.config`, so packages of earlier
   depths come from the feed and third-party packages from your usual sources. The feed folder is
   created if it doesn't exist yet. `--force` re-resolves floating references (`*-*`) even when nothing
   else changed, so a consumer picks up the iteration packed at the depth before instead of keeping the previous one.
3. `dotnet pack <csproj> --no-restore -o <temporary folder> -p:CustomBeforeMicrosoftCommonProps=<versions.props>`,
   then the package is moved into the local feed:
   a temporary props file sets the `PackageVersion` of **every project in the plan**, matched by path.
   So a package that project-references another declares that project's planned version as its
   dependency (with a plain `-p:PackageVersion`, MSBuild would hand the packed project's own version to
   its references too). It also sets `MinVerVersionOverride`, so projects versioned by
   [MinVer](https://github.com/adamralph/minver) from git tags get the planned version too.
   A project can still set another version: a `<PackageVersion>` in its `.csproj` (`pack` warns
   `package-version-override`), or a tool setting it in a target (Nerdbank.GitVersioning, GitVersion).
   `go` reads the version of each package produced: when it isn't the planned one, it warns
   `packed-version-differs` and writes the version packed into `repack.config.json` (and the result's `to`), so the plan
   says what the feed holds. Not a failure, even with `--strict`: the override may be intended.
   A project for which `dotnet pack` produces no package (its `IsPackable` is false where `lrun` can't read it) is
   `not-packed` in the result, with a `not-packed` warning (not strict) suggesting `<IsPackable>false</IsPackable>` in its
   csproj, and `"NotPacked": true` in the plan: `verify` no longer expects it. The next `go` tries it, and warns, again.

With a plan made by `pack --configuration <name>`, `clean` and `pack` also get `-c <name>`, and `restore`
`-p:Configuration=<name>` (a package reference conditioned on the configuration then restores as it will be packed).
Without one, `dotnet` picks: Release for `pack` (SDK 8 and later).

Like `up`'s, these commands get the `Solution*` properties of the project's solution (`SolutionDir`,
`SolutionPath`, `SolutionName`, …), as when Visual Studio builds the solution. A project built on its own
has none, so an `<OutputPath>$(SolutionDir)\bin\…` would point at the root of the drive. Projects that
no solution references get none.

| Option | Default | Description |
|---|---|---|
| `--repack-config <file>` | `.lrun/repack.config.json` | Repack config file to read. |
| `--verify` | off | Once packed, check the local feed against the config, as [`verify`](#verify) does: exit code `6` when a package is missing or stale. Skipped when packing failed (exit code `4`). |
| `--config <file>` | `.lrun/localrun.config.json` | With `--verify`, the config to check against (the plan doesn't say which config it came from); read before packing. Without `--verify`: exit code `2`. |

Output (`pack` prints the same, after the versions and the plan's path):

```
> Depth 1/3: LrSample.Island.Core, LrSample.Orphan, LrSample.Primitives
[WRN] C:\…\TmpWarn.cs(1,53): warning CS0168: The variable 'unused' is declared but never used [C:\…\LrSample.Primitives.csproj]
> Depth 2/3: LrSample.Logging, LrSample.Pricing.Models
…
ok Packed 7 projects in 10 s
```

A line per depth says what is about to run (a long list ends with `and N more`). Of the `dotnet` output, only
the warnings and errors are printed, verbatim and all of them: a project targeting several frameworks prints a
warning once per framework. A failing `dotnet` command doesn't stop the others: what doesn't depend on the failed
project goes on being packed, and every project depending on it, directly or not, is `skipped` (its package would
declare a version of the failed one that never reached the feed). Then the command fails (exit code `4`), naming each
failed project with the step that failed and those skipped, then the way past them, on a line of its own:

```
FAILED go failed: dotnet failed on LrSample.Primitives (pack); skipped, as they depend on it: LrSample.Logging, LrSample.Pricing.Models, LrSample.Pricing, LrSample.Reports.
HINT To pack the others: add '--exclude LrSample.Primitives' to your 'lrun build', then run 'lrun pack' again.
```

(`×` and `»` on a terminal; with `--json`, the hint is `error.hint`.) The hint names the option to add, not a whole command: the plan doesn't record which `build` made the config. When
nothing else would be packed, there is no hint. A `dotnet` command that printed no error line has its whole output
printed. A plan written before 0.7.1 has no `DependsOn`: everything after a failing depth is skipped.

### `verify`

Check that the local feed holds an up-to-date package of every library of a config, so the services `up` starts get
the code on disk. Only what [`pack`](#pack) plans is expected, .NET tools included: other executables (`up` builds them from source), libraries
with `IsPackable` false and test projects are left out, and so are the projects the plan marks `NotPacked` (`go` found
they produced no package; `build --verify` reads no plan). Each library is:

- `ok`: its newest package in the feed was written after every file of its folder changed, and its version is not
  behind the csproj's;
- `missing`: no package of its id (`PackageId`, else the project name) in the feed: never packed there;
- `stale`, `csproj-ahead`: the csproj version is higher than the newest package's, by the number alone (a version bump
  pulled since the last pack; `1.5.0` is not ahead of `1.5.0-alpha.9`, the same rule as `pack`'s);
- `stale`, `edited`: a file of the project's folder changed after that package was written (edited, or updated by a
  pull or a branch switch). `bin/`, `obj/`, dot-folders (`.vs`) and the folders of nested projects don't count.

```
> lrun verify
[WRN] LrSample.Reports: no package in the local feed
[WRN] LrSample.Logging: stale, the csproj version 2.3.1-beta is ahead of 2.1.1-local.1 in the feed
[WRN] LrSample.Pricing: stale, Pricer.cs changed at 2026-11-07 10:02:31, after 1.4.1-local.2 was packed at 2026-11-07 09:40:12
4 of 7 packages up to date in C:\Users\you\.localnuget
FAILED verify failed: 3 of 7 packages missing or stale in the local feed: LrSample.Reports, LrSample.Logging, LrSample.Pricing. Run 'lrun pack' to repack the config.
```

It exits `0` when every library is up to date, `6` otherwise (error code `verify-failed`; each library not up to date is
a `package-missing` or `package-stale` diagnostic). `build --verify` runs the same check on the config it just wrote, and
`pack --verify` / `go --verify` on the config once its plan is packed (with the plan's `NotPacked` marks, as just written).

Only the project's own folder is looked at: a change to a `Directory.Build.props` above it, or to a library it
references, doesn't make it stale (the library has its own line). Times are the files' modification times, so a tool
touching files without changing them makes a library look stale: repacking is the safe answer. The configuration a
package was packed with (`pack --configuration`) doesn't count either: a Release package of an unchanged library is up to
date while you debug a Debug build of another.

| Option | Default | Description |
|---|---|---|
| `--config <file>` | `.lrun/localrun.config.json` | Config file to read; the feed checked is its `LocalNugetPath`. |
| `--repack-config <file>` | `.lrun/repack.config.json` | Repack config file to read, if there is one: the projects it marks `NotPacked` are not expected. |

### `status`

Print what a config holds, and the plan made from it, **from the files alone**: no scan, no NuGet source, no git. It
answers "what will `pack`, `go` and `up` work from?" without opening the JSON or the plot:

```
> lrun status
Config: …\.lrun\localrun.config.json, built 2026-11-21 10:42 (2 hours ago) by lrun 0.6.0
Root: C:\work\repos
Feed: C:\Users\you\.localnuget
Built with: --users-of Shared.Pricing, --with-services
Repositories at build: pricing main@1a2b3c4, trading (detached) 9f8e7d6
Projects: 4, 3 libraries, 1 executable
pricing\Pricing.sln
  libraries
    Shared.Pricing      d0  1.4.2  latest 1.4.3-dev.2
    Pricing.Engine      d1  2.0.0  latest 2.0.1-dev.2
trading\Trading.sln
  libraries
    Trading.Contracts   d2  3.1.0  latest 3.1.0
  executables
    OrderGateway        d3  3.0.0
Left out (filter): Reporting, ReportCli
Plan: …\.lrun\repack.config.json, written 2026-11-21 10:45 (2 hours ago), 3 packages
  Depth 1/3: Shared.Pricing 1.4.3-dev.2 -> 1.4.4-dev.3
  Depth 2/3: Pricing.Engine 2.0.1-dev.2 -> 2.0.2-dev.3
  Depth 3/3: Trading.Contracts 3.1.0 -> 3.1.1-dev.3
```

- The header comes from what `build` records in the config (`Build`, see
  [the file](#localrunconfigjson--written-by-build)): when it ran, which `lrun`, the flags, the projects found changed
  with `--git-changes`, and each repository's branch and commit at that time. A config written by an older `lrun` has
  none of it: `status` says so and shows the rest.
- Projects are grouped by solution, then libraries, executables, tools (.NET tools) and test projects (kept with
  `--tests`), each with its depth (from 0, the order `go` packs in), its csproj version and the latest version `build`
  found. A library or tool producing no package is marked `(no package)`, a test project producing one `(packed)`.
- `Left out` lists what `build` left out and why: `test`, `filter`, `name-collision` (with the paths), `cycle` (with the
  projects kept without it).
- A plan older than the config was made from an earlier one: `go` would pack that. `status` warns
  (`plan-older-than-config`; run `pack` again). With `--config` pointing elsewhere, give the matching `--repack-config`
  too: the default plan may come from another config.

While an [`up`](#up) runs with the config, a last line says so: `Running: lrun up, pid 20024, started … : OrderGateway
(pid 11484), …`.

It exits `0`, or `3` (`config-not-found`) without a config. With `--json`, the result has all of the above as data (see
[Machine output](#machine-output---json)).

| Option | Default | Description |
|---|---|---|
| `--config <file>` | `.lrun/localrun.config.json` | Config file to read. |
| `--repack-config <file>` | `.lrun/repack.config.json` | Repack config file to read, if it exists. |

### `up`

Run every project of type `executable` in the config **side by side**, like a local deployment of
the services, as `docker compose up` does for containers. .NET tools (`PackAsTool`) are commands, not services: `up` runs
one only when `--only` names it, and otherwise prints `Not running <tools> (dotnet tools: name one in --only to run it)`.

1. **Build** each executable with `dotnet build`, one at a time, in dependency order. Executables
   sharing a project reference would otherwise build it concurrently and collide on its output. After a
   build failure the others are still built, so one run shows every service a change breaks; then `up`
   stops before anything starts (exit code `4`), and only then are the failed builds' warning and error lines
   shown. Each build restores again (`--force`), so floating versions (`*-*`) take the latest in the feed,
   not what the last restore picked. As with
   `go`, the config's local feed is added to the restore sources, so the packages `go` produced are
   found even if your `NuGet.config` doesn't list that feed. Builds and runs get the `Solution*`
   properties of the project's solution, as in `go`.
2. **Start** them all, in dependency order, with `dotnet run --no-build --project <csproj>`, without
   waiting for each one. `dotnet run` still applies the project's `launchSettings.json` (URLs,
   environment variables). Every output line is prefixed with the project name. On a terminal the
   prefix has one color per service (hues spread evenly in alphabetical order), and the message is
   colored by the level read from the line: as printed for information, orange for warnings, red for
   errors, grey for debug. The colors a service prints itself are removed. Redirected output, or
   `NO_COLOR` set, stays plain. Each service's output also goes to `<logs>/<name>.log` (default
   `.lrun/logs/`), without colors and without the prefix, rewritten on each `up`: read it while it runs,
   or after, to see what one service said.
3. **Wait** until they have all exited. One-shot jobs simply finish; services run until you press
   **Ctrl+C**, or run [`lrun down`](#down) from another shell. `up` passes the Ctrl+C on to each process (on
   Windows each runs on a hidden console of its own, so the signal reaches them and nothing else sharing `up`'s
   console). Whatever is still running 10 seconds later (`--stop-timeout`) is killed, with its child processes.
   Press Ctrl+C again (or run `lrun down --force`) not to wait that long: what still runs is killed right away. So a long
   grace period costs nothing when you'd rather not wait. Ctrl+C during the builds stops `up` before anything starts.

A process that fails *on its own* (non-zero
exit code before Ctrl+C) doesn't stop the others, but makes `up` exit with code `1` once everything
has stopped. Processes stopped by Ctrl+C or `down` never count as failures.

While it runs, `up` records itself in `up.json` next to the config (its process id, each service's process id and log,
and exit code once it exited), deleted when it exits: [`down`](#down) finds it there, and [`status`](#status) shows it.
One `up` runs per config folder: starting a second one fails (exit code `1`, `up-running`) until the first is stopped.
A file left behind by an `up` that was killed is ignored, and `down` deletes it. A killed `up` writes no result either:
with `--json`, its stdout ends at the last event.

**In the background.** `up` doesn't detach itself: start it as a background job of your shell or agent, read
`.lrun/logs/<service>.log` (or `lrun status`) to see how it goes, and stop it with `lrun down`.

On Windows the started processes are also tied to `lrun` through a job object: if `lrun` is killed
without a chance to stop them (Task Manager, `taskkill /F`, stopping a debugger attached to it),
Windows ends them too, so they don't keep holding their ports and build output.

```
▸ Starting LrSample.RiskService
▸ Starting LrSample.OrderGateway
✓ 2 processes started. Press Ctrl+C (or run 'lrun down') to stop them all, again to kill them.
[LrSample.RiskService ] RiskService listening on http://localhost:5102/
[LrSample.OrderGateway] OrderGateway listening on http://localhost:5101/
■ Stopping all processes
■ LrSample.OrderGateway exited with code 0
■ LrSample.RiskService exited with code 0
```

Processes are started in dependency order, but `up` doesn't wait for one to be *ready* before
starting the next: by design, each service is expected to wait for (or retry) the ones it needs.

When an executable fails to build (often a tool missing on the machine, or a project's own build step), `up` starts
nothing and says how to start the others, on a hint line of its own (`»`, `HINT` when redirected; `error.hint` with
`--json`): `HINT To start the others: lrun up --exclude AotTestApp`. When a service exits with an error once started, it
is most likely the one you just changed: `up` hints right then to run it from your IDE, and the others with `lrun up
--exclude <it>`, and again after its final failure. The suggested command keeps the options of the run (`--config`,
`--only`, …).

| Option | Default | Description |
|---|---|---|
| `--config <file>` | `.lrun/localrun.config.json` | Config file to read. |
| `--exclude <names…>` | — | Executables not to run. Typically the service you debug: start it from your IDE, and `up` starts all the others around it. Names must be executables of the config (exit code `2` otherwise, listing them). |
| `--only <names…>` | — | Executables to run, leaving out the config's others. Same name rules as `--exclude`, which then removes from them. The way to run a .NET tool. |
| `--logs <dir>` | `.lrun/logs` | Folder of the services' log files. |
| `--stop-timeout <seconds>` | your [settings](#settings), else `10` | How long the processes get to exit after Ctrl+C before they are killed with their child processes. A whole number, `0` or more (`0` kills right away). |

Names are separated by spaces, after a single flag (not commas, and not the flag repeated):

```sh
lrun up --exclude OrderGateway             # everything but OrderGateway, which you start under the debugger
lrun up --exclude OrderGateway RiskService # several names after one flag
lrun up --only OrderGateway RiskService    # just these two
```

With `--json`, `up` writes one line of JSON per event on stdout as it happens, then the result on one last line
(see [Machine output](#machine-output---json)); the services' output is never on stdout:

```
{"event":"building","time":"…","project":"Ticker"}
{"event":"started","time":"…","project":"Ticker","pid":11408,"log":"C:\\work\\.lrun\\logs\\Ticker.log"}
{"event":"running","time":"…","count":2}
{"event":"stopping","time":"…"}
{"event":"exited","time":"…","project":"Ticker","exitCode":-1073741510,"status":"stopped"}
{"schemaVersion":1,"command":"up","status":"succeeded","exitCode":0,…}
```

| Event | When | Fields besides `event`, `time` (UTC) |
|---|---|---|
| `building` | An executable is about to be built | `project` |
| `started` | An executable was started | `project`, `pid` (of `dotnet run`), `log` |
| `running` | All were started: `up` now waits | `count` |
| `stopping` | Ctrl+C, or `lrun down` | — |
| `exited` | A process exited | `project`, `exitCode`, `status` (as in the result) |

### `down`

Stop the `up` started with a config, from another shell or process, as Ctrl+C in its console would: each service gets
Ctrl+C, whatever still runs after the grace period is killed, and `up` ends with its result as usual. `down` waits
until `up` has exited (at most its grace period plus 30 seconds, else exit code `1`). With `--force`, as a second
Ctrl+C would, nothing waits for the grace period: what still runs is killed right away, even when a stop is already
under way (a `down` still waiting, a Ctrl+C), and `down` waits 30 seconds at most.

```
> lrun down
> Stopping lrun up (pid 20024)
ok Stopped lrun up (pid 20024)
```

Without an `up` running for that config, there is nothing to stop: it says so and exits `0` (and deletes the `up.json`
of an `up` that was killed, if any). It finds the `up` through
`up.json` next to the config, so pass the same `--config` as to `up` if it wasn't the default. Windows only, as `up`
listens for the request through a named event; elsewhere, stop `up` with Ctrl+C or a signal.

| Option | Default | Description |
|---|---|---|
| `--config <file>` | `.lrun/localrun.config.json` | Config the `up` was started with. |
| `--force` | | Kill what still runs right away, without the grace period. |

### `settings`

Create your settings file if it is missing, then open it with the default app for `.json` (notepad if there is
none, on Windows). It holds what differs from one user to the next and rarely changes for you, so you don't repeat
it on every command:

```jsonc
{
  // Local NuGet feed that 'go' repacks into (default: ~/.localnuget)
  "localNuget": "~/.localnuget",
  // Directory 'build' scans for projects (default: the current directory)
  "root": "~/source/repos",
  // Prerelease label 'pack' gives the planned versions (default: local)
  "suffix": "local",
  // Seconds 'up' waits after Ctrl+C before killing the processes still running (default: 10)
  "stopTimeout": 10,
  // Least important logs every command prints: Trace, Debug, Information, Warning, Error, Critical or None (default: Information)
  "logLevel": "Information"
}
```

The file is created with all of it commented out, and never overwritten. Comments and trailing commas are allowed;
an unknown key or a bad value fails the command that reads it (`build`, `pack`, `up`) with the file's path; the
others then log at `Information`, and `lrun doctor` points at the file. `settings` checks it each time, so after a fix
it says whether the file now holds (warning `settings-invalid` otherwise; `--json`: `valid` and `problem`). Paths are
absolute or start with `~`; a relative one would depend on where you run `lrun` from. An option on the command
line (`--local-nuget`, `--root`, `--suffix`, `--stop-timeout`, `--log-level`) always wins.

| Option | Description |
|---|---|
| `--path` | Only print where the file is, without creating or opening anything (it is still checked). |

The file is `~/.lrun/settings.json`, or the path in the `LOCALRUN_SETTINGS` environment variable.

### `doctor`

Check the setup before running anything, when something doesn't work or on a new machine. It takes the root and local
feed the way `build` does (options, then settings, then defaults), so it works before the first `build`, and changes
nothing (apart from a file created and deleted in the local feed, to see that it is writable).

| Check | `fail` when | `warn` when |
|---|---|---|
| `settings` | The settings file is invalid (the other checks then use the defaults). | — |
| `dotnet` | `dotnet --version`, run from the root, fails: no SDK, or a `global.json` there pins one that isn't installed. | — |
| `root` | The root doesn't exist. | It holds no `.csproj`. |
| `local-feed` | It exists but isn't writable. A feed not created yet is fine: the first `go` creates it. | — |
| `source` | A NuGet source a project restores from (as `build` reads them, disabled ones aside) is unreachable within 15 s, or is a missing folder. A restore fails on it. | It serves no package metadata: `build` skips it. |
| `git-base` | — | A repository has no `origin/HEAD`, `origin/main` or `origin/master`: `--git-changes` counts it all as changed. |
| `git-fetch` | — | Its last fetch is more than 7 days old: `--git-changes` compares with origin as it was then (`lrun` never fetches). |

```
> lrun doctor --root samples
ok settings C:\Users\you\.lrun\settings.json: valid
ok dotnet SDK: 10.0.402
ok root C:\work\LocalRun\samples: 35 project folders in 1 git repository
ok local-feed C:\Users\you\.localnuget: writable, 228 packages
ok source: 2 ok
[ERR] source unreachable (http://lrun-samples.invalid/v3/index.json): unreachable: No such host is known. Check the URL, the network or proxy, and the credentials in NuGet.Config; or disable the source there.
[ERR] source missing-folder (C:\work\LocalRun\samples\edge-cases\unreachable-source\no-such-feed): the folder doesn't exist. Create it, fix the path, or disable the source in NuGet.Config.
ok git-base C:\work\LocalRun: origin/master
ok git-fetch C:\work\LocalRun: fetched today
8 ok, 0 warnings, 2 failures
FAILED doctor failed: 2 checks failed: source unreachable (…), source missing-folder (…).
```

(The two sources of `samples/edge-cases/unreachable-source` are broken on purpose.) Checks that pass print one line per
kind; each warning or failure gets its own line, with what to do. It exits `1` when a check fails (error code
`doctor-failed`), `0` otherwise, warnings included. With `--json`, the result lists every check with its `check`,
`subject`, `status` (`ok`, `warn`, `fail`), `message` and `hint`; each warning or failure is also a `doctor-warning` /
`doctor-failure` diagnostic.

| Option | Default | Description |
|---|---|---|
| `--root <dir>` | settings `root`, else the current directory | Directory to check, as for `build`. |
| `--local-nuget <dir>` | settings `localNuget`, else `~/.localnuget` | Local feed to check, as for `build`. |

### `schema`

Print the [JSON Schema](https://json-schema.org/) (draft 2020-12) of a file LocalRun reads or writes, as is, to save
or pipe:

| Name | Describes |
|---|---|
| `config` | `localrun.config.json`, written by `build`. |
| `repack` | `repack.config.json`, written by `pack`. |
| `result` | The [`--json` document](#machine-output---json), with each command's result and the events `up` streams (`UpEvent`). |
| `settings` | `~/.lrun/settings.json` (the schema lists the canonical names; `lrun` also accepts other cases). |

```sh
lrun schema config > .lrun/localrun.config.schema.json   # for an editor, or to generate types
```

The schemas are written by hand and tested against the types `lrun` serializes. They follow the files' schema versions:
a field renamed or removed bumps `SchemaVersion` (configs) or `schemaVersion` (`--json`), an added field doesn't. Treat
fields you don't know as ignorable. With `--json`, the result is `name` and `schema` (the schema as an object).

### `changelog`

Print what changed in each release of `lrun`, newest first, as written in [CHANGELOG.md](CHANGELOG.md). The changelog
ships inside the tool, so no network is needed. A build made after the last release (a local install, `dotnet run`)
also shows its `[Unreleased]` changes.

| Option | Default | Description |
|---|---|---|
| `--since <version>` | the whole changelog | Only the releases after this one, e.g. the version your scripts or an agent's instructions were written for. Not a version: exit code `2`. |
| `--breaking-only` | off | Only the breaking entries, and the releases that have one (their summary left out), e.g. to tell whether a script or an agent's instructions need updating at all. Nothing breaking: `No breaking changes after <version>`, and no release with `--json`. |

```sh
lrun changelog --since 0.5.1
lrun changelog --since 0.5.1 --breaking-only
```

With `--json`, the result is `since`, `breakingOnly` and `releases`, newest first, each with `version` (for unreleased changes, the
version they will ship as), `date` (null when unreleased), `unreleased`, `summary` (the paragraph a release opens
with, or null) and `sections`: `kind` (`Added`, `Changed`, `Fixed`, `Removed`, ...) and `entries`, each `text`
(markdown) and `breaking` (something that worked may now fail or behave differently).

### `help`

Print the command reference. Also `--help` and `-h`. Running `lrun` with no arguments prints it too,
with exit code `2`.

| Option | Description |
|---|---|
| `--agent` | Print instructions to paste into an agent's instead (see [From an agent](#from-an-agent)), stamped with this version. |

With `--json`, the result holds the same reference as data, so a program or an agent can learn the tool without this
README: `globalOptions`; `commands`, each with its `name`, `summary`, `arguments`, `options` (`name`, `kind`: `flag`,
`value` or `values`, `value` as shown in the help, `description`) and `aliases`; `exitCodes`; `errorCodes` (`code`,
`exitCode`, `meaning`); `diagnosticCodes` (`code`, `strict`: whether `--strict` fails on it, `meaning`);
`agentInstructions` (what `--agent` prints). `help --agent --json` returns the same document.

---

## The files LocalRun reads and writes

By default, every file LocalRun writes goes into a `.lrun` folder of the current directory (`--config`,
`--repack-config` and `--output` change that). `.lrun` holds a `.gitignore` ignoring all of it, written with the
folder (yours is kept if you write one), so running `lrun` from a repository never adds untracked files. The local
feed (`~/.localnuget`) lives elsewhere.

The configs are indented JSON, safe to commit, diff or edit by hand between steps.

`lrun schema config` and `lrun schema repack` print their JSON Schemas. A field a command doesn't know, such as a typo
in a hand edit, is ignored with an `unknown-config-field` warning naming it, so older files keep loading; `--strict`
refuses it.

Each starts with a `SchemaVersion` (absent in files written before 0.5.1, which read as `1`). It changes only when a
field is renamed, removed or changes meaning, never for an added one. A file whose `SchemaVersion` is newer than
this `lrun` reads fails with exit code `3` (`config-invalid`) instead of being misread: update `lrun`, or rerun the
step that wrote it.

### `localrun.config.json` — written by `build`

```jsonc
{
  "SchemaVersion": 1,
  "RootPath": "C:\\work\\repos",               // absolute; project paths below are relative to it
  "LocalNugetPath": "C:\\Users\\me\\.localnuget",
  "Projects": [                                 // topological order: dependencies first
    {
      "Name": "Shared.Pricing",
      "PackageId": "Acme.Pricing",              // <PackageId>, else <AssemblyName>; absent when it is the name
      "Path": "pricing\\src\\Shared.Pricing\\Shared.Pricing.csproj",
      "SolutionPath": "C:\\work\\repos\\pricing\\Pricing.sln",   // null if no solution references it
      "Type": "library",                        // "executable" for <OutputType>Exe</OutputType> (or WinExe), or a Web, Worker or Blazor WebAssembly SDK without one
      "Version": { "Major": 1, "Minor": 4, "PatchAndSuffix": "2" },   // <Version>, else <VersionPrefix>[-<VersionSuffix>], else 1.0.0
      "LatestVersion": { "Major": 1, "Minor": 5, "PatchAndSuffix": "0" },   // on your NuGet sources; absent with --csproj, for a project producing no package, or when not found
      "Dependencies": []                        // names of other projects in the graph
    }
  ],
  "Build": {                                    // how build made it, for lrun status; absent before 0.6.0
    "Time": "2026-11-21T10:42:07.512+01:00",
    "LrunVersion": "0.6.0+…",
    "Filters": "--users-of Shared.Pricing, --with-services",   // as typed; null without any
    "UsersOf": ["Shared.Pricing"], "DepsOf": null,
    "GitChanges": false, "Union": false, "WithServices": true, "IncludeExternal": false, "Tests": false, "Csproj": false,
    "Scanned": 6,                               // projects found, without tests and name collisions
    "LeftOut": [ { "Reason": "filter", "Projects": ["Reporting", "ReportCli"], "Paths": null, "Dependents": null } ],
    "Repositories": [ { "Path": "pricing", "Head": "1a2b3c4…", "Branch": "main" } ]   // Branch null when detached
  }
}
```

A test project kept with `--tests` also has `"Test": true`, a .NET tool (an executable with `PackAsTool` true) `"Tool":
true`. `"Packable"` appears only when it isn't the default: `false` for a library or tool with `IsPackable` false, `true`
for a test project whose csproj sets `IsPackable` true; `pack` plans the libraries and tools producing a package. `pack`, `go` and `up` don't read `Build`.

`build` rewrites this file from scratch, so hand edits last until the next `build`. To leave a project
out of a repack, run `build` again with a narrower selection (`--deps-of` the services you need,
`--users-of` the library you changed, or `--exclude` the project), then `pack`. To leave an executable out of `up`
only, use `up --exclude`. (Configs from before 2026-10-24 may still hold `SkipRepack` / `SkipRun` fields:
they are ignored, with an `unknown-config-field` warning.)

### `repack.config.json` — written by `pack`

```jsonc
{
  "SchemaVersion": 1,
  "LocalNugetPath": "C:\\Users\\me\\.localnuget",
  "RepackTrees": [                               // one per connected component, packed in parallel
    {
      "Projects": [                              // sorted by depth, then path
        {
          "PathToCsproj": "C:\\work\\repos\\pricing\\src\\Shared.Pricing\\Shared.Pricing.csproj",
          "Name": "Shared.Pricing",
          "PackageId": "Acme.Shared.Pricing",       // only when it isn't the name; reported by --json
          "SolutionPath": "C:\\work\\repos\\pricing\\Pricing.sln",   // gives the dotnet commands $(SolutionDir)
          "Depth": 0,
          "DependsOn": [],                       // projects of the plan it depends on: go skips it when one fails
          "FromVersion": { "Major": 1, "Minor": 4, "PatchAndSuffix": "2" },
          "ToVersion":   { "Major": 1, "Minor": 4, "PatchAndSuffix": "3-dev.1" }
        }
      ]
    }
  ],
  "Clean": false
}
```

Useful hand edits: tweak a `ToVersion`, or delete a project from a tree before `go`. `DependsOn` lists the projects
of the plan it depends on, directly or through libraries producing no package (built from source). After `go`, a project that
produced no package also has `"NotPacked": true` (see [`go`](#go)).

### `plots/dependencies-<date-time>.html` — written by `plot` (or `build --plot`)

One self-contained page per graph, about 1.6 MB, mostly the inlined layout library (delete the folder when you're
done). It holds a copy of the graph, so it doesn't change when the config does.

---

## Versioning rules

A version is stored as `Major`, `Minor` and `PatchAndSuffix` (everything after the second dot, e.g.
`3`, `3-beta`, `3.7`, `*`). The reference version is the one in the config: the `LatestVersion` recorded
by `build` (the highest on the NuGet sources of the project and in the local feed, prerelease label
included) when there is one, else the csproj version: `<Version>`, else `<VersionPrefix>` with its
`<VersionSuffix>` (dropped when written as an MSBuild property like `$(BuildNumber)`), or `1.0.0` when
absent; short versions are completed with zeros, `1.4` → `1.4.0`). `build --csproj` records none.

The rules: **a bump resets the lower components**; without one, the version is kept. **`--next` continues
a prerelease**: it keeps the version of a prerelease on the same line (`alpha.9` → `alpha.10`) or whose label
sorts below the new one (`alpha` → `beta`), and patch-bumps anything else, so it never plans below its base
(a prerelease of a released version, or `1.4.2-alpha` after `1.4.2-beta`, would sort below it).
Without a bump flag, `pack` warns about the second case (`planned-below-base`). **The prerelease label is always
replaced** by `--suffix`, which defaults to **`local`**: `pack` never plans a stable version. **An iteration number ends the label**, starting at `.1`.

| Options | `1.4.2` becomes | `1.4.2-beta` becomes | `1.4.2.7` becomes | `1.5.0-alpha.9` becomes |
|---|---|---|---|---|
| *(none)* | `1.4.2-local.1` | `1.4.2-local.1` | `1.4.2.7-local.1` | `1.5.0-local.1` |
| `--suffix dev` | `1.4.2-dev.1` | `1.4.2-dev.1` | `1.4.2.7-dev.1` | `1.5.0-dev.1` |
| `--patch` | `1.4.3-local.1` | `1.4.3-local.1` | `1.4.3-local.1` | `1.5.1-local.1` |
| `--patch --suffix dev` | `1.4.3-dev.1` | `1.4.3-dev.1` | `1.4.3-dev.1` | `1.5.1-dev.1` |
| `--next --suffix alpha` / `--alpha` | `1.4.3-alpha.1` | `1.4.3-alpha.1` | `1.4.3-alpha.1` | `1.5.0-alpha.10` |
| `--next --suffix beta` | `1.4.3-beta.1` | `1.4.2-beta.1` | `1.4.3-beta.1` | `1.5.0-beta.1` |
| `--minor` | `1.5.0-local.1` | `1.5.0-local.1` | `1.5.0-local.1` | `1.6.0-local.1` |
| `--major --suffix dev` | `2.0.0-dev.1` | `2.0.0-dev.1` | `2.0.0-dev.1` | `2.0.0-dev.1` |

A floating patch (`1.4.*`) is treated as `0`. A suffix must be a valid prerelease label: letters,
digits and `-`, optionally in dot-separated parts (`dev`, `beta.2`, `ci-42`), without the leading dash.
The iteration number is appended to it as one more part: `--suffix beta.2` → `…-beta.2.1`.

**The iteration number** is one more than the highest iteration of the planned versions already known:
as a base, in the local feed, or in the NuGet global packages folders (where consumers restored them).
It is shared by the whole plan: if Primitives reached `1.5.0-alpha.3` and Logging `2.4.0-alpha.1`, the
next pack plans `alpha.4` for both. A typical line of work:

```sh
lrun build --root ./repos --users-of Shared.Pricing    # latest Shared.Pricing: 1.4.2, released
lrun pack --alpha     # 1.4.3-alpha.1
lrun pack --alpha     # after another change, same config: 1.4.3-alpha.2
# days later: rebuild, so the config holds the latest versions again (your 1.4.3-alpha.2)
lrun build --root ./repos --users-of Shared.Pricing
lrun pack --alpha     # 1.4.3-alpha.3
```

A line started with `--minor` (or `--major`) works the same while you keep the config: the base stays
`1.4.2`, so `pack --minor --suffix alpha` plans `1.5.0-alpha.2`, `.3`… Once you rebuild, the base is your
`1.5.0-alpha.3`: continue with `pack --next --suffix alpha` (`1.5.0-alpha.4`), since `--minor` would now
start `1.6.0-alpha.1`.
Use a dot before numbers in your own labels too: prerelease parts are compared as numbers only when
they are all digits, so `alpha-10` sorts *before* `alpha-9`, while `alpha.10` sorts after `alpha.9`.

**Why never stable:** NuGet never re-downloads a version already in `~/.nuget/packages`. A local
`1.4.3` would keep shadowing the official `1.4.3` after CI publishes it, and you'd run your local build
under the official number. A prerelease label also orders your local packages *below* the real release
of the same number (`1.4.3-local.1` < `1.4.3`), so a later official release always wins. The iteration
number avoids the same trap between your own packs: each one gets a version the cache has never seen.

Consumers only pick prereleases up through a version that allows them: a floating `*-*` or `1.4.*-*`,
an exact prerelease version, or a project reference. A floating `1.4.*` ignores prereleases.

---

## Calling LocalRun from other code

The CLI is designed to be driven by scripts, CI jobs or other programs.

### Contract

| | |
|---|---|
| Invocation | `lrun <command> [options]` — one command per process, never prompts. (On Windows, executables started by `up` each run on a hidden console of their own.) |
| Exit codes | `0` success, also when there was nothing to do · `1` the command failed (anything below doesn't cover) · `2` invalid command line · `3` an input is missing or invalid (a config file, the root to scan, the settings) · `4` a `dotnet` command failed (fix the code; retrying won't help) · `5` refused by `--strict` (below) · `6` [`verify`](#verify) found a package missing or stale. |
| Output | With `--json`, one JSON document on **stdout** and the logs on stderr (see below). Otherwise, human-readable log lines on **stdout**. Redirected, they are plain: warnings and errors prefixed `[WRN] ` / `[ERR] `, steps marked `>` (starting), `+` (process started), `ok`, `FAILED`, `-` (stopped), no colours, no progress lines. Of `go`'s child `dotnet` processes, only warning and error lines are forwarded; `up` forwards its services' output. |
| Results | The JSON / HTML files at the paths you pass. Pass explicit paths rather than relying on the working directory. |
| Side effects | `--open` launches a viewer; `go` writes packages to the feed; `up` starts processes. |

Do not parse the log lines — they are for humans and may change. Use `--json`, or read the JSON files.

### Machine output (`--json`)

With `--json`, a command writes **one JSON document on stdout, and nothing else**, whether it succeeds or fails
(usage errors included), once it is done. The logs go to **stderr**, in their plain form (no colours, no glyphs,
no progress lines) even on a terminal, and `build --plot` doesn't open the page. Output is UTF-8 without a BOM.
`up` is the exception that keeps the rule line by line: it streams one event per line as it happens (see
[`up`](#up)), then writes the document **on one line**, always the last, so every line of its stdout parses.

```json
{
  "schemaVersion": 1,
  "command": "build",
  "status": "succeeded",
  "exitCode": 0,
  "durationMs": 165,
  "result": { "config": "C:\\work\\.lrun\\localrun.config.json", "...": "..." },
  "diagnostics": [
    { "code": "unspecified", "level": "warning", "message": "Did not find any solution referencing project ..." }
  ],
  "written": [ "C:\\work\\.lrun\\localrun.config.json" ],
  "error": null
}
```

| Field | |
|---|---|
| `schemaVersion` | `1`. Renaming or removing a field bumps it; new fields can appear without a bump. |
| `command` | The command as given, lowercased (`null` without one). |
| `status`, `exitCode` | `succeeded` / `failed`, and the process exit code. |
| `result` | The command's own result (below), or `null`. |
| `diagnostics` | Every warning and error logged, in order: `code` (see [Diagnostic codes](#diagnostic-codes)), `level` (`warning` / `error`), `message`. |
| `written` | Full paths of the files written. |
| `error` | `null`, or `code`, `message` and `hint`: the way past the failure when there is one (`up`: the run's command with `--exclude <failed>`; `pack`, `go`: the `--exclude` to add to `build`), else `null`. Codes, with their exit code: `usage` (`2`); `config-not-found` (run the command that writes it), `config-invalid`, `root-not-found`, `settings-invalid` (`3`); `dotnet-failed` (`4`); `strict` (`5`); `verify-failed` (`6`); `doctor-failed`, `up-running` (another `up` runs with this config: `lrun down` stops it), `command-failed` (`1`, anything else). Branch on the code, not on the message. |

Results:

| Command | `result` |
|---|---|
| `build` | `config`, `root`, `localNuget`, `filters` (as typed, or `null`), `scanned` (projects found, without tests and name collisions), `projects` (`total`, `libraries`, `executables`, tools counted as executables), `services` (the executables `up` runs), `tools` (the .NET tools: planned by `pack`, run by `up` only when named), `leftOut` (see below), `gitChanges` (the changed projects, with `--git-changes`), `plot` (with `--plot`). |
| `list` | `root`, `filters`, `scanned`, `counts` (`total`, `libraries`, `executables`), `projects` in dependency order: `name`, `packageId`, `type` (`library` / `executable`), `depth` (from 0), `version` (the csproj's), `path` (relative to the root), `solution` (full path, or `null`), `dependencies` (as in the config: listed or not), `latestVersion` (always `null`: `list` never queries the sources), `test` (a test project, with `--tests`), `packable` (whether it produces a package, so `pack` plans it), `tool` (a .NET tool: `PackAsTool` true); then `leftOut` and `gitChanges`, as for `build`. `written` is empty. |
| `status` | `config`, `written` (when the file was last written), `root`, `localNuget`, `build` (the config's `Build` in camelCase, or `null` for an older config), `counts`, `projects` as in `list` (with `latestVersion`), `plan` (`null` without one): `path`, `written`, `olderThanConfig`, `clean`, `configuration` (absent without one), `packages` in packing order (`project`, `packageId`, `depth`, `from`, `to`); `running`: the `up` running with this config, as in `down`'s `up`, or `null`. `written` (the envelope's) is empty. |
| `verify` | `config`, `feed`, `libraries` (the packages expected, .NET tools included), `ok`, `missing`, `stale` (counts), `packages` in config order: `project`, `packageId`, `status` (`ok`, `missing`, `stale`), `reason` (for `stale`: `csproj-ahead` or `edited`), `csprojVersion`, `feedVersion` (the newest in the feed), `packedAt`, `editedFile` (relative to the project's folder) and `editedAt` (times in UTC). `build --verify` puts the same object under `verify` in its result. |
| `pack`, `go` | `plan` (the repack config's path), `packed` (`false` with `--dry-run`, or when packing failed), `packages` in packing order: `project`, `packageId`, `depth`, `from`, `to`, `status`, `durationMs`, `failure`, `skippedFor`. `verify`: with `--verify`, the same object as `verify`'s result, checked once packed (null without it, or when packing failed). `status` is `planned` (dry run), `packed`, `not-packed` (the pack succeeded but produced no package: warning `not-packed`), `failed`, or `skipped` (it depends on a failed project, directly or not: `skippedFor` names the failed ones, null otherwise). `durationMs` is the time in the project's `dotnet` commands. `failure` is `step` (`clean`, `restore`, `pack`), `exitCode`, `output`: the command's error lines, or its last lines when it printed none (at most 20), `errors`: those lines as data, each `code`, `message`, `file`, `line`, `column` and `project` (null when the line doesn't say; `project` is the one being built, maybe one the failing project references), at most 50, and `errorCount`, before that cap. MSBuild's summary repeats each error and a multi-targeted project reports it once per framework: `errors` holds it once. When no line is in MSBuild's format (a crash, a timeout), `errors` is empty: read `output`. |
| `plot` | `plot`: the page's path. |
| `settings` | `path`, `created`, `valid` (false when the commands reading the file would fail on it), `problem`. |
| `version` | `version`. |
| `help` | `help`: the help text; `globalOptions`, `commands`, `exitCodes`, `errorCodes`, `diagnosticCodes`: the same as data (see [`help`](#help)). |
| `schema` | `name`, `schema`: the JSON Schema as an object. |
| `up` | `logs` (the folder), `services` in dependency order: `project`, `status` (`not-started`, `exited` on its own with 0, `failed` on its own otherwise, `stopped` by Ctrl+C or `down`, `killed` after the grace period or on a second Ctrl+C or `down --force`), `exitCode`, `log`, and `failure` when its build failed (as `pack`'s, step `build`). |
| `down` | `state` (the `up.json` looked at), `stopped`, `up` (`null` when none was running): `pid`, `started`, `config`, `logs`, `stopTimeout` (seconds), `services` started so far (`project`, `pid` of `dotnet run`, `log`, `exitCode` once it exited). |

`leftOut` lists what `build` left out of the config, one entry per reason: `{ "reason": "test" | "filter" | "excluded" |
"name-collision" | "cycle", "projects": [...], "paths": [...], "dependents": [...] }`. `paths` (relative to the root) is
set for a name collision; `dependents`, the projects kept without their dependency on these, for a collision, a cycle or an exclusion.

```powershell
$build = lrun build --deps-of OrderGateway --json | ConvertFrom-Json
if ($build.status -ne 'succeeded') { throw "$($build.error.code): $($build.error.message)" }
$build.result.services
```

### Diagnostic codes

Each warning and error has a code, reported in the JSON `diagnostics`. Branch on the code; the messages may change.

| Code | Meaning | `--strict` |
|---|---|---|
| `name-collision` | Several projects share a name: all left out of the config. | fails |
| `cycle-removed` | A dependency cycle left out of the config. | fails |
| `kept-without-dependency` | Projects kept without their dependency on a collision, a cycle or an excluded project (packing them may fail). | fails |
| `evaluation-failed` | MSBuild could not evaluate a project: its version and package id may be wrong. | fails |
| `unevaluated-package-id`, `unevaluated-version` | A package id or version set through MSBuild, read without it (`--csproj`, or it failed). | fails |
| `source-query-failed` | A NuGet source could not be queried (unreachable, or a local folder that doesn't exist): some latest versions may be missing. | fails |
| `package-version-override` | A csproj sets `PackageVersion`, which overrides the planned version. | fails |
| `packages-folder-unknown` | A global packages folder is unknown: an iteration number may be reused. | fails |
| `unknown-config-field` | A config file read holds fields this `lrun` doesn't know (a typo in a hand edit, or a field of another version): they are ignored. The message gives their paths (`$.Projects[3].Depht`). | fails |
| `git-changes-unavailable` | `--git-changes`: git could not be loaded (its native library), so every project in a git repository counts as changed: the filter narrowed nothing there. | fails |
| `empty-selection` | Nothing to do: no project kept, nothing to pack, no executable to run. The command succeeds. | — |
| `no-solution` | A project no solution references: its commands get no `$(SolutionDir)`. | — |
| `csproj-ahead-of-latest` | The csproj version is ahead of the latest on the sources: `pack` starts from it. | — |
| `planned-below-base` | `pack` without a bump flag gave a prerelease base a lower label on the same version (`1.0.1-q.2` → `1.0.1-local.1`): a restore of the latest won't pick it. `--next` plans above it. | — |
| `not-in-git`, `no-git-base`, `no-common-history`, `repo-unreadable` | `--git-changes` could not tell what changed, so it kept more (`no-git-base`: run `git fetch`). | — |
| `dotnet-warning`, `dotnet-error`, `dotnet-output` | A line of a `dotnet` command, verbatim (`dotnet-output`: a failed command that printed no error line). | — |
| `open-failed` | A file or page could not be opened. | — |
| `git-unavailable` | `build`: git could not be loaded (its native library), so the repositories' HEADs that `status` shows are not recorded. `build` succeeds. | — |
| `package-missing`, `package-stale` | `verify`: a library with no package in the local feed, or an outdated one. `verify` fails on them itself (exit code `6`). | — |
| `job-object-failed`, `process-killed`, `service-output` | `up`: processes may outlive `lrun` if it is killed; a process killed after the grace period (or on a second Ctrl+C, `down --force`); a service's stderr line (not `dotnet run`'s "Using launch settings from…", logged at debug level). | — |
| `stop-signal-failed` | `up`: Ctrl+C could not be passed on to its processes on a stop; those still running are killed after the grace period. | — |
| `packed-version-differs` | `go`: a package was packed under another version than planned (its build sets the version in a target); the plan now records the version packed. | — |
| `not-packed` | `go`: `dotnet pack` produced no package for a planned project (`IsPackable` false where `lrun` can't read it); the plan marks it `NotPacked`, `verify` no longer expects it. | — |
| `plan-older-than-config` | `status`: the repack plan is older than the config, so made from an earlier one; `go` would pack that. `pack` plans again. | — |
| `settings-invalid` | `settings`: the settings file can't be used (unreadable, an unknown key, a bad value); `build`, `pack` and `up` would fail on it with that error code. | — |
| `doctor-warning`, `doctor-failure` | `doctor`: a setup check that may surprise, or that will make a command fail (the result names the check). `doctor` fails on a failure itself (exit code `1`). | — |
| `unspecified` | A warning without a code yet. | — |

**`--strict`**, on any command, fails it with exit code `5` (error code `strict`) when a diagnostic marked *fails* was
logged. The command still runs to the end and writes its files, so they can be inspected. Without it, these are warnings
and the command succeeds, which suits someone at a terminal; a pipeline usually wants `--strict`. An empty selection
never fails, even with `--strict`: "nothing changed, nothing to do" is a normal outcome.

### From C#

```csharp
using System.Diagnostics;

static async Task<int> LocalRunAsync(params string[] args)
{
    var psi = new ProcessStartInfo("lrun") { RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var arg in args) psi.ArgumentList.Add(arg);   // no manual quoting needed

    using var process = Process.Start(psi)!;
    process.OutputDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine(e.Data); };
    process.BeginOutputReadLine();
    await process.WaitForExitAsync();
    return process.ExitCode;
}

string config = Path.Combine(workDir, "localrun.config.json");
if (await LocalRunAsync("build", "--root", reposDir, "--config", config,
                        "--users-of", "Shared.Pricing") != 0)
    throw new InvalidOperationException("build failed");

var graph = JsonDocument.Parse(await File.ReadAllTextAsync(config));
```

Without the global tool installed, use `dotnet` as the file name and
`"<path>/LocalRun.dll"` as the first argument (from `dotnet publish` or `bin/`).

Running in-process is also possible: reference `src/LocalRun/LocalRun.csproj` and call
`await LocalRun.Cli.LocalRunCli.RunAsync(args)`, which returns the same exit codes. Call `LocalRun.Logger.Log.Shutdown()` once before your process exits to flush the logs.
Prefer the process boundary from unrelated code: the engine's types are not a stable API.

### From PowerShell

```powershell
lrun build --root C:\work\repos --deps-of OrderGateway
if ($LASTEXITCODE -ne 0) { throw "build failed ($LASTEXITCODE)" }

lrun pack --patch --suffix "ci$env:BUILD_NUMBER"
$plan = Get-Content repack.config.json -Raw | ConvertFrom-Json
$plan.RepackTrees.Projects | Format-Table Name, Depth
```

### From an agent

An agent (a coding assistant, an automation) needs no more than `lrun help --json`, `lrun schema result` and the
exit codes. To give it the loop up front, paste the output of `lrun help --agent` into the instructions it reads in
your workspace (`AGENTS.md`, `CLAUDE.md`, ...). For this version:

```markdown
<!-- written for lrun 0.6.0 -->
## Trying a library change in its consumers: `lrun` (LocalRun)

- Learn the commands from `lrun help --json` (options, exit and error codes, diagnostic codes); the shape of
  every result from `lrun schema result`. Always pass `--json`: one JSON document on stdout, logs on stderr.
- Ask first, without writing anything: `lrun list --users-of <Library> --with-services --json`.
- Where things stand (what the config holds, how and when it was built, the plan `go` would run):
  `lrun status --json`. It reads the files only: fast, and safe to run any time.
- Then: `lrun build --users-of <Library> --with-services --json`, `lrun pack --json`, and before starting services,
  `lrun verify --json` (exit code 6: pack again).
- Branch on `exitCode` and `error.code`, never on the messages; `error.hint`, when set, is the way past the failure
  (an `--exclude` to add). Exit codes: 2 usage, 3 missing input (run the previous step),
  4 a dotnet command failed: `failure.errors` in `result.packages[]` (`pack`, `go`) or `result.services[]` (`up`)
  has each file, line and code. A `CS` code is in the code; `NU1101` (package not found) means a dependency is
  neither in the config nor on a source: add it with `--deps-of`. 5 refused by `--strict`.
- After a failed `pack`, don't start `up`: the feed holds part of the change. Options taking several names
  (`--users-of`, `--only`, ...) take them separated by spaces.
- `lrun up` stays in the foreground: run it in the background, read `.lrun/logs/<service>.log` (or
  `lrun status --json`: `result.running`), and stop it with `lrun down --json`. A second `up` is refused (`up-running`).
- When a command fails for no visible reason: `lrun doctor --json`.
- When `lrun version` is newer than the version in the comment above this section, read
  `lrun changelog --since <that version> --json` (`breaking` entries change what you do), then rewrite this section
  from `lrun help --agent`, keeping what was added to it by hand.
```

The last line keeps it current: after you upgrade `lrun`, ask the agent to update its instructions. Everything it needs
ships with the tool, so this works offline: what changed since the stamped version (`lrun changelog`), and the current
text (`lrun help --agent`). Your own additions to the section stay.

### From bash / CI

```sh
set -e                                   # any non-zero exit code stops the job
lrun build --strict --log-level Debug --root "$WORKSPACE/repos" --config "$WORKSPACE/out/localrun.config.json"
lrun plot --config "$WORKSPACE/out/localrun.config.json" --output "$WORKSPACE/out/dependencies"
```

Without `set -e`, branch on the exit code: `3` means a missing input (the step before didn't run), `4` a build error in
the code, `5` an incomplete result, `6` a local feed to repack (`lrun verify`) before starting the services.

---

## Logging

Logging uses `Microsoft.Extensions.Logging` with a compact console formatter
(`src/LocalRun/Logger/LocalRunConsoleFormatter.cs`). A command prints its **result** (what it produced or
decided, the paths of the files it wrote), its **diagnostics** (warnings and errors, never dropped) and, on a
terminal only, **progress** for the slow steps (scanning, MSBuild evaluation, querying the NuGet sources).

On a terminal, colour says the level (yellow warnings, red errors, grey debug) and a few marks say how a step
went: `›` a step starting, `▸` a process started (`up`), `✓` done, `×` failed, `■` stopped, `»` a hint (the way
past a failure: a command to run, an option to add), `→` a change. When output is redirected (a pipe, a file, CI), the
output is plain: no colours, `[DBG]` / `[WRN]` / `[ERR]` prefixes, and the marks become `>`, `+`, `ok`, `FAILED`, `-`,
`HINT` and `->`. `NO_COLOR` turns the colours off on a terminal too (the prefixes come back).

The minimum level is `Information`. Every command takes `--log-level <level>` (`Trace`, `Debug`, `Information`,
`Warning`, `Error`, `Critical`, `None`, in any case), and `logLevel` in your [settings](#settings) sets your default.
`Debug` adds timings and the full stack trace of a failing command. The `LOCALRUN_LOG_LEVEL` environment variable is
gone since 0.6.0: it is ignored.

```powershell
lrun build --log-level Debug
```

---

## Repository layout

```
LocalRun.sln                     Solution: the two projects below
src/
└─ LocalRun/                     CLI project (packed as the `lrun` .NET tool); also hosts the engine
   ├─ Program.cs                 Main: calls LocalRunCli, flushes logs
   ├─ Cli/                       LocalRunCli (command dispatch, file I/O, exit codes), CommandCatalog (the help,
   │                             as text and data), CommandReport (the --json document), Schemas, Changelog,
   │                             AgentInstructions
   ├─ Options/                   Command-line parsing (CommandLineArgs) and per-command option objects
   ├─ Core/
   │  ├─ Graph/                  DependencyGraph: building, filtering, cycles, layered topological sort
   │  ├─ Model/                  JSON-serialised types: LocalRunConfig, RepackConfig, ProjectNode, …
   │  ├─ Modules/                ConfigBuilder, RepackConfigBuilder, RepackExecutor, GraphPage,
   │  │                          NugetVersionChecker, SolutionScanner
   │  └─ Processing/             RunProcessor: the `up` command
   ├─ Resources/                 GraphPage.html (the plot page template), the vendored elkjs, the JSON
   │                             Schemas printed by `lrun schema` (Schemas/), and AgentInstructions.md
   │                             (`lrun help --agent`); CHANGELOG.md is embedded from the root
   └─ Logger/                    Logger factory and console formatter
tests/
└─ LocalRun.Tests/               xUnit tests, one folder per area of src/LocalRun (Graph, Options, …)
scripts/                         install-tools.ps1 (build, pack, install/update `lrun`) + .cmd launcher
samples/                         Dummy multi-repo workspace for hand testing (see samples/README.md)
.github/workflows/ci.yml         CI: build, test, install-script check on every PR
CLAUDE.md                        Context for AI coding assistants working on this repo
docs/agents/                     Its full per-area contracts and the project history
artifacts/                       (ignored) build output of the install script
```

The CLI and the engine share one project for now. The tests reference it.

---

## Development

```sh
dotnet build LocalRun.sln
dotnet test LocalRun.sln
```

**CI** (`.github/workflows/ci.yml`) runs on every pull request and every push to `master`, on Windows:
restore, build, test, then `install-tools.ps1 -ToolPath <temp>` in Windows PowerShell 5.1 followed by
`lrun help`. Wait for the green check before merging. To make it mandatory, add a branch protection
rule on `master` requiring the **build-and-test** check.

- Target framework: `net8.0`, nullable and implicit usings enabled.
- Projects go under `src/` (shipped code) or `tests/`, one folder each, and are added to
  `LocalRun.sln`. Keep the repository root for repo-wide files only.
- Use the installed tool for day-to-day runs (see [Installation](#install-your-working-copy-as-the-tool)),
  so `bin/` stays free for builds and debugging.
- `LocalRun` exposes internals to `LocalRun.Tests` via `InternalsVisibleTo`.

### Adding a command

1. Add a `case` in `LocalRunCli.RunAsync` and a private `…Async(CommandLineArgs args)` method.
2. Read every option through `args.Flag/Value/Values`, then call `args.EnsureAllConsumed()` **before**
   doing any work, so typos fail fast with exit code `2`.
3. Throw `UsageException` for command-line mistakes; any other exception becomes exit code `1`.
4. Resolve paths with `Path.GetFullPath` and log the absolute path of anything you write.
5. Describe it and its options in `CommandCatalog.Commands` (the text help and `help --json` come from there;
   `CommandCatalogTests` fails until every option it reads is listed), give its result a `$defs` entry in
   `Resources/Schemas/result.schema.json` (`SchemasTests`), document it in this README, and add a line under
   `[Unreleased]` in `CHANGELOG.md`.

### Releasing

`<VersionPrefix>` in `src/LocalRun/LocalRun.csproj` is always **the next version to release**.

1. Move the `[Unreleased]` entries of `CHANGELOG.md` under the new version, in a PR, and merge it. The tool embeds
   this file and `lrun changelog` parses it: keep its headings (`## [x.y.z] - yyyy-MM-dd`, `### Kind`, `- ` entries).
2. Tag that commit of `master` `v<VersionPrefix>` (e.g. `v0.1.0`) and push the tag.
   `.github/workflows/release.yml` then tests, checks the tag matches `<VersionPrefix>`, packs, pushes the
   package and its symbols to nuget.org and creates the GitHub release. nuget.org takes a few minutes, up to an
   hour, to validate and index it. A green run only means nuget.org accepted the package: the release is out once
   `dotnet tool install LocalRun --version <version> --tool-path <scratch dir> --no-http-cache` works and the
   installed `lrun version` prints it. The package download answers before the version list `dotnet tool install`
   reads, so a download that works is not enough.
3. Bump `<VersionPrefix>` to the next patch in a PR, so local builds (`0.1.1-local-…`) sort above the release
   you just made, and the next release above them.

Publishing uses nuget.org [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing):
nuget.org trusts this repository's `release.yml`, so no API key is stored. One-time setup on nuget.org: a
trusted publishing policy for owner `Salefou`, repository `LocalRun`, workflow file `release.yml`, and your
nuget.org user name (profile name, not e-mail) in the repository secret `NUGET_USER`.

`release.yml` can also be started by hand (Actions → Release → Run workflow): it then runs every step but the
publishing ones, to check a release would build and pack.

---

## Troubleshooting

Start with **`lrun doctor`**: it checks the SDK, the settings, the local feed, the NuGet sources and the git
repositories, and says what to do about each problem.

**`'…localrun.config.json' not found. Run 'lrun build' first.`** — the path is resolved against the
current directory. Run from the directory where you ran `build`, or pass `--config`. When it adds `Found
'…\localrun.config.json', written by an older lrun`: before 0.3.0 the files were written in the current directory
itself; move them into `.lrun` (or point at them with `--config` / `--repack-config`).

**`go` fails restoring a package (`NU1101`)** — restore uses your `NuGet.config` sources plus the
local feed. Check that the package's source is configured for that project (`dotnet nuget list source`),
and, for a LocalRun-packed dependency, that its project sits at a lower depth in the same plan.

**Consumers keep the old version** — check that the local feed is a NuGet source for them, that the
bumped version is higher than what they reference (or that they use a floating version), and clear
stale caches. Re-packing the **same** version number is the usual culprit: the NuGet global packages
folder keeps the first copy. `pack` plans a new iteration each time, but running `go` twice on the same
plan repacks the same versions: run `pack` again instead, or `dotnet nuget locals global-packages --clear`.

**`Dependency cycle left out of the config: A, B`** — the listed projects reference each other, possibly
through packages, so `build` dropped them. Break the cycle to get them back. `Dependency cycle
detected, cannot order` comes instead from a command reading a config whose cycle was added by hand.

**Build fails with "file is locked by LocalRun"** — a LocalRun process (often a debug session) is still
running from `bin/`. Exit it, or build to another folder: `dotnet build --artifacts-path <dir>`. To stop
it happening, run the installed tool instead of `bin/` (`scripts\install-tools.cmd`).

**"…install-tools.ps1 cannot be loaded because running scripts is disabled on this system"** — the
PowerShell execution policy blocks `.ps1` files. Use `scripts\install-tools.cmd` instead, which
bypasses it for its own process only. (If the policy is enforced by Group Policy, even that is
refused: ask your IT department.)

**"There should be an app associated with this file" / the script opens in Notepad** — a `.ps1` was
started outside PowerShell (cmd, Explorer, the Visual Studio terminal), so Windows tried to *open* it
like a document. Use `scripts\install-tools.cmd`.

**`install-tools.ps1`: "Could not install …"** — the installed `lrun` is running.
Exit it and re-run the script.

---

## Known limitations

- **`up` doesn't wait for readiness**, by design: all processes start at once, and each service is
  expected to wait for (or retry) the ones it needs. Outside Windows, processes outlive an `lrun`
  killed from outside; Ctrl+C or closing the terminal stops them, and `down` isn't available.
- **`--git-changes`** compares with your last fetch and only knows `origin`; files changed outside
  project folders mark the whole repository, even when only docs changed.
- `build` queries the sources of 8 projects at a time; a source that can't be reached costs NuGet's retries (about
  30 s) once per run, then is skipped (`--csproj` skips the queries altogether).
- Versions and package ids come from the `.csproj` XML, and from MSBuild for the projects it can't tell (see
  `--csproj`). The test is conservative on files it can follow (`Directory.Build.props` / `.targets` above the
  project) but not on others: a value set by an environment variable, a global property or a `Directory.Packages.props`
  isn't looked for, so a project not flagged is read as is. Test projects are recognised from the `.csproj` alone
  too: one whose test SDK comes from a `Directory.Build.props` is kept as a library.
- Dependencies are matched **by name**: projects with the same file name in different repos can't be
  told apart, so they're all left out of the graph (with an error), rather than handled.
- `plot` groups projects by solution or top folder, but the other commands still work project by project:
  filters take project names, and `go` packs projects, not solutions.
- A project referenced by several solutions is grouped under the first one (by path); an umbrella solution
  sorting first would gather projects of several repositories.

---

## Licence

MIT, see [LICENSE](LICENSE). The package bundles third-party components (elkjs, libgit2, NuGet
client libraries, …) under their own licences: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
