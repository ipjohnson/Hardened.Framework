# Hardened1

Invariants and traps for anyone editing this code. `README.md` covers what the application is, how
to run it and how the projects fit together; this file does not repeat any of that.

## Build before you read anything

Most of this application does not exist until the build writes it. Routing tables, request
handlers, parameter binding, dependency injection registrations
#if (specFirst)
, the service interface and every model
#endif
are generated during compilation.

**A project that has never been built looks broken.** You will see `CS0246` on types nothing
declares and `'Application' does not contain a definition for 'PopulateServiceCollection'`. Nothing
is wrong. Run `dotnet build` first.

**They are ordinary C#, and reading them answers most questions faster than reading the framework:**

```
src/Hardened1/obj/<configuration>/<tfm>/generated/     one directory per generator
#if (openapi)
src/Hardened1/obj/<configuration>/<tfm>/openapi/       the normalised contract and the code built from it
#endif
#if (smithy)
src/Hardened1/obj/<configuration>/<tfm>/smithy/ast/    the model's AST, written by the Smithy CLI
src/Hardened1/obj/<configuration>/<tfm>/smithy/generated/  the normalised contract and the code built from it
#endif
```

**Never edit anything under `obj/`.** It is regenerated on the next build and your change is gone.
Change the thing it was generated from.

## When something looks wrong

| Symptom | What it means |
|---|---|
| `CS0246` on a type you did not write | Never built. Build first. |
| `'Application' does not contain 'PopulateServiceCollection'` | A `*.SourceGenerator` package was removed from a csproj |
| Duplicate definitions under `obj/**/generated/` | A generator outside Hardened was renamed and its old output is still there. Delete `obj/`. The build deletes old files from Hardened's own generators after each compile. |
| `HRDR008` | Two routing generators reached this project. Add `PrivateAssets="all"` to the reference that brought the second. |
| Builds clean, every route answers 404 | The routing generator is absent. The runtime packages carry no analyzers. |
| `HRDR007` on a handler parameter | A concrete class as a handler parameter is bound from the request body - its constructor takes services, or it carries `[SingletonService]`. Type it as an interface, or mark it `[FromServices]`. |
| `HRDR009` | Two handler parameters both fell to the request body. One of them is a service or a value: `[FromServices]`, an interface, or `[FromQueryString]`. |
| `HRDR010` on a `GET` | A parameter typed as a plain class, so it is read from a body a `GET` does not carry. Same fixes, or `NoWarn` if the body is deliberate. |
| `VM1301` warning | `[Pattern("...")]` has an inline expression, which fails a Native AOT publish. Declare a `[GeneratedRegex]` method and write `[Pattern(typeof(T), nameof(T.Member))]`. `ValidationModules_PatternPolicy` in `src/Hardened1/Hardened1.csproj` sets the severity. |
#if (specFirst)
| `HOAT001` naming a contract that exists | The path in the csproj does not match the file |
#endif
#if (smithy)
| `HSMT011` | The Smithy CLI on `PATH` is a different version from the pin |
#endif
#if (declaredMode)
| `HRDRM003` / `HRDRM004` | A response case is `object`, or two cases at different statuses are assignable to one another |
#endif
#if (kiotaClient)
| `src/Hardened1.Client` shows no source files | Never built. The client is generated into `obj/kiota/` by the first real build; a design-time build does not run Kiota. |
| `HTPL002`, or `RestoreKiota` fails | `dotnet tool restore` needs network the first time, and two builds restoring at once on one machine can fail each other. Build one at a time. The pin is `microsoft.openapi.kiota` in `.config/dotnet-tools.json`. |
| `HTPL003` | The Kiota tool and `KiotaBundleVersion` in `Directory.Packages.props` disagree. Bump both to one Kiota release. |
#endif
#if (refitClient)
| `src/Hardened1.Client` shows no source files | Never built. The client is generated into `obj/refitter/` by the first real build; a design-time build does not run Refitter. |
| `HTPL004`, or `RestoreRefitter` fails | `dotnet tool restore` needs network the first time, and two builds restoring at once on one machine can fail each other. Build one at a time. The pin is `refitter` in `.config/dotnet-tools.json`. |
| The generated interface no longer compiles after a bump | The Refitter tool in `.config/dotnet-tools.json` and `Refit` in `Directory.Packages.props` disagree. Nothing checks this pair at build; bump both to a matching pair. |
#endif
#if (hasClient)
| A route exists on the server and the client has no method for it | `src/Hardened1/openapi/Hardened1.json` is stale. Rebuild the library; the client regenerates from the new document. |
#endif

#if (specFirst)
## Routes are not in the C#

There are no route attributes anywhere in this project. **Do not add them, and do not look for
them.** The verb, the path, the shapes and the statuses come from the contract:

#if (openapi)
```
src/Hardened1/contracts/todos.yaml
```
#endif
#if (smithy)
```
src/Hardened1/contracts/todos.smithy
```
#endif

The build turns it into models, a service interface, a routing table and the validation its
constraints describe. `src/Hardened1/TodoService.cs` implements that interface and is marked
`[Handler]`, which is what the generated routing points at.

To add or change an endpoint, edit the contract. The interface changes with it, and the
implementation stops compiling until it matches — that is the design, not a break.

Generated types land in `Hardened1.Models`, `Hardened1.Services` and `Hardened1.Validation`.

**Build a generated model with named arguments**: `new Todo(Id: 1, Title: "...", Done: false)`.
The constructor takes the members with no default first and the rest after them, in contract order,
so a member added to the contract moves every parameter after it. A positional call then fails with
`CS7036` naming an unrelated parameter, or compiles with two members of the same type swapped.
#if (smithy)
The build wants the Smithy CLI on `PATH` at the pinned version, because different CLI versions
can produce different ASTs. A mismatch warns locally with `HSMT011` naming both versions, and
fails the build under `ContinuousIntegrationBuild` - so what CI publishes is produced by exactly
one version.
#endif
#endif
#if (codeFirst)
## Routes are attributes on plain classes

`src/Hardened1/TodoController.cs`. No base type, no interface, no registration — the generator
finds `[Get]`, `[Post]`, `[Put]`, `[Delete]` or `[Patch]` and emits a handler bound to that
method's exact signature.

`[BasePath]` on `TemplateModuleNameLibrary` prefixes every route in the assembly, so a route of
`/{id}` is served at `/todos/{id}`.

**Services arrive as handler parameters**, alongside route and body values — `ITodoStore store` in
every handler here. Ask for an interface. A parameter typed as a concrete class is bound from the
request body instead. Where the class can only be constructed from services, or is registered with
`[SingletonService]` and its siblings, that is `HRDR007`; a second parameter that fell to the body
is `HRDR009`, and one on a `GET` is `HRDR010`.
#endif

## How this application declares its responses

#if (throwsMode)
**Throws.** Each handler names one success type, and every other status is thrown. Named **standard** before 0.19.0:

```csharp
throw new NotFound("todo", $"No todo has id {id}.").AsException();
```

The thrown value is an ordinary response record, so the body a client sees is the same one the
declared modes return: a bare `NotFound` sends itself, and `NotFound<T>` and the other generic
ones send the payload they carry, thrown or returned alike. What differs is that nothing in the
signature says the route can answer it.

#if (codeFirst)
A single success status is nameable here: `SuccessStatus` on the verb attribute carries it, and it
reaches the generated document.

```csharp
[Post("/todos", SuccessStatus = 201)]
```

`Create` is left at the default 200 so the three response models differ in one thing at a time, not
because the mode cannot say 201. What this mode cannot express is *more than one* success status -
for that, regenerate with `--response-model response`.
#endif
#if (specFirst)
The contract still names each operation's success status and the dispatch carries it, so `POST
/todos` answers 201 here. What this mode cannot express is *more than one* success status.
#endif

To add an error path: throw. To make it part of the contract, move to `--response-model response`.
#endif
#if (declaredMode)
#if (responseMode)
**Response.** Each handler returns the whole set it can answer with:

```csharp
public async Task<Response<Todo, NotFound>> ById(ITodoStore store, int id)
```
#endif
#if (unionMode)
**Union.** Each handler returns a C# 15 union naming the whole set it can answer with:

```csharp
public union TodoResult(Todo, NotFound);

public async Task<TodoResult> ById(ITodoStore store, int id)
```

This needs the .NET 11 SDK and `LangVersion preview`, both pinned — `global.json` and
`src/Hardened1/Hardened1.csproj`. A union is not only a compiler feature: it needs `IUnion` and
`UnionAttribute`, which arrive with the .NET 11 reference assemblies, which is why the framework is
`net11.0` here and `net8.0` everywhere else.
#endif

There is one implicit conversion per case, so a handler returns the payload and never names the
wrapper. Returning the wrong status for a route is a compile error rather than a wrong answer, and
the generated document describes every declared status because every one of them is in the
signature.

To add an error path: add a case to the return type, then return it. Removing or renaming a case
is found by the compiler at every affected line. Adding one is not: the widened set compiles with
no handler returning the new case, and the document then promises a status the service never
answers - so after widening a set, check the handler actually returns it.

**A case type may not appear twice in one set.** Two identical type arguments give two identical
conversions and the compiler rejects the use site — which is why `NotFound` appearing in two
different response sets is fine and appearing twice in one is not.
#endif

#if (hasClient)
## The client is generated, not written

#if (kiotaClient)
`src/Hardened1.Client` has no source of its own. Its csproj restores the pinned Kiota tool and runs
it over `src/Hardened1/openapi/Hardened1.json`, which the library's build writes from the compiled
assembly after every compile. **Never edit anything under `src/Hardened1.Client/obj/`, and never
commit it.** The document is committed and the client is not; CI checks the document with
`git diff --exit-code src/Hardened1/openapi`.

The framework knows nothing about Kiota. The test project reaches the client through
`Hardened.Kiota.Testing`: `[assembly: KiotaTesting]` in `Bootstrap.cs` is what makes a Kiota client
a test parameter, built over the pipeline with the test's credential on it, and `Returns<T>()` is
how a call is asserted. A client that has to be built some other way - its own authentication
provider, a middleware handler - gets an `ITestClientFactory<T>` in the test project, which wins
over the package's route for that one client.
#else
`src/Hardened1.Client` has no hand-written code. `.refitter` says what Refitter writes, and the
Liquid files in `templates/` add attributes to the models it writes. Its csproj restores the pinned Refitter tool and runs it over `src/Hardened1/openapi/Hardened1.json`,
which the library's build writes from the compiled assembly after every compile. **Never edit
anything under `src/Hardened1.Client/obj/`, and never commit it.** The document is committed and the
client is not; CI checks the document with `git diff --exit-code src/Hardened1/openapi`.

**Every operation returns an `IApiResponse<T>`**, set by `returnIApiResponse` in `.refitter`. That is
what carries the status and the headers back beside the body, so nothing throws and the tests can
name a response type. Turn it off and `Returns<T>()` refuses every success, because a method
declared `Task<T>` has dropped the status by the time it returns.

**An optional member of a model is nullable and is not sent when it is null.** `codeGeneratorSettings`
in `.refitter` and `templates/Class.Property.Annotations.liquid` do that, and dropping either one
sends a value nobody chose. **A required member is always sent, set or not.** An unset required enum
goes out as its first value and an unset required number as `0`, so set every required member at
every call site when the contract adds one.

The framework knows nothing about Refit. The test project reaches the client through
`Hardened.Refit.Testing`: `[assembly: RefitTesting]` in `Bootstrap.cs` is what makes a Refit
interface a test parameter, built over the pipeline with the test's credential on it, and
`Returns<T>()` is how a call is asserted. A client that has to be built some other way - its own
`RefitSettings`, a handler of its own in front of the pipeline - gets an `ITestClientFactory<T>` in
the test project, which wins over the package's route for that one client.
#endif

#endif
## The one structural rule

**The implementation library must stay host-independent.** Nothing in `src/Hardened1` may reference
the host project or name a runtime. Swapping `src/Hardened1.Host` is expected to change no file
outside it, and the tests target the library for the same reason.

## Things that will not be obvious

**The source generator packages are required.** The runtime packages carry no analyzers, so
removing one from a csproj does not fail with a missing package — it fails with a missing generated
member, or it builds clean and answers 404 to everything. All package versions are pinned in one
place, `Directory.Packages.props`.

**`global.json` is load-bearing.** Without it the newest installed SDK wins, and a `net8.0` project
built by a .NET 11 preview SDK writes a test `deps.json` missing its own project reference — the
build succeeds and every test fails at once with `FileNotFoundException` on the assembly under test.

**The environment is registered under two interfaces**, and both are load-bearing.
`IHardenedEnvironment` is what application code reads; `IModuleEnvironment` is what decides which
services are registered at all (`[IfEnvironment]`). They are looked up separately, and dropping the
second silently gives you `Production` while everything else says `development`. See the comment in
`Program.cs`.
#if (azureFunctions)

**`[HttpModule]` on `src/Hardened1.Host/Application.cs` is load-bearing twice over.** It registers
the HTTP trigger adapter, and it is what tells the Azure generator to write the one HTTP function
the Functions host indexes: the routes live in the library, and a generator sees only the
compilation it runs in, so the host has to say it serves routes. Remove it and the build is green
with a function app that has no functions.

**The Functions host is a separate process, and `Microsoft.Azure.Functions.Worker.Sdk` is what
talks to it.** The Sdk's build task scans the generated function into `functions.metadata`, builds
the host's extensions and writes `worker.config.json`; remove the package and the build fails with
`HRDAZ010` naming it. `func start` starts the host locally, and Azure starts it in a deployment;
nothing in this repository starts it. `host.json` clears the host's `api` route prefix so the
routes answer at the paths the library declares.

**Every test runs through the worker's own request and response types**, under
`[assembly: AzureFunctionsWebTesting]` in `tests/Hardened1.Tests/Bootstrap.cs`, with no host
process. Delete that line and the same tests run on the pipeline alone; there is no socket test,
because the socket is the host's.
#endif
#if (lambda)

**`[LambdaHttpModule]` on `tests/Hardened1.Tests/TodoLambdaTests.cs` is load-bearing.** The test
project's entry point is the library module, which does not import the Lambda HTTP adapter. Remove
the attribute and every request in that class fails with `No service for type
'Hardened.Aws.Lambda.Runtime.Hosting.LambdaInvocationHandler' has been registered.`
#endif

#if (xunit)
**Tests are xUnit v3, version 4.** `DependencyModules.xUnit4` builds on
`xunit.v3.extensibility.core` 4.x; a test project on xunit 2.x fails with `CS0433` on `Assert`, and
a project on xunit.v3 3.x takes `DependencyModules.xUnit` in its place. v3 test projects are also
self-executing, hence `<OutputType>Exe</OutputType>`. `DependencyModules.NUnit` is the other runner,
and `--test-framework nunit` scaffolds for it.
#if (unionMode)
This project builds with the .NET 11 SDK, so it references `xunit.v3.mtp-off` in place of
`xunit.v3`. xunit.v3 4.x brings Microsoft.Testing.Platform v2, which refuses the VSTest
`dotnet test` on the .NET 10 SDK and later.
#endif
#endif
#if (nunit)
**Tests are NUnit 4.** `DependencyModules.NUnit` takes NUnit as `[4.2.2, 5.0.0)`, and
`[ModuleTest]` is an NUnit test builder, so the adapter discovers it with no `[Test]` beside it.
`DependencyModules.xUnit4` is the other runner, and `--test-framework xunit` scaffolds for it.
#endif

#if (nsubstitute)
**`[Mock]` is DependencyModules' attribute, and NSubstitute answers it.** The attribute builds
nothing itself: `[assembly: NSubstituteSupport]` in `tests/Hardened1.Tests/Bootstrap.cs` supplies the
double, and `DependencyModules.NSubstitute` is the package that carries both the attribute and
NSubstitute. Remove either and a `[Mock]` parameter fails with "Mock library not found".
`--mocks moq` and `--mocks fakeiteasy` scaffold the other two libraries.
#endif
#if (moq)
**`[Mock]` is DependencyModules' attribute, and Moq answers it.** `[assembly: MoqSupport]` in
`tests/Hardened1.Tests/Bootstrap.cs` supplies the double, and `DependencyModules.Moq` is the package
that carries both the attribute and Moq. A `Mock<T>` parameter is the mock to configure, and the
container is given its `Object`; a parameter typed as the service and marked `[Mock]` receives that
`Object`. Remove the attribute and a `[Mock]` parameter fails with "Mock library not found".
`--mocks nsubstitute` and `--mocks fakeiteasy` scaffold the other two libraries.
#endif
#if (fakeiteasy)
**`[Mock]` is DependencyModules' attribute, and FakeItEasy answers it.** The attribute builds
nothing itself: `[assembly: FakeItEasySupport]` in `tests/Hardened1.Tests/Bootstrap.cs` supplies the
fake, and `DependencyModules.FakeItEasy` is the package that carries both the attribute and
FakeItEasy. Remove either and a `[Mock]` parameter fails with "Mock library not found".
`--mocks nsubstitute` and `--mocks moq` scaffold the other two libraries.
#endif

#if (codeFirst)
**JSON is configured by registering a resolver, not by editing options.** One line in
`TemplateModuleNameLibrary.ConfigureServices` registers `TemplateModuleNameJsonContext` as an
`IJsonTypeInfoResolver`, and every JSON serializer in the pipeline reads it — request body,
response body, streamed item. Adding a type to the wire means adding a `[JsonSerializable]` line
to that context.

**An enum's wire vocabulary is `[JsonEnumNaming]`, and it governs the document too.** The build
writes a converter for every enum this application serializes and registers it for both the JSON
body and the parameter binder, and the `enum` array in the generated OpenAPI description is written
from the same setting — so the contract a client generates against cannot disagree with the bytes
this application produces.

The default is camelCase: `InProgress` goes out as `"inProgress"`. To choose something else, set it
for the assembly, for one enum, or both:

```csharp
using Hardened.Requests.Abstract.Attributes;

[assembly: JsonEnumNaming(EnumNaming.KebabCaseLower)]   // "in-progress"

[JsonEnumNaming(EnumNaming.MemberName)]                 // opts out: "AB12"
public enum LegacyCode { AB12, CD34 }
```

**Decide this before the first client.** Changing an enum's vocabulary later breaks every consumer
and no compiler will say so.

An enum from a library project gets a vocabulary too. Its own `[JsonEnumNaming]` wins, then the
library's assembly attribute, then this assembly's. Declare the naming in the library to write its
enums the same way in every application that serves them. A `[Flags]` enum is left alone, because a
combination of members has no single member name to write. So is an enum .NET declares, such as
`DayOfWeek`, since renaming those would redefine a contract that is not this application's. Both go
out as numbers, and the document publishes them as integers.

**Do not reach for `[JsonConverter(typeof(JsonStringEnumConverter))]`.** It writes the C# member
name rather than a wire value, it never reaches the published document, and the non-generic form
cannot work under Native AOT — so it fails when the application is published rather than when it is
written. `SYSLIB1034` says so where the compiler can see it.

#endif

**`[ModuleTest]` boots the real application.** Test method parameters are resolved from the
application's own container, and every request goes through the real pipeline — routing, filters,
binding, serialisation — without a socket or a port.
#if (moq)
Take a `Mock<T>` parameter to substitute a service for the whole application;
`tests/Hardened1.Tests/TodoStoreMockTests.cs` does, behind a route.
#else
Mark a parameter `[Mock]` to substitute a service for the whole application;
`tests/Hardened1.Tests/TodoStoreMockTests.cs` does, behind a route.
#endif
#if (hasClient)
`tests/Hardened1.Tests/TodoTests.cs` drives every operation through the generated client and
asserts with `Returns<T>()`; it reaches for `ITestWebApp` only for a request the typed client
cannot make, such as a malformed path value. Note the argument order there: `app.Post(value, path)`
takes the body first.
#else
`ITestWebApp` sends the requests. Note the argument order: `app.Post(value, path)` takes the body
first.
#endif

## Commands

See `README.md`. Nothing here overrides it.
