# Sample workspace

Dummy projects for testing LocalRun by hand. They reference each other across five "repositories", through
both project and package references, and use awkward versions, so every command and flag has something
to show. All expected results below were observed on a real run.

Everything stays inside this folder: packages are packed into `.feed/` and NuGet caches them in
`.packages/` (see `NuGet.config`), so your own `~/.nuget/packages` is never touched. `NuGet.config` also
clears your user-level sources, keeping only `.feed/` and nuget.org: otherwise `LrSample.*` packages
left in another local feed (such as `~/.localnuget`, after packing without `--local-nuget .feed`) would
win over this workspace's builds.

## The graph

```
workspace/
  core/       LrSample.Primitives      1.0.0        lib
              LrSample.Logging         2.3.1-beta   lib  ─proj→ Primitives, ─pkg→ Humanizer.Core (nuget.org)
  pricing/    LrSample.Pricing.Models  1.4.2.7      lib  ─pkg→  Primitives
              LrSample.Pricing         1.4          lib  ─proj→ Pricing.Models, ─pkg→ Logging
  trading/    LrSample.OrderGateway    3.0.0        svc  ─pkg→  Pricing, Logging          (localhost:5101)
              LrSample.RiskService     0.9.0-rc.1   svc  ─pkg→  Pricing.Models, Primitives (localhost:5102)
  reporting/  LrSample.Reports         1.1.0        lib  ─pkg→  Pricing.Models, ─proj→ tools/Orphan
              LrSample.ReportCli       1.1.0        exe  ─proj→ Reports
              tools/LrSample.Orphan    0.0.1        lib  (in no .sln)
  island/     LrSample.Island.Core     0.1.0-rc.1   lib
              LrSample.Island.App      0.1.0        exe  ─proj→ Island.Core
```

What each part is there to exercise:

| Feature | Where |
|---|---|
| Diamonds, depth = longest path | OrderGateway reaches Primitives through Pricing → Models and through Logging (depth 3) |
| Project vs package references | `proj` inside a repo, `pkg` across repos (floating `*-*`: newest from the feed) |
| Third-party restore during `go` | Logging uses Humanizer.Core from nuget.org |
| Independent trees, packed in parallel | `island/` shares nothing with the rest; so does Orphan without `--include-external` |
| `--include-external` | Orphan is in no solution, so the Reports → Orphan edge is dropped unless asked |
| Version edge cases | `2.3.1-beta` (prerelease), `1.4.2.7` (4 parts), `1.4` (short), `0.1.0-rc.1` (dotted label, sorting above `local` and `dev`) |
| Executables for `up` | OrderGateway, RiskService, ReportCli, Island.App print the version of every LrSample library they loaded |
| Services vs jobs under `up` | OrderGateway and RiskService (`svc`) are long-running HTTP services that stop on Ctrl+C; ReportCli and Island.App are one-shot jobs |

`edge-cases/` holds graphs that are *meant* to misbehave, or to be hard to draw. It sits outside
`workspace/` so it never breaks a normal run.

`lrun build` run from the repository root scans `samples/` too (about 7 s). Its only expected warnings are
the intended ones: MSBuild failing on `LrEdge.BrokenImport`, `LrSample.Orphan` in no solution, the
`LrEdge.Shared` name collision (an error, with `LrEdge.Consumer` kept without it), the `LrEdge.A, LrEdge.B,
LrEdge.C` cycle with `LrEdge.Top` kept without it, and the two sources of `unreachable-source/` (`no-such-feed`
and `lrun-samples.invalid`). Any other warning is a regression.

## Setup

Use the installed `lrun` (`scripts\install-tools.cmd` at the repo root), or `dotnet run --project ..\src\LocalRun --`
in place of `lrun`. Run everything from this `samples/` folder:

```powershell
cd samples
.\reset.cmd        # clean slate: empty feed, no package cache, no build output, no LocalRun files
```

Run `.\reset.cmd` between scenarios. `pack` plans a new iteration number each time, but **running `go`
twice on the same plan** repacks the same versions: NuGet keeps the first copy of a version in
`.packages/` and would silently reuse it.

## Walkthrough

### 1. Build the graph and look at it

```powershell
lrun build --root workspace --local-nuget .feed
lrun plot --open
```

- Warns that `LrSample.Orphan` is referenced by no solution.
- Prints (redirected; on a terminal `Querying your NuGet sources…` shows while it runs):

  ```
  Scanned …\samples\workspace: 11 projects in 5 solutions, 7 libraries and 4 executables
  No package found on your sources: pack starts from the csproj versions
  Services: LrSample.Island.App, LrSample.RiskService, LrSample.OrderGateway, LrSample.ReportCli
  Config: …\samples\.lrun\localrun.config.json
  Next: lrun pack
  ```

  Nothing is found: `.feed/` is still empty and nuget.org has no `LrSample.*`.
- `localrun.config.json` lists the 11 projects; the page shows them in 6 frames (`Core.sln`, `Pricing.sln`,
  `Trading.sln`, `Reporting.sln`, `Island.sln`, and `(no solution)` holding Orphan with no edge), the two islands
  and the diamond, the executables in green and nothing dashed (no dependency outside the config). The header
  reads `11 projects · 6 solutions`, with no group cycle.
- *Collapse all* leaves one node per solution: Core → Pricing → Trading and Reporting (Core → Trading as well,
  through Logging), Island and `(no solution)` apart. Hovering `Pricing.sln` lights Trading and Reporting in
  orange, Core in blue.
- `lrun status` prints the config back, from the files alone (instant, nothing scanned):

  ```
  Config: …\samples\.lrun\localrun.config.json, built <date time> (just now) by lrun <version>
  Root: …\samples\workspace
  Feed: …\samples\.feed
  Built with: no filter
  Repositories at build: ..\.. <branch>@<commit>
  Projects: 11, 7 libraries, 4 executables
  core\Core.sln
    libraries
      LrSample.Primitives      d0  1.0.0
      LrSample.Logging         d1  2.3.1-beta
  island\Island.sln
    ...
  (no solution)
    libraries
      LrSample.Orphan          d0  0.0.1
  Plan: none ('lrun pack --dry-run' writes one)
  ```

  The repository is this one, two levels above the root. After `lrun pack --dry-run --patch`, the last line becomes
  `Plan: …\repack.config.json, written …, 7 packages` (the libraries), then one line per depth (`Depth 1/3:
  LrSample.Island.Core 0.1.0-rc.1 -> 0.1.1-local.1, …`). Rebuilding the config after that adds `[WRN] The plan is older than the config…`
  (`plan-older-than-config`) until `pack` runs again.

### 2. Filters

Rebuild the config with each line and check the `Name`s in `localrun.config.json` (or `lrun plot`):

| Command | Projects kept (without the `LrSample.` prefix) |
|---|---|
| `lrun build --root workspace --local-nuget .feed --users-of LrSample.Pricing.Models` | Pricing.Models, Pricing, Reports, RiskService, OrderGateway, ReportCli |
| `… --deps-of LrSample.OrderGateway` | Primitives, Logging, Pricing.Models, Pricing, OrderGateway |
| `… --users-of LrSample.Logging --deps-of LrSample.OrderGateway` | Logging, Pricing, OrderGateway: the projects between them |
| `… --users-of LrSample.Logging --deps-of LrSample.OrderGateway --union` | Primitives, Logging, Pricing.Models, Pricing, OrderGateway: both cones |
| `… --users-of LrSample.Logging --deps-of LrSample.RiskService` | nothing, with a warning: RiskService doesn't use Logging (`Kept 0 of 11 (…)`) |
| `… --users-of LrSample.Logging --deps-of LrSample.RiskService --union` | Primitives, Logging, Pricing.Models, Pricing, RiskService, OrderGateway |
| `… --union --users-of LrSample.Logging` | rejected, exit code 2: `--union` needs both flags |
| `… --users-of LrSample.Pricing.Models --deps-of LrSample.RiskService` | Pricing.Models, RiskService |
| … same `--with-services` | + Pricing, Reports, OrderGateway, ReportCli (logged as `--with-services added: …`, then `Kept 6 of 11 (--users-of LrSample.Pricing.Models, --deps-of LrSample.RiskService, --with-services)`) |
| `… --users-of LrSample.Primitives --deps-of LrSample.RiskService --with-services` | Primitives, Logging, Pricing.Models, Pricing, Reports, RiskService, OrderGateway, ReportCli: not the island, not Orphan |
| `… --deps-of LrSample.RiskService --with-services` | the same 8 |
| `… --with-services` | rejected, exit code 2: nothing to extend |
| `… --users-of LrSample.Primitives` | everything except Orphan and the island |
| `… --users-of LrSample.Orphan` | Orphan only (the edge from Reports is dropped) |
| `… --include-external --users-of LrSample.Orphan` | Orphan, Reports, ReportCli |
| `… --users-of Nope` | rejected, exit code 2: `Unknown project(s) for '--users-of': Nope` |
| `… --exclude LrSample.Pricing.Models` | all but Pricing.Models (`Excluded LrSample.Pricing.Models`, `Kept 10 of 11 (--exclude LrSample.Pricing.Models)`), with a `[WRN]` naming Pricing, Reports, RiskService as kept without it and ending `To leave out the whole branch: --exclude LrSample.Pricing.Models LrSample.OrderGateway LrSample.Pricing LrSample.ReportCli LrSample.Reports LrSample.RiskService`; with `--strict`, exit code 5. `lrun status` then shows `Built with: --exclude LrSample.Pricing.Models` and `Left out (excluded): LrSample.Pricing.Models; kept without it: …` |
| `… --exclude` and that branch | Primitives, Logging, Island.Core, Island.App, Orphan (`Kept 5 of 11`), no warning; exit code 0 with `--strict` |
| `… --exclude Nope` | rejected, exit code 2: `Unknown project(s) for '--exclude': Nope` |
| `… --retain-depends-on LrSample.Logging` | rejected, exit code 2 (old flag name) |

`lrun list` takes the same filters and prints what `build` would keep, writing nothing (`.lrun/` stays as it was):

```
> lrun list --root workspace --users-of LrSample.Pricing.Models
[WRN] Did not find any solution referencing project …\LrSample.Orphan.csproj
Scanned …\samples\workspace: 11 projects in 5 solutions, 7 libraries and 4 executables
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

Every line of the table gives the same projects with `list` in place of `build` (without `--local-nuget`, which `list`
rejects), and the same exit codes.

`lrun plot` after the first line: the six kept projects are filled (RiskService, OrderGateway and
ReportCli green, the libraries blue), and Primitives and Logging, which they use but the filter left
out, have a grey dashed outline with dashed edges and no version.

### 3. Version planning (nothing is built)

Rebuild the full config (step 1), then run each command below with `--dry-run` and compare the versions in
`repack.config.json`. Only the 7 libraries are planned: the executables are left out, as `up` builds them from
source. The first lines printed sum them up: the change 5 projects share, and the two whose prerelease label is
replaced, e.g. for `lrun pack --dry-run --patch`:

```
Versions: patch bump, release -> local.1, 5 projects; 2 other(s):
  LrSample.Island.Core: 0.1.0-rc.1 -> 0.1.1-local.1
  LrSample.Logging: 2.3.1-beta -> 2.3.2-local.1
Plan: …\samples\.lrun\repack.config.json
> Depth 1/3: LrSample.Island.Core, LrSample.Orphan, LrSample.Primitives
> Depth 2/3: LrSample.Logging, LrSample.Pricing.Models
> Depth 3/3: LrSample.Pricing, LrSample.Reports
Dry run, nothing packed. Next: lrun go (after editing the plan, if needed)
```

Every version ends in `.1`: nothing is packed yet.

| Command (with `--dry-run`) | Logging `2.3.1-beta` | Pricing.Models `1.4.2.7` | Pricing `1.4` | Island.Core `0.1.0-rc.1` |
|---|---|---|---|---|
| `lrun pack` | 2.3.1-local.1 | 1.4.2.7-local.1 | 1.4.0-local.1 | 0.1.0-local.1 |
| `lrun pack --patch` | 2.3.2-local.1 | 1.4.3-local.1 | 1.4.1-local.1 | 0.1.1-local.1 |
| `lrun pack --suffix dev` | 2.3.1-dev.1 | 1.4.2.7-dev.1 | 1.4.0-dev.1 | 0.1.0-dev.1 |
| `lrun pack --patch --suffix dev` | 2.3.2-dev.1 | 1.4.3-dev.1 | 1.4.1-dev.1 | 0.1.1-dev.1 |
| `lrun pack --minor` | 2.4.0-local.1 | 1.5.0-local.1 | 1.5.0-local.1 | 0.2.0-local.1 |
| `lrun pack --alpha` | 2.3.2-alpha.1 | 1.4.3-alpha.1 | 1.4.1-alpha.1 | 0.1.1-alpha.1 |
| `lrun pack --major --suffix rc.1` | 3.0.0-rc.1.1 | 2.0.0-rc.1.1 | 2.0.0-rc.1.1 | 1.0.0-rc.1.1 |
| `lrun pack --suffix -dev` | rejected, exit code 2 | | | |
| `lrun pack --next --suffix dev` | 2.3.1-dev.1 | 1.4.3-dev.1 | 1.4.1-dev.1 | 0.1.1-dev.1 |
| `lrun pack --remote` | rejected, exit code 2: `'--remote' is gone: 'lrun build' now records the latest versions…` | | | |
| `lrun pack --go` | rejected, exit code 2: `'--go' was removed in 0.4.0: 'lrun pack' now packs…` | | | |

`lrun pack` and `lrun pack --suffix dev` also print `[WRN] The planned version sorts below the latest for 1 project(s)
(0.1.0-rc.1 -> 0.1.0-local.1): …` (`planned-below-base`, with `dev.1` for the second): `local` and `dev` sort below
Island.Core's `rc`, while Logging's `beta` sorts below both. `--next` patch-bumps Island.Core instead, so it doesn't warn.

`repack.config.json` has 3 trees (main graph, island, Orphan alone) and these depths:
0 Island.Core, Orphan, Primitives · 1 Logging, Pricing.Models · 2 Pricing, Reports.
The dry run prints them as above, the three trees together.

### 4. Pack and run

```powershell
.\reset.cmd
lrun build --root workspace --local-nuget .feed
lrun pack --patch --suffix dev
lrun up
```

- `pack` prints the versions and the plan's path as in step 3, then a line per depth before packing it, and
  `ok Packed 7 projects in 10 s` (`✓` on a terminal). Nothing else: the samples build without warnings. 7 packages
  are in `.feed/`, one per library: no executable.
- `lrun verify` then prints `ok 7 of 7 packages up to date in …\samples\.feed` and exits 0 (before `pack`, or with
  `build … --verify`: a `no package in the local feed` warning per library, `0 of 7`, then `FAILED`, exit code 6; the
  config is written all the same). Save a file of `workspace/pricing/LrSample.Pricing` (or
  `(Get-Item workspace\pricing\LrSample.Pricing\Pricer.cs).LastWriteTime = Get-Date`) and `verify` again:
  `[WRN] LrSample.Pricing: stale, Pricer.cs changed at …, after 1.4.1-dev.1 was packed at …`, `6 of 7`, exit code 6.
- Each package declares the *planned* version of what it references, e.g.
  `LrSample.Pricing.1.4.1-dev.1` depends on `Pricing.Models 1.4.3-dev.1` and `Logging 2.3.2-dev.1`.
- `up` builds the 4 executables one by one, then starts them side by side. Island.App and ReportCli
  print their result and exit with code 0. The two services keep running, each line prefixed:

  ```
  [LrSample.OrderGateway] LrSample.OrderGateway 3.0.0 started
  [LrSample.OrderGateway]   uses LrSample.Pricing 1.4.1-dev.1
  [LrSample.OrderGateway]   uses LrSample.Pricing.Models 1.4.3-dev.1
  [LrSample.OrderGateway]   uses LrSample.Logging 2.3.2-dev.1
  [LrSample.OrderGateway]   uses LrSample.Primitives 1.0.1-dev.1
  [LrSample.OrderGateway] OrderGateway listening on http://localhost:5101/ (try http://localhost:5101/health)
  [LrSample.RiskService ] RiskService listening on http://localhost:5102/ (try http://localhost:5102/health)
  [LrSample.RiskService ] RiskService alive, 0 request(s) served
  ```

  ReportCli shows `Reports 1.1.0`: it uses Reports through a project reference, so it builds it from source.
  Right after `ok 4 processes started. Press Ctrl+C (or run 'lrun down') to stop them all, again to kill them.`, a `Logs: …\samples\.lrun\logs` line:
  each executable's output is also in `.lrun/logs/<name>.log`, without the prefix (e.g. `LrSample.OrderGateway.log`
  starts with `LrSample.OrderGateway 3.0.0 started`, and ends with `OrderGateway stopped` after Ctrl+C).
- `lrun up --json` prints only JSON on stdout, one line each: `building` ×4, `started` ×4 (pid and log file),
  `running` (`count` 4), `exited` as the jobs finish (`status` `exited`), then after Ctrl+C `stopping`, `exited` for
  the services (`status` `stopped`), and the result line, `exitCode` 0. The `[…]` lines go to stderr.
- While they run, from another terminal:

  ```powershell
  curl.exe http://localhost:5101/        # EURUSD mid 100.0, pricer up 1 hour
  curl.exe http://localhost:5102/        # exposure 100,000,000
  curl.exe http://localhost:5101/health  # ok
  ```

- **Ctrl+C** in the `lrun up` terminal stops both: `■ Stopping all processes`, each service
  prints `… stopped` and exits with code 0, and `up` exits with code 0. No `LrSample.*` process is
  left in Task Manager.
- **From another terminal** (or with `up` started in the background), in `samples/`:
  - `lrun status` ends with `Running: lrun up, pid …, started … (just now): LrSample.Island.App (exited, code 0),
    LrSample.RiskService (pid …), LrSample.OrderGateway (pid …), LrSample.ReportCli (exited, code 0)`: the two services
    with the pid of their `dotnet run`, the two jobs with their exit code;
  - a second `lrun up` fails at once: `FAILED up failed: lrun up is already running for this config (pid …, started …):
    run 'lrun down' to stop it first.`, exit code 1 (`up-running` with `--json`);
  - `lrun down` prints `> Stopping lrun up (pid …)` then `ok Stopped lrun up (pid …)`, exit code 0, while the `up`
    terminal shows the same stop as Ctrl+C: `Stopping all processes`, `RiskService stopped`, `OrderGateway stopped`,
    both exiting with code 0, and `up` exits with code 0. `.lrun/up.json` is gone; `lrun down` again prints
    `No lrun up running for …\samples\.lrun\localrun.config.json: nothing to stop.`, exit code 0.
- **Killing `lrun` from outside**: while they run, `taskkill /F /IM lrun.exe` from another terminal.
  The services go with it (no `LrSample.*` process left, ports free), without printing `… stopped`:
  Windows ends them through the job object. `.lrun/up.json` stays, and `lrun status` ignores it (no `Running:` line);
  `lrun down` prints `Deleted …\samples\.lrun\up.json, left by an lrun up that was killed.`, then `nothing to stop`,
  exit code 0, and the file is gone.

Variations worth trying:

- `pack --dry-run`, edit `repack.config.json` (change a `ToVersion`, delete a project), then `lrun go`.
- **A warning, then an error**: after a reset, add a file `TmpWarn.cs` holding
  `namespace X; public class W { public void M() { int unused; } }` to `workspace/core/LrSample.Primitives`, then
  `lrun pack`. Depth 1 prints the `warning CS0168` line once (`[WRN] …`, yellow on a terminal) and the pack succeeds.
  Add `TmpErr.cs` holding `namespace X; public class E { public void M() { int x = "s"; } }` and run `lrun go`: the
  warning, the `error CS0029` line, then `FAILED go failed: dotnet failed on LrSample.Primitives (pack); skipped, as they
  depend on it: LrSample.Logging, LrSample.Pricing.Models, LrSample.Pricing, LrSample.Reports.` and on the next line
  `HINT To pack the others: add '--exclude LrSample.Primitives' to your 'lrun build', then run 'lrun pack' again.`
  (`»` on a terminal), exit code 4 (a `dotnet` command failed). Island.Core and Orphan, which don't use Primitives, are packed all the same; depths 2 and 3 print no line,
  having nothing left to run. With `--json`, the four skipped ones have `"skippedFor": ["LrSample.Primitives"]`. Delete
  both files afterwards.
- After a reset, `lrun pack --patch --suffix dev --clean` runs `dotnet clean` first (nothing more is printed).
- **A Debug chain over a Release platform**: after a reset, `lrun build --root workspace --local-nuget .feed` and
  `lrun pack` (Release, `local.1`); then `lrun build --root workspace --local-nuget .feed --users-of LrSample.Primitives
  --deps-of LrSample.OrderGateway` and `lrun pack --configuration Debug` end with `ok Packed 4 projects (Debug) in …`.
  The plan holds `"Configuration": "Debug"`, `lrun status` ends its `Plan:` line with `, Debug build`, and the
  `lib/net8.0/LrSample.Logging.dll` of `LrSample.Logging.2.3.1-local.2.nupkg` is the one in `obj\Debug\net8.0`. A full
  `lrun build` then `lrun verify`: `7 of 7 packages up to date`, exit code 0 (the configuration doesn't count).
- **A service failing at startup**: occupy RiskService's port from another PowerShell window first:

  ```powershell
  $l = [System.Net.HttpListener]::new(); $l.Prefixes.Add('http://localhost:5102/'); $l.Start()   # $l.Stop() to free it
  ```

  Then `lrun up`: RiskService logs `cannot listen on http://localhost:5102/ … (port already in use?)`
  and exits with code 1, followed by `HINT To debug LrSample.RiskService, run it from your IDE, and the others with:
  lrun up --exclude LrSample.RiskService`, while the others keep running. After Ctrl+C (or `lrun down`), `up` fails with
  `FAILED up failed: LrSample.RiskService (exit code 1) failed.`, then `HINT To debug, run it from your IDE, and the
  others with: lrun up --exclude LrSample.RiskService` (exit code 1). Running `lrun up` twice doesn't show this:
  the second one is refused (`up-running`) before it builds anything.
- **A service that doesn't build**: after step 4, add `TmpErr.cs` holding
  `namespace X; public class E { public void M() { int x = "s"; } }` to `workspace/trading/LrSample.RiskService`, then
  `lrun up`: the `error CS0029` line, the other executables still built, then `FAILED up failed: dotnet build failed on
  LrSample.RiskService: nothing was started.`, then `HINT To start the others: lrun up --exclude LrSample.RiskService`,
  exit code 4.
  `lrun up --exclude LrSample.ReportCli` suggests `lrun up --exclude LrSample.ReportCli LrSample.RiskService`. Delete
  the file afterwards.
- **Another port**: `$env:LRSAMPLE_ORDERGATEWAY_PORT = 6101` (or `LRSAMPLE_RISKSERVICE_PORT`) before `lrun up`.
- **Debugging one service**: `lrun up --exclude LrSample.RiskService` logs `Not running
  LrSample.RiskService (excluded)` and starts the 3 others; then run RiskService from your
  IDE (`:5102` stays free for it). `--exclude LrSample.Pricing` is rejected (exit code 2): it's a library.
- **Graphs**: each `lrun plot` (or `lrun build … --plot`) writes a new `.lrun/plots/dependencies-<date-time>.html` and prints
  its path (`Plot: …`). `build --plot` opens it in the browser from a terminal; piped (`lrun build … --plot | more`), it
  doesn't.

### 5. Iterate, then continue from the latest versions

Right after step 4 (no reset), pack again with the same command:

```powershell
lrun pack --patch --suffix dev
```

- Prints `Versions: patch bump, release -> dev.2, 5 projects; 2 other(s):` (`LrSample.Island.Core: 0.1.0-rc.1 ->
  0.1.1-dev.2`, `LrSample.Logging: 2.3.1-beta -> 2.3.2-dev.2`): iteration 2, since `.1` is in the feed. `.feed/` now
  holds 14 packages, both iterations.
- Reports' `.2` package depends on `Pricing.Models 1.4.3-dev.2` (and Pricing.Models' on `Primitives 1.0.1-dev.2`):
  `go` restores with `--force`, so their `*-*` references are re-resolved rather than kept from the first run.

Then rebuild, as on another day, and continue the line:

```powershell
lrun build --root workspace --local-nuget .feed --plot
lrun pack --next --suffix dev
lrun pack --patch --suffix dev
lrun build --root workspace --local-nuget .feed --csproj
lrun pack --next --suffix dev
```

- `build` finds your packages in `.feed/` (a source in `NuGet.config`): `Latest versions found for all 7 packages`,
  recorded as `LatestVersion` in the config (none for the executables) (`1.0.1-dev.2` for Primitives, `2.3.2-dev.2` for Logging; with
  `--log-level Debug`, a line per project). From a terminal the plot opens, and shows `latest 1.0.1-dev.2`
  under Primitives' `1.0.0`.
- `pack --next --suffix dev` continues the line: `Versions: dev.2 -> dev.3, 7 projects` (Primitives `1.0.1-dev.3`,
  Logging `2.3.2-dev.3`).
- `pack --patch --suffix dev` now bumps past it: `Versions: patch bump, dev.2 -> dev.1, 7 projects` (Primitives
  `1.0.2-dev.1`), iteration 1 since `1.0.2-dev` was never packed.
- With `--csproj`, `build` prints no `Latest versions` line and records no `LatestVersion`: `pack --next --suffix dev`
  starts from the csproj versions, `Versions: patch bump, release -> dev.3, 5 projects` (Primitives `1.0.1-dev.3`,
  still iteration 3, shared with what `.feed/` holds), `LrSample.Island.Core: 0.1.0-rc.1 -> 0.1.1-dev.3` and
  `LrSample.Logging: 2.3.1-beta -> 2.3.1-dev.3`.

### 6. Edge cases

```powershell
lrun build --root edge-cases/cycle --config edge.json
lrun build --root edge-cases/name-collision --config edge.json
lrun build --root edge-cases/slnx-only --config edge.json
lrun build --root edge-cases/non-planar --config edge.json --plot
```

The cases below show one diagnostic code each (README "Diagnostic codes" at the repository root), and what `--strict`
does with it. Give them `--local-nuget .feed` when they pack, and delete `edge.json` and `edge-plan.json` afterwards:

```powershell
lrun build --root edge-cases/msbuild-props --config edge.json [--csproj] --strict
lrun build --root edge-cases/broken-import --config edge.json --local-nuget .feed --strict
lrun pack --config edge.json --repack-config edge-plan.json              # after building broken-import
lrun build --root edge-cases/package-version --config edge.json --strict
lrun pack --config edge.json --repack-config edge-plan.json --dry-run --strict
lrun build --root edge-cases/unreachable-source --config edge.json --strict
lrun build --root edge-cases/empty --config edge.json --local-nuget .feed --strict
lrun pack --config edge.json --repack-config edge-plan.json --strict     # after building empty
lrun build --root edge-cases/not-packable --config edge.json --local-nuget .feed [--csproj]
lrun pack --config edge.json --repack-config edge-plan.json [--dry-run] --strict
lrun verify --config edge.json --repack-config edge-plan.json            # after packing not-packable with --csproj
lrun build --root edge-cases/dotnet-tool --config edge.json --local-nuget .feed --strict
lrun pack --config edge.json --repack-config edge-plan.json --strict
lrun up --config edge.json [--only LrEdge.Tool]
```

| Case | What happens |
|---|---|
| `cycle/`: A → B → C → A, with A → Base and Top → A | Succeeds with two warnings: `Dependency cycle left out of the config: LrEdge.A, LrEdge.B, LrEdge.C`, then `LrEdge.Top` kept without its dependency on it. The config holds Base and Top. With `--strict`: the same, then `FAILED --strict: the result is incomplete or may be wrong: cycle-removed, kept-without-dependency.`, exit code 5 |
| `name-collision/`: two `LrEdge.Shared` | Succeeds (exit 0) with `[ERR] Several projects are named LrEdge.Shared, all left out of the config: repo-one\…, repo-two\…` and a warning that `LrEdge.Consumer` is kept without its dependency on it. The config holds Consumer only. Adding `--users-of LrEdge.Shared` fails with `Ambiguous project(s)`, exit code 2. With `--strict`: the config is written, then `FAILED --strict: … name-collision, kept-without-dependency.`, exit code 5 |
| `slnx-only/`: `LrEdge.Modern`, listed in `Modern.slnx` | Succeeds with no warning: `.slnx` solutions (the .NET 10 SDK default) are read like `.sln` ones. A `Did not find any solution referencing …LrEdge.Modern` warning means `.slnx` support regressed |
| `msbuild-props/`: `LrEdge.Props`, whose `Version` and `PackageId` are `$(…)` set by the folder's `Directory.Build.props` | Succeeds with no warning, even with `--strict`: `build` asks MSBuild, and the config holds `Acme.LrEdge.Props` 2.1.0. With `--csproj`, two warnings (`unevaluated-version`: `Version $(LrEdgeVersion) of …LrEdge.Props.csproj needs MSBuild to evaluate it, 1.0.0 used instead`, and `unevaluated-package-id`: the project name is used), and `--strict` ends with `FAILED --strict: the result is incomplete or may be wrong: unevaluated-version, unevaluated-package-id.`, exit code 5 |
| `broken-import/`: `LrEdge.BrokenImport` imports a file that doesn't exist | `evaluation-failed`: `MSBuild could not evaluate …LrEdge.BrokenImport.csproj, its csproj is read as is (version and package id may be wrong)`; with `--strict`, exit code 5. The config holds it at 1.2.0, read from the XML. `pack` then fails at its depth with the `error MSB4019: The imported project "…missing.props" was not found` line and `FAILED pack failed: dotnet failed on LrEdge.BrokenImport (pack).`, exit code 4 (a `dotnet` command failed), with no hint: excluding it would leave nothing to pack |
| `package-version/`: `LrEdge.Pinned` sets `<PackageVersion>3.0.0</PackageVersion>` | `build` succeeds with no warning. `pack --dry-run` plans `1.0.0 -> 1.0.0-local.1` but warns `package-version-override`: `LrEdge.Pinned sets <PackageVersion> in its csproj, which overrides the planned version: go will pack it under the csproj's`; with `--strict`, the plan is written, then exit code 5 |
| `unreachable-source/`: its `NuGet.config` adds a source on a `.invalid` host, and a local folder that doesn't exist | Two `source-query-failed` warnings, after about 6 s of NuGet retries: `Failed to query source '…\unreachable-source\no-such-feed': the folder doesn't exist.` and `Failed to query source 'http://lrun-samples.invalid/v3/index.json': Unable to load the service index …`; with `--strict`, `source-query-failed (2)`, exit code 5. `--csproj` skips the queries, and so the warnings |
| `empty/`: no project | `build` warns `empty-selection`: `No project found under …\empty: the config holds none`. `pack` warns `Nothing to pack: the config holds no library producing a package.` and prints `ok Packed 0 projects`. Both exit 0, with `--strict` too: nothing to do is a valid outcome |
| `not-packable/`: `LrEdge.Packed`, and `LrEdge.Helpers` whose folder's `Directory.Build.props` sets `IsPackable` false | `build` succeeds with no warning: it asks MSBuild about Helpers. `pack --dry-run` prints `Left out 1 library producing no package (IsPackable false, tests): LrEdge.Helpers` and plans Packed alone; `status` lists `LrEdge.Helpers  d0  1.0.0  (no package)`. With `build --csproj`, Helpers is planned too, and `pack` (with `--strict`) prints `[WRN] LrEdge.Helpers produced no package: it is not packable (IsPackable false where lrun can't read it?). Set <IsPackable>false</IsPackable> in its csproj to leave it out of the plan`, then `ok Packed 1 project in … (1 produced no package)` and `Plan updated with what was packed: …`, exit code 0 (`not-packed` is not strict). The plan holds `"NotPacked": true` for Helpers, and `verify` prints `ok 1 of 1 package up to date`, exit code 0; pointed at no plan (`--repack-config nope.json`), it reports Helpers missing, exit code 6 |
| `dotnet-tool/`: `LrEdge.Tool`, an executable with `PackAsTool` true, and `LrEdge.ToolApp`, a plain one, both using the library `LrEdge.ToolLib` | `build` succeeds with no warning, prints `Services: LrEdge.ToolApp` then `Tools (packed by pack, not run by up): LrEdge.Tool`; `list` shows Tool's type as `tool`. `pack` plans `release -> local.1, 2 projects` (ToolLib at depth 1, Tool at depth 2, not ToolApp), ends `ok Packed 2 projects in …`, then `HINT To try LrEdge.Tool 1.0.0-local.1: 'dotnet tool uninstall -g LrEdge.Tool' if installed, then 'dotnet tool install -g LrEdge.Tool --version 1.0.0-local.1 --add-source …\samples\.feed' (or a tool manifest instead of -g).`, exit code 0. `status` groups Tool under `tools`; `verify` prints `ok 2 of 2 packages up to date`. `up` prints `Not running LrEdge.Tool (dotnet tools: name one in --only to run it)` and runs ToolApp alone (`Hello, app`); `up --only LrEdge.Tool` runs the tool (`Hello, tool`). Installing it as the hint says (with `--tool-path <dir>` instead of `-g`, to leave your tools alone) gives a `lredge-tool` printing `Hello, …` |
| `non-planar/`: the two smallest graphs that can't be drawn without crossings, as dependency graphs. `k33/`: K₃,₃, every `LrEdge.Desk.*` (X, Y, Z, in `Desks.slnx`) uses every `LrEdge.Feed.*` (A, B, C, in `Feeds.slnx`). `k5/`: K₅, each `LrEdge.K<i>` uses every `K<j>` with j < i, odd ones in `Odd.slnx` and even ones in `Even.slnx` (project references within a solution, package references across) | Succeeds with no warning, 11 projects. The page reads `11 projects · 4 solutions · ⚠ 1 group cycle`: no project cycle, but Odd and Even use each other (K1 → K2 → K3), so their frames and the edges between them are red. Hovering K3 lights K4, K5 in orange and K1, K2 in blue. *Collapse all* leaves Feeds → Desks (`×9`) and Odd ⇄ Even (3 edges each way). With the default bands, Odd and Even are adjacent bands and the K edges zigzag between them, all pointing right; collapsed, Odd → Even points right and Even → Odd loops back on the left. With *Layout: free*, the layout has to route around the cycle and some K edges loop back around the frames; `lrun build --root edge-cases --plot` then shows the K₅ part on its own, the other edge cases packed beside it, never inside its loops |

### 7. Packing past a failure: the whole folder

`edge-cases/` holds projects that can't pack on purpose. Building everything under `samples/` meets them, and shows how
`pack` gets past them:

```powershell
.\reset.cmd
lrun build --root . --local-nuget .feed
lrun pack
```

- `build` prints the intended warnings of the edge cases (see [The graph](#the-graph)), keeps 35 of 38 projects
  (`Scanned …\samples: 38 projects in 18 solutions, 32 libraries and 6 executables`), lists `Services: LrEdge.ToolApp,
  LrSample.Island.App, LrSample.RiskService, LrSample.OrderGateway, LrSample.ReportCli` and `Tools (packed by pack, not
  run by up): LrEdge.Tool`, and exits 0.
- `pack` plans 29 projects over 5 depths (28 libraries and the tool `LrEdge.Tool`, at depth 2). At depth 1, three fail, each printing its error line: `LrEdge.Offline`
  (restore, `error NU1302` on the `http://` source; older SDKs fail on the unreachable source instead), `LrEdge.Top`
  (restore, `error MSB4006: There is a circular dependency…`: it still references the cycle left out of the config) and
  `LrEdge.BrokenImport` (pack, `error MSB4019`). `pack` doesn't stop there: depths 2 to 5 run (`LrEdge.Pinned` warns
  `packed-version-differs`, as in step 6), nothing depending on the three. It ends with:

  ```
  FAILED pack failed: dotnet failed on LrEdge.BrokenImport (pack), LrEdge.Offline (restore), LrEdge.Top (restore).
  HINT To pack the others: add '--exclude LrEdge.BrokenImport LrEdge.Offline LrEdge.Top' to your 'lrun build', then run 'lrun pack' again.
  ```

  exit code 4. The hint names the option, not the `build` command: the plan doesn't record how the config was made.
  `LrEdge.Tool` was packed, but its install hint waits for a run that succeeds.
- Following it:

  ```powershell
  lrun build --root . --local-nuget .feed --exclude LrEdge.BrokenImport LrEdge.Offline LrEdge.Top
  lrun pack
  ```

  `build` prints `Excluded LrEdge.BrokenImport, LrEdge.Offline, LrEdge.Top` and `Kept 32 of 38 (--exclude …)`, with no
  `kept-without-dependency` warning for them (nothing uses them), and finds the packages of the first run (`Latest
  versions found for all 26 packages`, the tool among them). `pack` plans iteration 2 (`Versions: local.1 -> local.2, 25
  projects; 1 other(s)`, `LrEdge.Pinned` from its 3.0.0) and ends `ok Packed 26 projects in …`, then `HINT To try
  LrEdge.Tool 1.0.0-local.2: …`, exit code 0.

## Changing the samples

- Versions, `OutputType` and references go in each `.csproj` (LocalRun reads the XML). Shared settings go in
  `Directory.Build.props`.
- `.sln` and `.slnx` both work. With the .NET 10 SDK, `dotnet sln add` adds referenced projects too:
  pass `--include-references false` (otherwise Orphan, for example, would land in `Reporting.sln`).
- `samples/` sits outside `src/`, so nothing here is part of the LocalRun build or solution. Its own
  `Directory.Build.props` / `NuGet.config` apply only to the projects below it.
