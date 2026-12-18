# Hardened

Invariants and traps for anyone editing this repository. `README.md` covers what the framework is
and how an application consumes it; this file does not repeat that.

## Layout

`Hardened.slnx` at the repository root holds every project, and that is what CI builds.
`filters/framework.slnf` is what an editor opens. A cloud gets a filter of its own when it has
projects to filter.

The one exception is `Hardened.Simulators.slnx`: the test projects that run a fixture inside a
cloud's host image against its emulator live there and nowhere else, one folder per cloud. CI
restores, builds and tests it as its own step after the coverage run. It is a second solution
rather than a trait. On VSTest, `dotnet test --filter` filtered nothing with xunit.v3, so a trait
filter ran every test in both steps. On Microsoft.Testing.Platform it filters, but a test project the
filter leaves empty exits 8 and fails the run; the note in `Hardened.Simulators.slnx` has the rest.

The repository root holds the two solutions, `AGENTS.md`, `LICENSE`, `README.md`, and the two files
a tool will only read from the directory it is invoked in: `global.json` and `nuget.config`. Every
other build input lives below it. `src/Directory.Build.props` and `src/Directory.Packages.props`
are found by walking up from each project, so they sit beside the projects they apply to; the
`src/Clouds/*/Directory.Build.props` files import them with `GetPathOfFileAbove`. `build/` holds
`coverage.config`, `coverage-baseline.json`, `allocation-baseline.json` and `spectral.yaml`,
each named on the command line by the workflow or gate script that reads it.

**What a project gets without asking.** `src/Directory.Build.props` sets `ImplicitUsings`,
`Nullable` and `IsPackable=false` for every project, strong-names it with `src/Hardened.snk`, and
gives each project named `.Tests`
VerificationGlue; a test project on NUnit sets `HardenedTestRunner` to `NUnit`, and one on xUnit
sets it to `xUnit`. Every project named
`.Tests` or `.NUnitTests` is made an executable test project with the code coverage extension. A project names
`$(HardenedTargetFramework)` rather than a framework, and a project that only hosts tests names
`$(HardenedTestTargetFramework)`. A generator imports
`src/SourceGenerators/SourceGenerator.props` after `CSharpAuthor.props`, and an MSBuild task imports
`src/SourceGenerators/BuildTask.props`. A project file states only what is its own.

| Path | Contents |
|---|---|
| `src/Shared` | Module entry points, configuration, environment, metrics, the test framework |
| `src/Requests` | The execution pipeline and its abstractions |
| `src/Web` | Routing, the Kestrel and ASP.NET Core hosts, static content, the web test client |
| `src/Templates` | The `dotnet new` templates, and RazorBlade view rendering |
| `src/Clients` | The Kiota and Refit test clients |
| `src/SourceGenerators` | Every generator and build task, and the shared library they build on |
| `src/IntegrationTests` | Working applications driven through the real pipeline |
| `src/PublicApi` | The approved public surface of every shipped assembly |
| `src/Benchmarks` | The figures in the Kestrel host's README |
| `docs` | The published site, and the maintainer notes under `design/` |

`Hardened.Docs` was a repository of its own until 2026-09-06 and is now `docs/`. `Hardened.Amz` was
imported and then removed: the AWS *line* is being replaced by new `Hardened.Aws` projects rather
than renamed, so the hosts, their generators and their testing packages earn no place here. It stays
on nuget.org at `0.22.0-rc1000`, restorable and no longer moving, and its history is in this
repository's — `git log` and `git blame` answer for it under `src/Clouds/Aws` at any commit before
it was removed.

`Hardened.Aws.DynamoDbClient` and `Hardened.Aws.DynamoDbClient.Testing` are the exception, restored
from that history rather than rewritten. They are the one part of the Amz line that was not a host:
a client provider and a Testcontainers attribute, binding `Hardened.Shared.Runtime` and
`Hardened.Shared.Testing` and nothing on the host seam. Nothing about them was made wrong by the
rebuild, so replacing them would have been retyping. A further Amz package earns the same treatment
only on the same test — that it touches no host.

## Commands

```bash
dotnet build Hardened.slnx
dotnet test  Hardened.slnx

dotnet build filters/framework.slnf   # for daily work
```

Before opening a pull request, build the way CI does:

```bash
dotnet build Hardened.slnx --configuration Release -p:ContinuousIntegrationBuild=true
```

`ContinuousIntegrationBuild` sets `TreatWarningsAsErrors` (`src/Directory.Build.props`). Local
builds deliberately do not, so a build that is green locally can still fail CI on a warning.

**Check the exit code, not the tail of the output.** A restore that resolves an assembly two ways
prints MSB3277 conflict lines by the hundred, which fills a `head -N` window and hides the real
error above it. Capture to a file and test `$?`.

## Formatting

CSharpier owns every brace and line break in the repository. It reprints from the syntax tree
rather than tidying what you wrote, so there is nothing to argue about and no local style to
learn. Braces are Allman, which is the C# convention and the only style CSharpier emits.

```bash
dotnet tool restore                 # once per clone
dotnet csharpier format .           # fix
dotnet csharpier check .            # what CI runs
```

The version is pinned in `.config/dotnet-tools.json`. Two versions can disagree about the same
file, so a floating install would make CI fail on a file the author had already formatted.

Install the pre-commit hook once per clone:

```bash
git config core.hooksPath .githooks
```

The hook checks and refuses rather than formatting in place, because formatting staged files and
re-adding them also stages the unstaged hunks of a partially staged file. `--no-verify` skips it,
which is why CI checks as well.

The `dotnet new` template sources are formatted too, and that is the point of the exercise. A
scaffolded project lands in someone else's repository under their team's cleanup profile, and
Allman is what their IDE leaves alone.

`.csharpierignore` lists what is left alone, and each entry says why. Two are worth knowing:

- **Recorded generator output** under the `Fixtures` directories. The golden tests compare it byte
  for byte against what the generators emit, so a formatter passing over it fails
  `RouteTable_OutputIsByteIdentical`. Rewrite those files with `HARDENED_RECORD_FIXTURES=1`.
- **Three files CSharpier cannot parse**, formatted by hand and kept that way by review. Two use
  the `union` keyword, which the Roslyn CSharpier 1.3.0 ships does not know.
  `TodoStoreMockTests.cs` opens and closes braces in different `#if` arms, so it only balances
  once `dotnet new` has picked a mocking library and a client. **If you edit one of these, match
  the surrounding style yourself. Nothing checks them.**

CSharpier 1.3.0 also formats `.csproj` and `.props`. That is turned off. A project file is read as
build configuration, and reformatting one buries a single changed pin in a whole-file diff. It is
also how the templates keep their `<!--#if (unionMode) -->` conditionals, which the template engine
reads positionally and a formatter would re-indent.

Blame skips the reformat commit through `.git-blame-ignore-revs`:

```bash
git config blame.ignoreRevsFile .git-blame-ignore-revs
```

## Three .NETs, and each is load-bearing

`global.json` pins the build to a .NET 11 preview, which is the compiler that can read a C# 15
`union`. Install it, the .NET 10 runtime and the .NET 8 runtime.

**Shipped assemblies target `net8.0`; tests run on `net10.0`.** `src/Directory.Build.props` holds
both: `HardenedTargetFramework` is `net8.0` and is what every package, application under test,
fixture and benchmark names, because that is what a consumer is promised.
`HardenedTestTargetFramework` is `net10.0` and is what every project that only hosts tests names:
the `.Tests` and `.NUnitTests` projects, the projects in `Hardened.Simulators.slnx`, and the two
unpacked `Testing.Containers` libraries only they reference. The tests moved when
VerificationGlue, which replaced xUnit here, targeted `net10.0` alone. It targets `net8.0` as
well from 1.0.0-preview.1. The Union suite is the
exception to both: its SUT and its tests are `net11.0` for the keyword.

A test assembly is framework-dependent on `Microsoft.NETCore.App` 10.0.0 with no `rollForward`,
and the default policy does not cross a major version, so a machine with only the .NET 11 SDK
compiles everything and then starts no test host. The 8.0 runtime is still needed beside it:
`SignalTests` starts the net8.0 Kestrel SUT as a process of its own. A test that finds a fixture's
build output by path has to name the fixture's framework rather than its own; `ApplicationOutput`
and `SignalTests` read it from `Hardened.ApplicationTargetFramework` assembly metadata.

A test project restores DependencyModules' `net10.0` assets, which require `Microsoft.Extensions`
10.0, while the shipped projects it references pin 8.0.x. `src/Directory.Packages.props` gives the
test framework its own versions of those packages and `src/Directory.Build.props` references them
from every test project, or the restore is NU1605.

The preview is named exactly rather than as `11.0.x`. Keep it that way — a floating preview moves
the SDK underneath a session. `rollForward` is `disable` for the same reason. `latestPatch` accepts
an installed 11.0.100 as a later patch of the preview, and the ubuntu-26.04 runner image has one.

The preview bundles the 8.0.29 Native AOT packs, and GHSA-p3jp-9v83-76w9 covers that ILCompiler, so
`src/Directory.Build.targets` moves a net8.0 `PublishAot` project to 8.0.34. Remove that override
when the pin moves to an SDK that bundles 8.0.33 or later.

## The test runner

`global.json` sets `"test": { "runner": "Microsoft.Testing.Platform" }`, so `dotnet test` runs every
test project as a Microsoft.Testing.Platform (MTP) application. VerificationGlue is an MTP
executable, and this mode is what lets it run beside the xUnit and NUnit projects under one
`dotnet test`. The mode comes from the `global.json` the current directory resolves to, so
`dotnet test` run from outside the repository falls back to VSTest, which refuses these projects.

**One VSTest project fails the whole run.** `dotnet test` refuses to start and names the project.
`Microsoft.NET.Test.Sdk`, `xunit.runner.visualstudio` and `xunit.v3.mtp-off` are the VSTest
packages and have no place in a test project here. Without `Microsoft.NET.Test.Sdk`,
`src/Directory.Build.props` sets `OutputType` and `IsTestProject` itself.

**A project named `.Tests` is on VerificationGlue unless it names another runner.**
`src/Directory.Build.props` gives it `VerificationGlue.Tests` and its usings, and
`xunit.v3.assert` for the projects that still open the `Xunit` namespace. Two kinds of project
set `HardenedTestRunner`. The six `.Conformance.Tests` projects set it to `xUnit` and get
`xunit.v3.mtp-v2` and `src/xunit.runner.json`. `Hardened.Shared.Testing.NUnit.Tests` sets it to
`NUnit`, references `NUnit3TestAdapter` 6.x and sets `EnableNUnitRunner`.
`Hardened.IntegrationTests.WebApp.SUT.NUnitTests` does the same without the property, because no
runner group matches a `.NUnitTests` name. A new test project names no runner.

A VerificationGlue project references `DependencyModules.Testing` rather than
`DependencyModules.xUnit4` and a mock support package. `VerificationGlue.Tests` 1.0.0-rc.1
runs on Microsoft.Testing.Platform 2.5.3 from nuget.org. A check is a fluent `Should()` from
`VerificationGlue.Fluent`, which `src/Directory.Build.props` adds as a global using. A failed check
throws and ends the test; `using var scope = VerifyScope.Begin();` collects every failure of a test
instead. VGT0021 is a test that makes no check: give it a check, and give it `[AllowNoChecks]` only
when what it tests is that the code does not throw. Four things catch a test out:

- VerificationGlue.Tests adds a global alias that binds a bare `[Mock]` to its own attribute. A
  parameter that DependencyModules' `TestParameterResolver` reads, rather than a `[VerifyTest]`,
  has to name `DependencyModules.Testing.Attributes.MockAttribute` explicitly, or it gets the real
  service.
- Every test runs in parallel, the tests of one class included. A test that replaces process-wide
  state goes in a `[ScheduleGroup]` of its own, with `[RunAfter("default")]` when nothing else may
  run beside it.
- VerificationGlue does not run a test a class inherits from another assembly. The classes that
  enrol in a `Hardened.Requests.Testing` conformance suite therefore stay on xUnit, in a
  `.Conformance.Tests` project beside the test project they came from. A project gets one of its
  own when its adapters need a helper or an internal of that test project, and it links the helper
  with `<Compile Include ... Link>` rather than copying it. `Hardened.Requests.Conformance.Tests`
  holds the in-memory and ASP.NET Core enrolments, which need neither. No class outside those
  projects derives from a conformance suite.
- VerificationGlue installs DependencyModules' `CurrentTest.Provider` only in an assembly where a
  test has a module container. `Returns<T>()`, `LastResponse` and the test logger read the running
  test through it, so a project whose tests declare no container installs the provider itself, as
  `RunnerSeam.cs` in `Hardened.Kiota.Testing.Tests` does. Without it those calls fail with "there
  is none" at run time, and the build is green.

The projects moved from xUnit carry `TestScheduling.cs` with `[assembly: RunClassTestsOneAtATime]`,
which keeps xUnit's one-test-per-class-at-a-time order. A new project does not need it.

**An option one runner does not know fails the run.** An MTP application refuses an option no
extension of its own registered, and exits 5. `--xunit-diagnostics`, `--filter-trait`,
`--report-xunit-*` and the rest of xUnit's options fail the two NUnit projects and the
VerificationGlue ones, so pass them with `--project` to an xUnit project. Every test project
references the coverage extension for the same reason.

```bash
dotnet test --project src/Requests/Hardened.Requests.Conformance.Tests --filter "FullyQualifiedName~InMemory"
```

`--filter` filters now, in xUnit and NUnit, but a project the filter leaves empty exits 8 and fails
a solution run unless `--ignore-exit-code 8` is passed. The note in `Hardened.Simulators.slnx` has
the measurements. A VerificationGlue project takes the same `--filter` syntax and exits 8 the same
way. Its own `--vg-filter "name:*Retry*"` is passed with `--project`.

**Coverage is one file per test project, merged by `scripts/merge-cobertura.py`.** CI passes
`--coverage --coverage-output-format cobertura --coverage-settings "$PWD/build/coverage.config"`,
then the script folds the files into one before `reportgenerator` reads it. Do not put
`dotnet-coverage merge` back. Its result depended on the order it read the files in: it dropped
every line where two test projects covered different parts of one condition, and on 2026-12-03 it
failed the `v0.46.0-rc1000` release on a `Hardened.Web.StaticContent` branch floor with every
branch covered. A Cobertura condition records a percentage and not which arm ran, so the script's
branch figure is a lower bound. The binary and XML formats carry no branches at all.
`build/coverage.config` sets two things VSTest did not need, and says why:
`ExcludeAssembliesWithoutSources` is `None`, or the extension drops `Hardened.OpenApi.BuildTask`,
and the `ModulePaths` include is anchored to the file name, or `None` instruments xunit too and the
test applications abort.

**A coverage run that aborts leaves instrumented assemblies in `bin`.** The extension rewrites each
included DLL in place, keeps the original beside it as `.orig`, and puts it back when the
application exits. An application that aborts does not, and every later run of it measures
nothing. Delete `bin`, or move each `.orig` back over its DLL.

**Neither CI check reads what `dotnet test` prints by default.** xUnit drops a test case whose
unique ID repeats another and says so only as a diagnostic message, and `dotnet test` on MTP prints
none of those. `src/xunit.runner.json` turns diagnostic messages on, `--diagnostic` writes each
application's log, and the duplicate-ID step reads those logs. It first fails on an xUnit log
without diagnostics, because that log would pass by saying nothing. It also fails when there is no
xUnit log at all, and the six `.Conformance.Tests` projects are the only xUnit projects left. A
change that moves the last of them off xUnit removes this step in the same commit. The skipped-test
step reads the
run summary's `skipped:` line. A planted duplicate ran green with 26 of 27 tests run, and a planted
`Skip` ran green, so these two steps are the only thing that catches either. A VerificationGlue
project needs neither: a repeated test ID is `VGT0001`, a build error, two identical `[Row]`s both
run with the second ID ending `#2`. Its `[Skip]` counts in the run summary's `skipped:` line, so
the skipped-test step catches it.

## Generators

**Emitted C# is written with CSharpAuthor.** `StringBuilder` is for ordinary string work, not for
building C#. New emitters use CSharpAuthor; the remaining `StringBuilder` emitters are legacy to
convert.

**CSharpAuthor and ValidationModules.Impl are compiled from source, not referenced.**
`src/SourceGenerators/CSharpAuthor.props` and `ValidationModulesImpl.props` do this, because an
analyzer is loaded by the compiler with no probing path of its own and a sibling DLL is a
`FileNotFoundException` at initialization. Both switch to a sibling checkout when one exists —
`~/CSharpAuthor`, `~/ValidationModules` — which is why a coverage baseline written locally is not
reproducible in CI.

**Three sibling checkouts replace packages when they exist: CSharpAuthor, ValidationModules and
DependencyModules.** `UseLocalCSharpAuthor`, `UseLocalValidationModules` and
`UseLocalDependencyModules` set to `false` use the package with the checkout present.
`CSharpAuthorRoot`, `ValidationModulesRoot` and `DependencyModulesRoot` point at a checkout
somewhere else. `-p:UseSiblingCheckouts=false` turns all three off, which is how a local build uses
what CI uses. `src/DependencyModules.props`, imported by `src/Directory.Build.props`, holds the
DependencyModules switch for every project under `src`.

**`CS8785` is an error here, locally as well as in CI.** A generator that throws mid-run has emitted
some of its output and none of the rest, and Roslyn reports that as a warning.

**Verify an analyzer actually reaches the compiler.** `project.assets.json` and
`-getItem:Analyzer` both report a package that never reaches `csc`. Grep the real command line:

```bash
dotnet build -v:d 2>&1 | grep -o '/analyzer:[^ ]*' | sort -u
```

**A build task in this repository is built by the same build that consumes it.** The OpenAPI,
Smithy and document-export targets run their tasks through `TaskHostFactory` for that reason. If
you opt into `HardenedOpenApiInProcessTask=true`, `HardenedSmithyInProcessTask=true` or
`HardenedOpenApiDocumentInProcessTask=true`, the assembly stays locked and a stale one runs — build
with `-nr:false`.

**The three integration applications export their served document to a tracked file.**
`<HardenedOpenApiOutput>` on each SUT writes `openapi/<EntryPoint>.json` after every compile, and
each suite's `ExportedDocumentTests` compares it with `/openapi.json`. A route change therefore
shows up as a diff in that file; commit it with the change. The export task reads the served
literal out of the compiled assembly under `{EntryPoint}.OpenApiDocument.GZip`, a name the
generators and `Hardened.OpenApiDocument.BuildTask` both depend on.

**A generated type name must not be seeded with anything that moves.** `string.GetHashCode` is
randomised per process, so the same source names a class differently on every build; and the test
harness gives each syntax tree a path under the project directory while a deterministic build
rewrites paths to `/_/...`, so hashing the path names it differently on a developer's machine and in
CI. Seed from the file *name* and a hash written out in the generator. Both of those shipped in one
three-line method and both were caught by the golden fixtures - the first by disagreeing with itself
across two runs, the second by disagreeing across environments.

**An interceptor only intercepts in a namespace the project named.** A route registered with a
lambda is served by rewriting the registration call, and the compiler ignores
`[InterceptsLocation]` otherwise - CS9137, and the route is unreachable.
`Hardened.Web.Runtime.targets` sets `InterceptorsNamespaces` and `InterceptorsPreviewNamespaces` to
`$(AssemblyName).Generated`, so an application that consumes the package needs nothing. **A fixture
in this repository references projects rather than packages, so it has to `<Import>` that targets
file** the way the Azure HTTP fixture already does. `GeneratorTestHarness` sets the same pair as a
parse-option feature, which is what lets the generator suites compile what they emit.

**Generated sources under `obj/**/generated/` outlive a rename unless a compile prunes them.** The
compiler rewrites every generated file each time it runs and deletes none, so a renamed handler or
generator leaves its old files behind, and Rider compiles both. `HardenedPruneGeneratedFiles`, in
`Hardened.OpenApiDocument.targets`, deletes a file under a `Hardened.*` or `ValidationModules.*`
generator's folder that a compile which ran did not rewrite. It reaches a project that imports a
generator package's targets, and any other generator is not pruned. The OpenAPI and Smithy build
tasks write outside that folder, under `obj/**/openapi/` and `obj/**/smithy/`, so
`HardenedOpenApiPruneOutputs` and `HardenedSmithyPruneOutputs` record what each build declared in
`outputs.txt` and delete what the previous build declared and this one does not. Debug and Release
have separate directories, so an IDE reading one while you build the other reports errors
`dotnet build` does not. Delete `obj/` when the IDE and the CLI disagree.

## One executor

`IRequestExecutor` in `Hardened.Requests.Abstract`, `RequestExecutor` in
`Hardened.Requests.Runtime`. Everything a host does around the middleware chain — the begin line,
the try/catch, the total duration, the end line, disposing the metric logger — is there and nowhere
else. **A new host does not write its own.**

It was written five times before 2026-09-06, and the cost is on the record: the same defect fixed
three times independently, in three files, by three commits that named none of the others. A request
that threw lost its duration, its end line and its metrics, because the close-out ran as
straight-line statements after the chain rather than in a `finally`.

Three steps rather than one call, because `IHttpApplication<TContext>` hands Kestrel the lifecycle in
pieces: `CreateContext` has to return before `ProcessRequestAsync` is called. `Run` is the same three
in order, for a host that owns the whole invocation.

**The host still owns the scope.** `End` does not dispose one, because the hosts disagree about when
it ends — Kestrel holds it across three callbacks, the Lambda drivers have it in an `await using`,
and ASP.NET Core never made one.

**A throw is `HostFailurePolicy`.** `Answer500` where the server's own handler would log against the
server and abort the connection; `Rethrow` where the runtime marking an invocation failed is the
existing contract and a 500 would hide it from retries and the dead letter queue. A host needing a
third answer writes its own catch and still calls `Begin` and `End`: `PipelineRequest` in
`Hardened.Web.Testing` is the one that does, because it has no connection to tear down and the
exception reaching the caller is how a stream that failed after its first event says so.

`Hardened.Benchmarks` is deliberately not on it. It runs the chain and nothing else, which is what it
is measuring; putting the telemetry back would change the figures in the Kestrel host's README.

## Smithy needs the CLI

The integration fixture compiles `.smithy` sources with the Smithy CLI, pinned by
`$(HardenedSmithyCliVersion)` in `Hardened.Smithy.SourceGenerator.targets` — **1.73.0** today. The
build enforces the pin rather than trusting it: a mismatch is `HSMT011`, an error under
`ContinuousIntegrationBuild` and a warning otherwise.

`scripts/verify-templates.sh` skips the smithy combinations when the CLI is absent or on the wrong
version, and prints why:

```
note: skipping the smithy contract - it needs the Smithy CLI at 1.73.0, found 1.56.0
```

It used to skip them silently, which is what the warning here used to say. Read the note rather than
the exit code — the run is still green, and the smithy rows still did not run.

Passing explicit combinations to that script skips the whole block, note included, because the
smithy rows are only ever added to the default list.

## The approved public surface

`src/PublicApi` checks in the public surface of every shipped assembly and compares it on every run.
A diff there means the shipped contract changed: review it as an API change, then re-approve
deliberately.

Fifty-three assemblies. A source generator package is not among them: it sets
`IncludeBuildOutput=false` and packs an analyzer into `analyzers/dotnet/cs`, so no consumer binds
against it and there is no `lib` assembly to have a surface.

A new package means a `ProjectReference` in the csproj **and** a name in `Shipped`, and
`EveryShippedAssemblyBesideThisOneIsCovered` holds the second to the first. It reads the assemblies
in the build output rather than `GetReferencedAssemblies`, which asserted nothing: the compiler
records a reference only where a type is used, this test uses none, so the reference set was empty
and the check passed however many packages were missing.

```bash
APPROVE_PUBLIC_API=1 dotnet test src/PublicApi/Hardened.PublicApi.Tests
```

Never set that in CI.

## The coverage gate

`scripts/coverage-gate.py` holds each assembly at the coverage it already had. Raising a floor is a
deliberate commit.

**Never write a baseline from a local run.** The generator assemblies compile their dependencies
from source, and a sibling checkout changes what is in them. Take the summary from CI:

```bash
gh run download <run-id> -n coverage-report -D /tmp/cicov
python3 scripts/coverage-gate.py --summary /tmp/cicov/Summary.json --update
```

**A baseline entry no run reported is fatal; an assembly the run reported and the baseline does not
is only printed.** So moving code between assemblies means renaming the baseline entry in the same
commit, and an assembly that never reaches the report is never gated —
`Hardened.Smithy.BuildTask` is in that state under `ContinuousIntegrationBuild`, which is
unmeasured rather than untested.

## Releasing

A `v*` tag drives `release.yaml`, and the tag is the source of truth for the version. The current
line is `1.0.0-rc.1`. The 0.x line ended at `0.47.0-rc1000`; there was no 0.7.0, 0.23.0 through
0.29.0 were skipped, and `v0.46.0-rc1000` was tagged but never published. A 1.0 prerelease is
written in the dotted form, such as `1.0.0-rc.2`, and the `-rc1000` suffix belongs to the 0.x line.

**The release pull request is three edits.** `hardened` in `docs/.vitepress/version.json`, the
version the pages build at; `RELEASE_LINE` in `build-package.yaml`; and the line above. It was
fifty-five citations swept by hand across twenty pages until the pages took a token, and
`release.yaml` checked the sweep in its last step, below the push to nuget.org.

**What `RELEASE_LINE` names depends on the release.** A preview must sort above the last release
and below the next one. A release in the dotted prerelease form, such as `1.0.0-rc.1`, sets
`RELEASE_LINE` to the version it *ships*, and previews are `1.0.0-rc.1.preview.<run>`. That sorts
above `1.0.0-rc.1` and below `1.0.0-rc.2`. `1.0.0-preview<run>` would sort below the release,
because "preview" sorts below "rc". Any other release sets it to the line it *opens*, such as
`0.48.0` after `0.47.0-rc1000`, and previews are `0.48.0-preview<run>` with the run number padded
to six digits.

**A page names no version.** It carries `0.0.0-HARDENED-VERSION`, the same token
`stage-templates.py` stamps into each template's `Directory.Packages.props`, and a Vite plugin in
`.vitepress/config.ts` substitutes the constant into markdown before VitePress renders it. A
build-time replacement rather than `{{ }}`, because VitePress wraps fenced code blocks in `v-pre`
and every citation is inside one. `docs.yaml` fails a pull request that spells a version instead,
and the `Hardened.Amz.*` pins are the one exemption: that line stopped at `0.22.0-rc1000` and does
not move.

**A project packs only when it says `<IsPackable>true</IsPackable>`.** `src/Directory.Build.props`
defaults it to false, and `release.yaml` packs the solution. A new package is that line and a new
`EXPECTED`, which is a literal on purpose. The hand-kept list this replaced drifted six times.

`0.8.0-rc1000` was a bad release — three unusable packages, superseded by `0.9.0-rc1000`. Never
recommend it.

**The Kiota pins follow Kiota's line, not this repository's, and there are two pairs of them.** The
`hardened-web` template pins the tool in `templates/hardened-web/.config/dotnet-tools.json` and the
bundle as `KiotaBundleVersion` in its `Directory.Packages.props`; the repository pins the same pair
for the client it generates over the Web integration application, in `.config/dotnet-tools.json` at
the root and as `KiotaBundleVersion` in `src/Directory.Build.props` — there, because
`src/Directory.Packages.props` pins the package to that property and is imported before any
project body. All four are bumped together,
by a deliberate commit, to one Kiota release; `kiota info --language CSharp --json` says which
bundle a tool expects. `scripts/verify-templates.sh` checks both pairs before it scaffolds anything
and is the gate, as it is for everything else in the template; the two client projects check their
own pair at build (HTPL003).

`Hardened.Kiota.Testing` references the Kiota runtime - `Microsoft.Kiota.Abstractions` and
`Microsoft.Kiota.Http.HttpClientLibrary` - at the bundle's version, not the bundle: a generated
client registers the serializers itself. A consumer on a newer 2.x bundle unifies upward; a bump
of the pins to a new major has to move that reference with them.

**The Refit pair moves by hand.** `--client refit` pins the Refitter tool in the template's
`.config/dotnet-tools.refit.json` and `Refit` in its `Directory.Packages.props`, and
`Hardened.Refit.Testing` references `Refit` at that version too. Refitter does not report the Refit
version it writes for, so there is no HTPL003 for this pair; bump the three together and let the
refit rows of `scripts/verify-templates.sh` say whether the generated interface still compiles.

**`Hardened.IntegrationTests.WebApp.SUT.Client` is the template's client project with the names
changed, on purpose.** It generates a Kiota client from the tracked `openapi/Application.json` into
`obj/` on every build, and `GeneratedClientTests` in the SUT's test project drive it through the
pipeline. Nothing generated is committed. When the template's `src/Hardened1.Client` project
changes, change this one the same way.

Dry-run a release before tagging: build with the `Version` environment variable set to the real
version, as `release.yaml` does, then pack at that version into a local folder feed and restore a
generated project against it, with `NUGET_PACKAGES` redirected so the global cache is not poisoned.

## Things that will catch you out

**Editing the solution through `dotnet sln`.** `dotnet sln remove` followed by `dotnet sln add
--solution-folder` silently drops projects and exits 0, and `dotnet sln add` given many projects at
once flattens them into one folder and then refuses on the first name collision. `Hardened.slnx` is
short and readable; edit it directly and check the diff. A project added there has to be added to
its filter too.

**An optional `CancellationToken` on a shared test helper.** Every call site that omits it trips
`xUnit1051`, which is a warning locally and an error under `ContinuousIntegrationBuild` — so the
failure is CI-only and lands at dozens of call sites at once.

**Two `IHandlerDispatch` registrations in one container.** `[HardenedWebModule]` registers the
routing table as one and the function generator registers `FunctionDispatchFilter` as another, and
the hosts that pick exactly one refuse the pair - which is right on Lambda, where the two are
separate functions, and wrong on Cloud Run, where one service serves both. A module cannot
`RemoveAll` its way out: DependencyModules applies dependencies before dependents and the root
application last, so a module's `ConfigureServices` runs before the generator's registration lands.
`DependencyRegistry<T>.AddDecorator` runs after every module's services and is the hook;
`CloudRunDispatch` in `src/Clouds/Gcp` composes the two through it and registers the result as
`IWebExecutionHandlerService` as well, because `KestrelServerRunner` resolves that directly.

**Check `main` is synced before branching.** An unpushed local commit gets absorbed into your pull
request's squash merge.

**`Hardened.SourceGenerator` ships source, not an assembly.** Its own build says nothing about
whether that source compiles in a consumer, and there is no in-repository consumer of it today —
Hardened.Amz was one until its source was removed. The `Hardened.Aws` generators, if the design ends
up wanting any, compile it in from `src/SourceGenerators/Hardened.SourceGenerator` rather than
restoring the package, which is what makes a break in it fail the same build.

**Every package version is in `src/Directory.Packages.props`.** A `Version` on a `PackageReference` is
`NU1008`. A project that genuinely needs a different version says so with `VersionOverride` and a
comment giving the reason; three do, and `src/Directory.Build.props` gives the VerificationGlue
test projects `xunit.v3.assert` at `$(HardenedXunitTestVersion)` the same way. Adding a package means adding a `PackageVersion` there first.

**The strong-name key is part of every assembly's identity.** Replacing or removing
`src/Hardened.snk` breaks every consumer that binds by full name, so it does not change. Its private
half is checked in on purpose. An `<InternalsVisibleTo>` item needs no key, because the SDK appends
`$(PublicKey)`. An `[assembly: InternalsVisibleTo]` attribute written in C# has to spell the key
out, and a friend outside `src`, such as a mocking library's proxy assembly, needs its own key.

**Placement between `Abstract` and `Runtime`.** The contract stays in `Hardened.Requests.Abstract`;
behaviour moves. A type a function handler needs cannot move to `Hardened.Web.Runtime` — the Lambda
function runtimes do not reference it.

## Where the rest is written down

- `docs/design/testing-conventions.md` — what to assert, and what not to
- `docs/design/generator-diagnostics.md` — every diagnostic the generators raise
- `docs/design/described-authorization.md` — what a contract's `security` becomes
- `docs/design/validation-usage.md` — constraints, custom validators, the error response
- `docs/design/response-caching.md` — `[CacheResponse<T>]`, the store package, who a stored answer is for, invalidating by tag, revalidating with a 304
- `docs/design/request-timeouts.md` — `[Timeout]`, the four rungs it resolves through, `x-hardened-timeout` and the Smithy `@timeout` trait, tighten-only conventions, why the token is put back
- `docs/design/client-testing.md` — `Returns<T>()` in `Hardened.Web.Testing`, the route and reader seam it reads through, `[assembly: KiotaTesting]` and `[assembly: RefitTesting]`, why there is a package per generator
- `docs/design/encoded-path-tokens.md` — what a token holding `%2F` or `%25` binds on each host, what was measured and from what source, why the re-read sits in `WebExecutionHandlerService.Dispatch`
- `docs/design/filter-rungs.md` — a filter declared on a `[HardenedModule]` class, collected once and read by the document as well as the pipeline; the entry-point rung is built, the assembly rung is not
- `docs/` — the published site. `npm run build` there fails on a dead internal link
- Full user documentation: <https://ipjohnson.github.io/Hardened.Framework>
