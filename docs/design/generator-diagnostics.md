# Generator diagnostics

Every diagnostic the Hardened source generators raise, what causes it, and how to satisfy it.

Warnings become errors under `ContinuousIntegrationBuild`, so anything left unaddressed locally
fails CI. Each entry below names the `NoWarn` for the cases where the warning is describing
something you meant to do.

## Handler binding

### HOAG030 — described service has no handler

A description declares a service and no class carrying `[Handler]` implements it. The routes exist in
the routing table and fail when a request reaches them.

```
'IPetService' is declared by the description but no class carrying [Handler] implements it,
so its 4 route(s) exist and fail at request time.
```

Implement the interface, or silence it if this project is meant to ship the generated interfaces
without implementations:

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);HOAG030</NoWarn>
</PropertyGroup>
```

That is a supported target: a package carrying the contract for a client to consume, or one project
describing a service that another implements. It is a warning rather than an error for that reason,
and the `NoWarn` has to be written down so the ordinary case of forgetting to write a handler is
still reported.

### HOAG031 — handler implements no described service

A class carries `[Handler]` but nothing in its base list names a service the description declares.

```
'StrayImpl' carries [Handler] but its base list names no service the description declares -
it lists HandlerBase, IDisposable. It is registered against 'HandlerBase', which routes nothing.
```

Usually a spelling mismatch between the class and the generated interface, or a `[Handler]` left on a
class that is no longer a service.

Note what this is *not*. A handler declaring a base class is fine:

```csharp
[Handler]
public class CatalogHandler : HandlerBase, ICatalogService { }
```

C# requires the base class to come first, and the base list is searched by name, so HOAG031 fires
only when *no* entry matches a described service.

### HOAG032 — declaration is not read on a described handler

A `[Handler]` class or one of its methods carries a declaration the described path never reads, so
it compiles, reads as a commitment, and changes nothing.

```
'ReportServiceImpl.Export' carries [Produces], which is read from a handler's own syntax and a
described operation's signature is generated - so it compiles, reads as a commitment, and changes
nothing. Remove it: the content type a described response commits to comes from the contract's
media type.
```

Four today, on the two rungs a handler has:

| Declaration | Where | The contract says it with |
|---|---|---|
| `[Produces]` | method | the response's media type |
| `[Throws<T>]` | method | the operation's `responses` |
| `[Tag]` | class | the operation's `tags` |
| `[Server]` | class | a `servers` block |

The generator reads each off the handler's own syntax, and a described operation has none: its
signature is generated from the contract.

Both rungs are walked, because the attributes divide across them. `[Tag]` and `[Server]` are
`AttributeTargets.Class`. The walk over methods this rule started as would have taken a table entry
for either and reported nothing: a diagnostic that looks configured and is not, which is the shape
of the defect the rule exists to catch.

A warning, so a project that wants to keep the attribute for its own reasons can say
`<NoWarn>$(NoWarn);HOAG032</NoWarn>`.

### HOAG033 — an operation's request does not fit an interface the description names

An `x-hardened-request-interfaces` list reaches an operation, and the operation's generated
`Parameters` type cannot implement one of the interfaces. The message names the operation, the
interface and the member.

```
'status' names Shop.Api.ITenantRequest in x-hardened-request-interfaces, and its request does not
supply the member 'tenant': no parameter of the operation has that name.
```

`RequestInterfaceCheck` in `Hardened.Idl.SourceGenerator` makes the check, because the interface is
hand-written and only the compilation can see its members. The build task passes the names without
reading them. A generated property implements an interface property when three things hold:

- The property has the member's exact name. That is the parameter's name as the description writes
  it, so a member named `Tenant` does not match a parameter named `tenant`, and the message says so.
- The property's type binds to the member's type. The generated type is written out and bound
  through the compilation, so two spellings of one type compare equal. `int` and `int?` differ.
- Nullability agrees for each accessor. A nullable property does not implement a getter that
  declares a non-nullable reference type, and a non-nullable one does not implement a setter that
  accepts null. The compiler reports both only as warnings, so the build would pass locally and
  fail CI.

A member with a default implementation needs nothing. A method, an event, an indexer, a static
member and an `init` accessor cannot be supplied, and each is reported. A name that the compilation
does not declare, or that names a type other than an interface, is reported too.

An interface that does not fit is left off the base list. This diagnostic is then the build's only
error for it, rather than appearing beside a `CS0535` that does not name the operation.

An error, because a filter typed on the interface would skip the operation without a word. Fix the
parameter or the interface, or clear the list on the operation with
`x-hardened-request-interfaces: []`.

## Routing

### HRDR002 — unsupported route token syntax

A brace form the template accepts and Hardened does not compile, or a template that is not
well formed at all. Both compile and route today, and neither does what it was written to do.

| Written | What it actually means |
|---|---|
| `{id?}` | A mandatory segment named `id?`. The path it was meant to make optional does not match at all. |
| `{id=5}` | A mandatory segment named `id=5`. Nothing binds to `id`; give the C# parameter the default. |
| `{id:isbn}` | A constraint nothing declares. Declare it with `[RouteConstraint("isbn")]`, or drop it and let the parameter type refuse a bad value. |
| `{id` | A brace with no partner. The rest is matched as literal text, so the route answers nothing anyone sends. |
| `}` | The same, from the other end. |
| `{}`, `{:int}` | A token with no name, which binds nothing. |
| `{id}/x/{id}` | One name declared twice. Only one of the two segments a request sends could reach the parameter. |

Every offending token in a route is reported, and the handler is still emitted — the routing table
filters on unresolved parameters rather than on token syntax, so dropping it would bury this
diagnostic under CS0246s.

### HRDR005 — route token binds no parameter

A token the template compiles that no parameter binds, beside a parameter that fell onto the
request body because of it.

```
Route '/events/{eventid}' on 'EventController.Get' declares '{eventid}', which no parameter
binds. 'eventId' differs from it only by case, so it is read from the request body instead.
Route tokens bind by exact name: spell the token '{eventId}', or rename the parameter to
'eventid'.
```

Both halves are required. A token that binds nothing is not a mistake on its own — one declared in
a shared `[BasePath]` binds nothing on the handlers under it that do not need it. What makes it a
defect is the parameter that went somewhere else because of it: onto a body a `GET`, `HEAD`,
`OPTIONS` or `TRACE` does not carry, or — whatever the verb — onto a body when its name differs
from the token only by case. `DELETE` is not treated as bodyless: HTTP permits a body on one and
some APIs send it.

A described parameter binds by the wire name its contract declares, not by the C# identifier
allocated for it.

### HRDR006 — no routing generator is compiling this assembly's routes

A module declaring routes with nothing turning them into a routing table. It compiled without a
warning into an application that answered 404 to every route it declared, and the template's
`AGENTS.md` documented the trap without the build ever mentioning it.

```
'Depot.EventsController' declares routes and nothing in this project turns them into a routing
table, so every one of them answers 404 at run time. Reference Hardened.Web.SourceGenerator as
an analyzer, or drop the route attributes if this assembly is not meant to serve them.
```

The build cannot see a missing analyzer from inside the analyzer that is missing, so the question
is asked from one that is still there. `Hardened.Web.SourceGenerator` and
`Hardened.Idl.SourceGenerator` each declare `Hardened.Web.Generated.WebRoutingGeneratorMarker` as
post-initialization output — the one kind of generated source another generator can see — and
`Hardened.Library.SourceGenerator`, which every Hardened project references, reports its absence.

Triggered by a route declaration rather than by `[HardenedWebModule]`. That attribute means "bring
the web pipeline", which is a thing an assembly with no routes of its own legitimately does — the
framework's own `AspNetCoreRuntime` is one.

One report per assembly, not one per route: there is a single thing to fix.

### HRDR007 — service parameter binds from the request body

A handler parameter typed as its concrete class rather than the interface it is registered against.

```
Parameter 'store' of 'EventController.Handle' is read from the request body. A parameter that names
no route token and is not an interface binds from the body, and 'EventStore' has no constructor
that does not take one, so no body can be read into it. Mark 'store' [FromServices], or type it as
the interface it is registered against.
```

The convention is that a parameter naming no route token and typed as an interface comes from the
container, and anything else is the body. Typing a service as its implementing class therefore
makes it the body parameter, and the build fails as a `CS7036` inside `obj/**/generated/**` — in a
file the author did not write, naming neither the convention that decided this nor the parameter
whose meaning changed.

Reported on two signals, because the two shapes are otherwise indistinguishable: a body model is a
concrete class too. The first is the constructor: the deserializer cannot construct an interface,
so a type whose every public constructor takes one has no reading as a body at all. The second is
the registration: a type carrying `[SingletonService]`, `[ScopedService]` or `[TransientService]`
is a service whatever its constructors take, and a body model never carries one. The 0.20 trial's
`TodoStore` - parameterless, and registered - passed the first test and was caught by neither; it
bound from the body, answered 400 on every request and published a request body on a GET. A body
model with a parameterless constructor, and an immutable one whose constructor takes its own data,
are left alone. Both fixes in the message work; `[FromServices]` is the one that does not require
the service to have an interface.

### HRDR008 — more than one routing generator is compiling this assembly

A Roslyn generator travels through a `ProjectReference`, and through a `PackageReference` that is
not a development dependency, unless the reference says `PrivateAssets="all"`. Reference a
code-first module project from a specification-first library, or the library from a code-first
host, and both generator sets run over one compilation.

```
Hardened.Web.SourceGenerator and Hardened.Idl.SourceGenerator are both compiling this project's
routes, so every generated name - the routing table, the links type and a class per handler - is
declared twice, as CS0102 and CS0111 in obj/**/generated/**. A generator reaches this project
through a ProjectReference, or a PackageReference that is not a development dependency, unless
the reference says PrivateAssets="all". Add it to the one that brought the second generator.
```

The same marker HRDR006 reads for absence answers this one by being declared twice — it is
`partial` so that the second declaration merges rather than raising a `CS0101` that says nothing
about why there are two. The generators are named from the paths Roslyn gives generated files -
`<base>/<generator assembly>/<generator type>/<hint name>` - because the fix is on whichever
reference brought the second one rather than anywhere in the code. The assembly is the third
segment from the end: with `EmitCompilerGeneratedFiles` on, which the templates turn on, the base
is an absolute directory, and reading the first segment made both generators `Users` and reported
nothing, which is how this sat silent through the 0.20 trial.

### HRDR009 — more than one parameter binds from the request body

Two parameters that name no route token and are not interfaces, on one handler.

```
'EventController.Handle' reads 'counter' and 'reading' from the request body, and a request
carries one body. A parameter that names no route token and is not an interface binds from the
body: mark a service [FromServices] or type it as the interface it is registered against, and
bind a value with [FromQueryString], [FromHeader], [FromForm] or a route token.
```

A request carries one body, so the second parameter was dropped from the generated invocation, and
the build failed as a `CS7036` inside `obj/**/generated/**` naming neither the parameter nor the
convention that discarded it. That `CS7036` still appears beside this; this is the line that says
what it means. An error, with no `NoWarn`.

### HRDR010 — parameter binds from the body of a request that carries none

One body parameter on a `GET`, `HEAD`, `OPTIONS` or `TRACE` handler, where nothing else explains
how it got there.

```
Parameter 'reading' of 'EventController.Handle' is read from the request body, and a GET carries
none, so a request that sends no body is refused before the handler runs and the published
document gives the operation a body it should not have. Bind 'reading' with [FromQueryString] or
[FromHeader], mark it [FromServices] if it is a service, or suppress HRDR010 if this operation
deliberately reads a body from a GET.
```

HRDR005 reports the parameter a route token displaced and HRDR007 the one that is a service; this
is the remainder. A warning rather than an error, because a `GET` carrying a body is a thing some
APIs deliberately do, and `<NoWarn>HRDR010</NoWarn>` is how they say so. `DELETE` is not treated
as bodyless, for the reason HRDR005 gives.

### HRDR011 — handler answers with bytes and declares no content type

A handler answering with `byte[]` or `Stream` and carrying no `[Produces]`. It is reported at
the handler's name.

```
'ReportController.Report' answers with byte[] or Stream and carries no [Produces], so nothing says
what the bytes are. Answering with either means the handler writes its own response, and no
serializer is consulted - declare the media type with [Produces("application/pdf")] or answer with
a model.
```

Answering with either shape is the handler saying it controls its own serialization: the
pass-through writer is bound when the pipeline is composed and the response never reaches a
serializer. Nothing downstream can supply a media type for bytes, and nothing could infer one, so an
operation that declares none has no answer at all.

Answering with, not returning. `Response<byte[], NotFound>` puts bytes on the wire for its success
and a model for its refusal. Read off the return type this saw a model and said nothing, so the
shape that needed the declaration most was the one that never got it.

An error rather than a warning, and the difference from HRDR012 is what the build can know. This
fault is entirely inside the code that wrote it: no registration anywhere makes it correct. A
`string` is not one of these shapes — it has a JSON reading, which is what a handler declaring
nothing answers with.

### HRDR012 — nothing in this compilation produces a declared content type

An operation declaring a media type, returning a model, where nothing visible writes a model as
that media type.

```
'ReportController.Report' declares [Produces("text/csv")] and returns a model, and nothing here
writes a model as that media type. Register an IResponseSerializer declaring it, or return string,
byte[] or Stream and write the bytes yourself. A host that registers one makes this correct, which
is why it is a warning.
```

**A warning, deliberately.** A library declaring `text/csv` has no way to know whether its host will
register a CSV serializer, and a library that cannot compile without its host is not a library. The
entry point is the only place the full registration set exists, and that is where strictness could
be raised later if it earns it. `ContentTypeNotProducibleException` still answers the case that
reaches run time.

Two things are always producible and are never reported. A handler returning `string`, `byte[]` or
`Stream` writes its own bytes, so every media type it declares is producible whatever is registered.
And `application/json` is, because the framework registers a serializer for it and an application
replacing that one replaces it with another declaring the same media type.

A streamed handler is skipped: its media types are its framing's, and the streaming writer produces
both of them.

**A described operation gets it too**, from its own output in the spec generator, which reads only
the handlers and what the compilation can write. The candidates come from the contract's success and
failure media types, with a message that names the contract rather than `[Produces]`.
`application/problem+json` is producible for a failure, because the JSON serializers write it for a
status of 400 or above, and not for a success. A success the handler writes as text or bytes is not
a candidate, nor is `text/html` on a success, which a view writes and the view check covers. An
operation that negotiates nothing, which is a dispatch protocol such as `awsJson1_0`, is skipped:
its media type is the document's, and every response it sends is written by the default serializer.
The 0.41 trial found the gap: a contract had no such check, and a failure declared only as
`application/problem+json` built clean and answered 500.

## Validation

### HRDV001 — retired

It warned that a constraint attribute written on a handler's parameter was not compiled into a
validator. A constraint on a query, header, path, cookie, form or body parameter of a hand-written
handler is compiled into the handler's parameters validator now, read and resolved by the same
ValidationModules front end that reads one off a property, so a constraint that does not fit the
parameter's type is reported under that front end's own `VM` id, exactly as it would be on a
property. The id is not reused.

### HRDV006 — constraints are declared and nothing compiles them

A handler declares constraints, on a parameter or on a model it binds, and no validation generator
is compiling this assembly.

```
'OrderController.Create' declares constraints and nothing in this project compiles them into a
validator, so none of them is enforced. Reference the ValidationModules.SourceGenerator package,
or remove the constraint attributes if this assembly is not meant to enforce them.
```

The constraint attributes come from a package the application already references. Compiling them
into a validator is a second package, an analyzer, and referencing the first without the second
enforces nothing. Code-first is the silent form: the constraints simply never run. Specification-
first is the loud one, where the filter is attached against a validator nobody emitted and every
constrained operation answers a 500.

One report per assembly, naming the first handler alphabetically. The missing reference is a single
thing to fix, and forty constrained handlers would otherwise say the same sentence forty times.

A warning rather than an error: the constraints still describe the contract, the published document
still carries them, and an assembly that declares models for someone else to validate is a real
arrangement. `<NoWarn>HRDV006</NoWarn>` if that is what you are doing.

The question is answered by the same front end that would have compiled the constraints, rather
than by a scan for attribute names, so what the diagnostic counts as a constraint and what the
generator would have compiled cannot disagree.

### HRDV005 — a condition on a parameter constraint names a model member

`When` and `Unless` on a constraint name a bool property or method of the model the constraint
sits on, which the generated validator calls before checking. A handler parameter sits on no
model, so there is nothing for the name to resolve against.

```
'When' on [StringLength] for parameter 'id' names a member of the model the constraint sits
on, and a handler parameter sits on no model. Remove the condition, or move the constraint onto
a property of a model type where the member it names is declared.
```

An error, because a condition that is ignored is a constraint that runs when its author said it
should not. The other constraints on the same parameter are not compiled either while it stands;
the message is the whole fix.

### HRDV002, HRDV003 and HRDV004 — retired

`Hardened.Validation.SourceGenerator` reported them, and it is gone. Validators come from
`ValidationModules.SourceGenerator`, which reads rules classes as well as constraint attributes.
`HRDV002` reported two validators claiming one generated file. `HRDV003` reported `[Required]` on a
non-nullable value type, which ValidationModules reports as `VM1201`. `HRDV004` reported a member
whose type declares constraints and which has no `[ValidateNested]`, and ValidationModules has no
equivalent. The ids are not reused.

## Forms

### HRDW002 — handler binds both a form and a body

A handler binds a parameter with `[FromForm]` and another from the request body.

```
'SignInController.SignIn' binds 'username' with [FromForm] and 'credentials' from the request body.
There is one body and the two read it differently, so whichever runs second sees a consumed stream.
Bind the fields individually with [FromForm], or take the body as a model - not both.
```

There is one body, and a form and a deserializer read it differently. On a body that cannot be
rewound, whichever reads second gets nothing, so one of the two parameters comes back empty on a
handler that compiles and routes. An error: bind every field with `[FromForm]`, including as a
model, or take the whole body as one model.

### HRDW007 — form or query string model cannot be bound

A `[FromForm]` or `[FromQueryString]` parameter's type is a model, and the binder cannot construct
it from one field per member.

```
'SearchController.Find' binds 'search' from the form one field per member, but its member
'Address' is a 'Shop.Address', and a field carries a value rather than an object.
```

The message names one of these:

- A member is an object, or a collection of objects. Fields are flat, and dotted names are not read.
- The parameter is nullable. The model is constructed whether or not any field was sent, so it is
  never null.
- The attribute names a field. A model's fields are named by its members.
- An `init` or `required` member has an initializer. Such a member can only be set in the object
  initializer, which cannot leave it out when its field is absent, so the initializer's value would
  be replaced.
- A query string model has a file member. Only a multipart form carries a file.
- The type has no public constructor, or has several and none is marked `[JsonConstructor]`.
- The type has no constructor parameters and no settable properties.

Before this diagnostic, such a parameter compiled, bound as one field named after the parameter, and
answered 400 to every request. The binder still emits that reading, so the build fails on this
error alone.

### HRDW008 — a file is bound from somewhere other than the form

An `IFormFile`, or a collection of them, is bound by anything but `[FromForm]`. It is reported at
the parameter.

```
'UploadController.Upload' binds 'file', a file, from the container. A file only arrives as a part
of a multipart form, so bind it with [FromForm].
```

With no attribute, `IFormFile` is an interface and is taken for a service, which the container does
not have. With `[FromBody]` the JSON deserializer is asked to build one, and with
`[FromQueryString]`, `[FromHeader]` or `[FromCookie]` the string converter is asked to read one from
text. Each compiles and refuses every request. A custom binding attribute is not reported, since
reading a file is something one can be written to do.

## Compression

### HRDW003 — handler declares `[Compress]` more than once

A handler carries two compress declarations: one on the method and one on its class, or `[Compress]`
beside `[Compress<T>]` on the same element. The compiler refuses two of the same form on one
element, but cannot see across the class and the method, and the two forms are different attribute
types.

```
'PetsController.List' carries 2 [Compress] declarations - on the method and on its class, or
both [Compress] and [Compress<T>]. One declaration decides how an operation is compressed, so
remove the others.
```

Both declarations reach the handler's metadata. At run time the method's filter wraps the body
first and the class's finds it already wrapped and stands down, so the method's declaration wins
silently, which is behaviour nobody reading the class can see. Keep the one that says what you
meant: a class-level `[Compress]` for the default rule over every operation, or the method's
`[Compress<T>]` where one operation needs its own predicate.

An error, with no `NoWarn`. Removing one declaration is the whole fix.

## Streaming

### HRDW004 — `[ServerSentEvents]` on a handler that does not stream

A handler carries `[ServerSentEvents]` and returns something other than `IAsyncEnumerable<T>`.

```
'FeedController.Latest' carries [ServerSentEvents] but does not return IAsyncEnumerable<T>, so
there is no stream to frame and the response is buffered and serialized as JSON. Return
IAsyncEnumerable<T> to stream it as text/event-stream, or remove the attribute.
```

The attribute names a framing for a stream. On a handler with no stream the generator emits an
ordinary buffered handler and ignores the framing, so the response would be JSON and the document
would describe it as JSON, while the author believed they had written an event stream.

An error, with no `NoWarn`. Either return `IAsyncEnumerable<T>` or remove the attribute.

## Caching

### HRDW005 — response caching is declared and no store is registered

A handler carries `[CacheResponse]` and the application applies no module that registers an
`IResponseCacheStore`.

```
'CatalogController.Catalog' declares [CacheResponse] and this application registers no response
cache store, so every request to it answers an error. Add the Hardened.Requests.Caching.Memory
package and [HardenedMemoryResponseCache] to the module, or register an IResponseCacheStore
yourself and suppress HRDW005.
```

The attribute alone does nothing. The store ships in its own package, and an application declaring
one without the other builds clean and answers `ResponseCacheStoreMissingException` on every cached
route. Every arm of the 0.19 trial made this mistake and found out from a request.

One report per assembly however many handlers declare caching, naming each of them: the missing
store is a single mistake, and a report each would say the same thing several times.

A **warning**, unlike the two above. The check reads the entry point's module attributes, which is
where `[HardenedMemoryResponseCache]` goes; a store registered by hand inside `ConfigureServices` is
a legitimate arrangement and invisible to it. `<NoWarn>HRDW005</NoWarn>` if that is what you are
doing.

Asked of the application, which is the compilation whose entry point applies a web runtime -
`[KestrelRuntime]`, `[AspNetCoreRuntime]` or `[LambdaWebModule]`. The template splits an
application into a library that declares the handlers and a host that applies the runtime, and the
store goes beside the runtime; asked of the library, this warned whatever the host registered. A
library compilation now says nothing, and the host is handed the cached handlers of every module it
imports, read from their metadata, so the report names a library's handlers from the host that
forgot the store. Putting the store on the library module instead is also fine, and is what makes
the store visible to a test project that boots the library - see `docs/response-caching.md`; a
host importing such a library is told nothing, since the store arrives with the import.

Reported by both routing tables. The described one never called the shared report, so a
specification-first application whose `[Handler]` implementation declared `[CacheResponse]` was
told nothing and found out from a request.

### HRDW009 — a `VaryByQuery` key names no query key the operation binds

A `[CacheResponse<VaryByQuery>]` key that none of the operation's parameters binds. The query keys
an operation binds are its query parameters and the members of a model it binds from the query
string, by their wire names. A contract's query parameters count the same way.

```
'ProductsController.List' keys its cached response on the query key 'cursr', which none of its
parameters binds, so requests that differ in a key it does bind can get the same entry. The query
keys it binds are 'category', 'cursor'. [CacheResponse<VaryByQuery>] with no keys varies on all of
them.
```

The strategy reads only the keys it names, so a misspelt key reads an empty value on every request
and the key it was meant to be is left out. The 0.41 trial's catalogue keyed on `cursr`, built clean,
and served the first page for the second until the entry expired.

A **warning**, because a handler can read a query value it does not bind through the request
itself, and key on it on purpose. A key is checked when it is a constant string, such as a
literal or a `const`. Reported per handler by both front ends, from the same code.

## Timeouts

### HRDW006 — `[Timeout]` declares no budget

A `[Timeout]` reaching a handler - on the operation, its class or its assembly - whose
`Milliseconds` is zero or less.

```
'RatesController.Read' is bounded by a [Timeout] declaring 0 milliseconds, on the operation, its
class or its assembly. A budget has to be greater than zero; a handler that should not be bounded
declares no timeout instead. The runtime refuses this on the first request, and the document would
publish x-hardened-timeout: 0.
```

The runtime already refuses it, as the handler's chain is composed, naming the handler and the
rung - but that is the first request, answered 500, and the document export runs ahead of it. An
error, with no `NoWarn`: there is no reading of zero that means anything else.

## Other diagnostics

| Id | Meaning |
|---|---|
| `HOAG001` | Error while generating the routing table. |
| `HOAG002` | The description could not be parsed; the build task's message is passed through. |
| `HOAG010` | A handler was skipped because a parameter type did not resolve. Other handlers are unaffected. |
| `HOAG020` | An operation declares a markup content type but names no view to render it. |
| `HRDR0xx`, `HRDV0xx`, `HRDW0xx` | Runtime, validation and web generators. The ones with an entry have a section above. |
| `HRDAZ001`–`HRDAZ004`, `HRDAZ010` | The Azure Functions generator and the runtime package's build check; see below. |
| `HRDT001` | The testing package's build check; see below. |
| `HRDOA001` | `<HardenedOpenApiVersion>` is not 3.0.0, 3.1.0 or 3.2.0. |
| `HRDOA002` | Warning. A streamed response under a document version with no `itemSchema`; the operation is described as an array of the item under `schema`, so a client generated from the document reads a list rather than a stream. |
| `HRDOA003` | Warning. `[Enable<OpenApiDocumentPublishing>]` sits on a module declaring no routes, so the document is empty. |
| `HRDOA004` | Two handlers declare the same `[Operation]` id. An operationId names one operation, so give each handler its own. |
| `HRDOA005` | Warning. Two different types are published under one component name, so whichever is written last describes both. Rename one of the types. |
| `HRDOA006` | A `[ConvertsTo<T>]` declaration is not read: its class does not implement `IExceptionToModelConverter`, its status is below 400, or its `ContentType` is neither `application/json` nor `application/problem+json`. The document describes the framework's body at that status. [Change the body](/guide/validation#change-the-body) covers the attribute. |
| `HRDOA007` | Two `[ConvertsTo<T>]` declarations name one status. One converter answers a request, so the document describes neither and keeps the framework's body. Keep one declaration for the status. |
| `HRDOA018`, `019`, `028`–`030` | The document export, reported under the code-first prefix. The numbers mean the same under `HOAT` and `HSMT`; see below. |

## Azure Functions (HRDAZ)

The Azure Functions generator writes one `[Function]` per source, the metadata provider the host
indexes and the executor it invokes, from the handlers' triggers and the adapter build properties;
see [Application types](/design/azure/application-types). Four things can go wrong between a
trigger and a function, and each has a code. All four are errors, because each means the host
would index something other than what the handlers declare.

### HRDAZ001 — no Azure binding exists for this trigger

Handlers use a trigger, the adapter build property for it is bound, and the generator's binding
table has no row for that trigger. Nothing is generated for those handlers, and the host would
never invoke them. The message names the trigger and the property. This is the generator's own
gap rather than a missing package, which is `HRDF001` from the library generator; it exists so a
new trigger added to `Hardened.Functions.Runtime` fails the Azure build until the table has a row.

### HRDAZ002 — two handlers produce the same function name

A function's name is the family's prefix and the source with every character the host does not
allow replaced by an underscore, so `[Queue("orders-new")]` and `[Queue("orders_new")]` are both
`Queue_orders_new`, and the host refuses an app with two functions of one name. The message names
both handlers and the function. Rename one source.

### HRDAZ003 — a binding needs a setting the module did not supply

A topic is read through a subscription and a container lives in a database, and the neutral
trigger has no slot for either, so the binding reads it off the adapter module written on the
application: `Subscription` on `[ServiceBusModule]`, `Database` on `[CosmosDbModule]`. The
message names the trigger, the property and the attribute to write beside `[HardenedModule]`. The
optional settings, such as `Connection`, never raise this; a binding without them takes the
extension's default. The retry policy on `[EventHubsModule]` and `[CosmosDbModule]` is the one
optional pair that does: `RetryCount` without `RetryDelay`, or the reverse, is half a policy the
host cannot apply, and the missing half is named.

### HRDAZ004 — a module setting has to be a literal

The generated function carries the setting twice: as text in the shim's attribute, which the
Worker SDK's build task reads, and as a value in the provider's JSON, which the host indexes.
The second needs the value at build, so `Subscription = Names.Subscription` cannot be written
into it. The message names the property and the expression. Write a string literal, an integer
literal for `RetryCount`, or `true` or `false` for `ReportsItemFailures`.

### HRDAZ010 — the executable does not reference the Worker SDK

Raised by `Hardened.Azure.Functions.Runtime`'s targets rather than by the generator. An
executable that references the runtime package and not `Microsoft.Azure.Functions.Worker.Sdk`
builds, but nothing writes `worker.config.json`, `functions.metadata` or the host's extensions,
so the host starts no worker and indexes nothing. The runtime package does not reference the Sdk
itself, because the Sdk is a build-time package the application has to own.

## Testing (HRDT)

### HRDT001 — a test project references no runner package

Raised by `Hardened.Shared.Testing`'s targets rather than by a generator. The test attribute
ships in a runner package: `[VerifyTest]` in `VerificationGlue.Tests`, and `[ModuleTest]` in the
DependencyModules runner packages, `DependencyModules.xUnit`, `DependencyModules.xUnit4` and
`DependencyModules.NUnit`. The neutral package holds the entry point attribute, `ITestContext` and
the logger that writes to the test's output. A project without a runner package gets one `CS0246`
per test method — forty across four projects in the migration that split the runner out, all
saying the same thing and none of them saying which package to add.

A direct `PackageReference` to any of the four satisfies the check.

A warning, because referencing the neutral package without writing a test attribute is
legitimate.

## Description build tasks (HOAT, HSMT)

The two description front ends share one task shell, one packaged-targets layout and one
model-diagnostics pass. Their codes share one numbering: a number means the same thing under
`HOAT` (OpenAPI) as under `HSMT` (Smithy), and a finding is always reported under the prefix of
the front end that read the document. Numbers that exist for one front end only leave a gap in
the other.

| Number | Meaning |
|---|---|
| `001` | The description file does not exist. |
| `002` | The description could not be parsed; the reader's reasons are included. |
| `003` | The description was declared as the wrong item kind. `HOAT003`: a spec left in `AdditionalFiles`, which the generator no longer reads. `HSMT003`: a `.smithy` IDL file pointed at `HardenedSmithyAst`, which takes a JSON AST. |
| `004` | A model or generated source the extract step should have written is missing. Delete the model directory and rebuild. |
| `005` | The targets file was imported before the specs were declared, so no generated source reached the compilation. Move the `<Import>` below the item group. |
| `006` | Warning. The reader parsed the document and had something to say about it, including what a degraded trait promises that the code does not enforce. Under `HSMT`, this is also where a shape with no exact C# type is reported - `BigDecimal` becomes `decimal`, `BigInteger` becomes `long` - once per member, naming it. A member that meant the narrowing says so with `@narrowed`, and is not reported; see below. |
| `007` | A slice selected no operations, so nothing would be generated. |
| `008` | Warning. A slice removed a schema that is still referenced; the reference degrades to `JsonElement`. |
| `009` | Warning. The spec is sliced but its document is embedded whole, so the served description claims operations the application does not implement. |
| `010`–`014` | The Smithy CLI task; `HSMT` only. See below. |
| `015` | `HSMT` only. The model declares more than one `PublishUrl` or `UiUrl`. One model is one service at one address. |
| `016` | `UiUrl` without `PublishUrl`, so the page would have no document to render. |
| `017` | `SourceUrl` without `EmbedDocument`, so there is no source to serve. |
| `020`–`024` | The shared model-diagnostics pass. See below. |
| `026` | Warning. `$(HardenedResponseModel)` is `Standard`, the throws mode's name before 0.19.0. The mode selected is unchanged; write `Throws`. Reported once per project. |
| `027` | The description references something it does not declare. Part of the model-diagnostics pass; see below. |
| `018`, `019`, `028`–`031` | The document export, which the three generator packages share. See below. |
| `032` | Warning. `nullable` declared under a banner that removed the keyword. Part of the model-diagnostics pass; see below. |
| `033` | A member the keyed MessagePack serializer has no index for, or two members sharing one. Part of the model-diagnostics pass; see below. |
| `034` | Warning. A `oneOf` under a MessagePack serializer, which does not carry one. Part of the model-diagnostics pass; see below. |
| `035` | `HSMT` only. A committed AST's `@paginated` names a member the operation does not have, or one of the wrong type. Part of the model-diagnostics pass; see below. |
| `036` | Two descriptions of one project declare a schema of one name, and the two declarations differ. The message names the schema and both files. Every description of a project generates into one models namespace, so the first file to declare a schema writes its type and a later file that declares it alike uses that type. Declare it alike in both, or rename it in one. A union that one file streams and the other does not counts as different, because a streamed union is generated with an event form. A named response is held to the same rule: two descriptions that generate one exception or case type name from different declarations are `036`, and the message names the response, the type and both files. The later file is not generated. |
| `037` | `HOAT` only. A `$ref` to another file does not resolve. Part of the model-diagnostics pass; see below. |
| `038` | Warning, `HOAT` only. The description names another file through `$ref` and is embedded, so `SourceUrl` serves text that refers to a file the application does not serve. The document at `PublishUrl` is generated from the model, which holds the components the reference named. Turn `EmbedDocument` off on the item. |
| `039` | Warning. A body declared at the validation status with no member to carry the field errors. Part of the model-diagnostics pass; see below. |
| `040` | Warning, `HOAT` only. An `itemSchema` generates no stream. Part of the model-diagnostics pass; see below. |

### The Smithy CLI task (HSMT010–HSMT014)

| Id | Meaning |
|---|---|
| `HSMT010` | The Smithy CLI was not found. Install it, set `$(HardenedSmithyCliPath)`, or commit an AST and point `@(HardenedSmithyAst)` at it. |
| `HSMT011` | The CLI is not the pinned version. A warning locally by design, and an error under the pin, because a different CLI can produce a different AST from identical sources. |
| `HSMT012` | The CLI refused the model. One error per finding, at the file, line and column the CLI named; a report that does not parse is passed through whole. |
| `HSMT013` | Warning. What the CLI said without failing, with the same per-finding attribution. |
| `HSMT014` | The CLI exited cleanly but wrote no AST. Unlike `HSMT012`, the fix is not in a `.smithy` file. |

### HSMT006 and the narrowed shapes

`BigDecimal` and `BigInteger` have no exact C# type. `BigDecimal` becomes `decimal`, which is exact
and holds 28 significant digits rather than arbitrarily many; `BigInteger` becomes `long`. Both are
reported once per member, naming it, whether the member targets the prelude shape or a named shape
of that type.

A model that reached for `BigDecimal` to get exactness rather than range has arrived, and the
warning is noise on every build. Say so in the model:

```smithy
use hardened.api#narrowed

structure Charge {
    @narrowed
    amount: BigDecimal
}
```

Or once on a shape every such member targets:

```smithy
@narrowed
bigDecimal Usd
```

`<NoWarn>HSMT006</NoWarn>` is the blunt alternative and silences the members that *did* lose
something, which is why the trait exists.

### The document export (018, 019, 028–031)

`<HardenedOpenApiOutput>` writes the OpenAPI document an assembly serves to a file after the
compile, read out of the compiled assembly by the `Hardened.OpenApiDocument.BuildTask` task that all
three generator packages carry. The task reports under the prefix of the front end that wrote the
document - `HRDOA` for code-first, `HOAT` for OpenAPI-first, `HSMT` for Smithy - and a number means
the same thing under each. `018` and `019` are the next free numbers in the shared range; `028`
onward follows the model-diagnostics pass, since `025` is retired and stays so.

| Number | Meaning |
|---|---|
| `018` | The property is set and the assembly carries no served document, or carries one the export cannot read. Code-first, the module that declares the routes lacks `[Enable<OpenApiDocumentPublishing>]`; add it, or remove the property. Spec-first, the generator did not run over the model, which `004` and `005` describe. A getter the export cannot read names the entry point and what was wrong with the body; that is a compiler lowering the export does not know, and the message names the fallback. |
| `019` | The project declares more than one served document - two modules enabling publishing in one compilation - and one output path cannot express both. Keep one, or move the other to a project of its own. |
| `028` | The output path's extension names no format. Use `.json` for indented JSON, or `.yaml` or `.yml` for YAML. |
| `029` | `<HardenedOpenApiOutputVersion>` is not `3.0.0` or `3.1.0`. Remove it to write the version the application serves. |
| `030` | Warning. The file was lowered to a version with no `itemSchema`, and the named operation streams its response; the file keeps the item type as an array under `schema`, so a client generated from it reads a list rather than a stream. Remove `<HardenedOpenApiOutputVersion>` to export the 3.2 document the application serves. Once per operation. |
| `031` | Warning. The served document puts more than one operation at the named path under the same method, so the file repeats a key OpenAPI cannot tell apart: readers refuse it and no client can be generated from it. Once per path. |

```
<HardenedOpenApiOutput> is set to 'openapi/Todos.json', but Todos.dll carries no served OpenAPI
document. The document is written only for a module that enables publishing, and the export reads
that one copy. Add [Enable<OpenApiDocumentPublishing>] to the module that declares the routes, or
remove the property.
```

#### 031 - two operations at one method and path

```
The served document puts more than one operation at '/' under the same method, so the exported
file repeats a key that OpenAPI has no way to tell apart. Readers refuse it and no client can be
generated from it.
```

What an RPC protocol looks like in OpenAPI. `awsJson1_0` and `awsJson1_1` put every operation at
`POST /` and dispatch on `X-Amz-Target`, so a service speaking one has as many `post` keys under
`/` as it has operations. OpenAPI's Path Item is a map keyed by method, so it can hold one.

**The service is unaffected.** Those protocols are supported and cost less to serve than
`restJson1` - dispatch is an exact-match switch rather than a route tree. What cannot be done is
describe them in OpenAPI, and the export carries the model faithfully rather than inventing paths
the service does not serve. A document with synthetic `POST /Bank.GetBalance` keys would generate
a client that calls URLs answering 404.

A model that wants a generated client gives each operation its own method and path with `@http`,
which is what `restJson1` uses. Where the protocol is the point, `<NoWarn>` the code and treat the
file as a record of what is served rather than as generator input.

A warning rather than an error, because the input is not wrong the way `028` and `029` are and the
file is worth having for a diff or an archive. Under `ContinuousIntegrationBuild` it fails the
build like every other warning here.

The export writes what the server serves - the normalised document, never the source contract -
and what it writes does not change the served document: a `.yaml` file at 3.0.0 leaves
`/openapi.json` the compact 3.2 JSON it always was. Lowering to 3.0.0 also rewrites the two
spellings a 3.0 reader refuses, a numeric `exclusiveMinimum` and a `type` array with `"null"`,
the way the generator itself writes them under a 3.0 banner.

### The template's own codes (HTPL)

The `hardened-web` template's project files carry three checks of their own, in the shape of
`HSMT010` and `HSMT011`.

| Id | Meaning |
|---|---|
| `HTPL001` | `--host aws-lambda` with `--response-model union`: the union model needs net11.0 and the Lambda managed runtime is net8.0. Regenerate with `--response-model response`. |
| `HTPL002` | The Kiota tool could not be restored, so the client cannot be generated. The pin is in `.config/dotnet-tools.json`; a fresh machine needs network for the first restore, and two builds restoring at once on one machine can fail it. |
| `HTPL003` | The Kiota tool and `Microsoft.Kiota.Bundle` disagree. The tool version in `.config/dotnet-tools.json` and `KiotaBundleVersion` in `Directory.Packages.props` move together; the message names both versions and both files. |
| `HTPL004` | The Refitter tool could not be restored, so the client cannot be generated (`--client refit`). The pin is in `.config/dotnet-tools.json`; a fresh machine needs network for the first restore, and two builds restoring at once on one machine can fail it. There is no counterpart to `HTPL003` for the Refit pair, because Refitter does not report the Refit version it writes for. |

### The model-diagnostics pass (020–027, 032–035, 037, 039)

Problems any description can state that would generate C# which does not compile, found before
anything is emitted so they are reported against the document rather than as compiler errors in a
generated file.

| Number | Meaning |
|---|---|
| `020` | Warning. A schema declares a property named like the schema itself, which C# forbids (CS0542). The member is renamed; the wire name is unchanged. |
| `021` | Warning. Two schemas generate one C# type name. Resolved automatically; rename one in the document to choose the names yourself. |
| `022` | Warning. A `oneOf` with no discriminator whose branches cannot all be told apart by shape. Payloads are matched by parsing into each branch; declare a discriminator to decide it in the document. |
| `023` | An `enum` declaring both string and numeric values, which no C# enum can carry. Declare one kind. |
| `024` | Warning. A declared keyword or trait the generator does not enforce, named with a representative location. Remove it, or enforce the rule in the handler. |
| `026` | Warning. A path template names a token the operation declares no path parameter for. The route matches and the value is discarded. |
| `027` | A reference to something the description does not declare. |
| `032` | Warning. `nullable` written under a 3.1 or later banner, which removed the keyword. The reader does not read it, so the member generates non-null and a null the service sends fails to deserialize. Write `type: [<type>, "null"]`. |
| `033` | A member the keyed MessagePack serializer has no index for, or two members sharing one. |
| `034` | Warning. A `oneOf` under a MessagePack serializer, which does not carry one. |
| `035` | A `@paginated` setting names a member the operation does not have, or one whose target the trait does not allow. The rules are the ones the Smithy CLI reports as errors, and the CLI refuses the same models, so only a committed AST reaches this. |
| `037` | A `$ref` to another file does not resolve. The file is not a `HardenedOpenApiSpec` of the project, the file does not declare the component, or the component differs from one of that name the referencing description declares. The message names the file and the component. A reference into another file that does resolve is copied into the referencing description before the parser reads it; see below. |
| `039` | Warning. The body an operation declares at its validation status, 400 or the 422 it declares, has no member to carry the field errors: no `errors` array or map, no `detail` string, and no `message` on a Smithy `@error` shape. A validation failure answers with that body, so it carries the status alone and the field errors are only in the request log. Reported once per schema and status, naming the operations. An operation with no parameter and no body is not named, and neither is a body the build cannot fill, because its operations answer `RequestValidationError`. Declare an `errors` member or a `detail` on the schema; [Validation](/guide/validation#the-failure-response) lists the shapes each takes. |
| `040` | Warning, `HOAT` only. An `itemSchema` generates no stream, so the operation's method does not return the stream the description promises. The message names the operation, the media type and the reason. A stream is generated from the media type the method returns, on the lowest declared 2xx status, where its `itemSchema` is a `$ref` to an object, an enum or a `oneOf` component, or is itself a `oneOf` or `anyOf` of `$ref`s. Under `text/event-stream` it may instead describe whole events: an object whose `data` has a `contentSchema`, or a choice of them. Every other `itemSchema` is reported: one written inline, one that names an array, a map or a primitive, one on another status, and one beside the media type the method returns. A whole event is reported where its `contentSchema` is not a `$ref` to a component schema, its `contentMediaType` is not JSON, its `data` has a `contentEncoding`, or its `const` is not a string of one line. A choice is reported where it mixes whole events with plain payloads, and where two events carry one data type and one of them has no `const`. `HRDR012` is not also reported for that media type. Move an inline schema to `components/schemas` and reference it. An operation with `x-hardened-raw-bytes` is not reported, because its handler writes the body. |

`028`–`031` were taken by the document export before this pass needed another number, which is
why its finders after `027` start at `032`.

`025` is retired. It rejected two error responses at one status on one operation, and a valid
Smithy model says that routinely — two `@error("client")` shapes both default to 400. The reason it
had to be reported was that the case type was named for the operation and the status, so the two
generated one record twice. A declared error is now named for the error, or binds to a shipped
wrapper over the payload it carries, and two shapes at one status are two types either way. Nothing
replaces it; a model that used to be rejected now builds.

#### 026 — a path token no parameter declares

```
'GET /pets/{petId}/notes/{noteId}' declares '{noteId}' and the operation declares no path
parameter of that name. The route still matches and the value is discarded, so the handler
cannot read the segment that chose the resource. Declare the parameter, or take the token out
of the path.
```

OpenAPI requires every template expression in a path to have a matching path parameter, and Smithy's
`@http` uri the same. A description that breaks the rule builds clean and produces three things that
disagree about one segment: the route table registers the token, so `/pets/1/notes/5` still matches;
the service interface omits it, so the handler cannot read the value; and the generated link method
takes it, because a token that binds nothing still needs a value to be linkable at all.

A warning. The generator has an answer — match the token and discard its value — and a description
fetched from elsewhere is not always the author's to correct.

A parameter whose name differs from the token only in case is named in the message. Path parameters
match by exact name, so it declares nothing, and a case-only difference is never what anyone meant.
`HRDR005` is the code-first half of the same mistake; it is reported from a generator the
specification-first front ends do not run, which is why this exists separately.

#### 027 — a reference to something the description does not declare

```
'GET /events (200)' references '#/components/schemas/DoesNotExist', which the description
does not declare. Nothing is generated for it, so the member it types would be absent and a
response body would be dropped. Declare the schema, or point the reference at one that exists.
```

Fatal, unlike everything else in the block, because there is no answer to fall back on. A dangling
`$ref` in a response degraded the success case to a bodyless one, so a handler written against the
generated interface compiled and answered 200 with an empty body; the only errors were CS0246s a
hop away in application code that happened to name the missing model.

One report per place the reference is made — a document referencing a schema it dropped usually
does so from several, and each is a separate edit. The operation's flat response fields mirror its
primary success, so those count as one place rather than two.

Under `HSMT` this covers a target the model references and does not declare: an operation a service
binds, an operation's input or output, a member's target, and an error shape bound to an operation.
The Smithy CLI refuses all of these before the parser sees them, so only a committed AST reaches it.

**What it does not catch.** A `$ref` on a schema property is resolved by the reader before this
parser sees it, and an unresolvable one is discarded there — the property arrives with no reference,
no type and no shape, and becomes `JsonElement`. Nothing in the object model records that the
reference was ever made, and the reader reports nothing either. Catching that needs the raw
document rather than the object model.

#### 037 — a reference into another file that does not resolve

```
'/src/Api/contracts/drafts.yaml' references 'shared.yaml#/components/schemas/Refusal', and
'/src/Api/contracts/shared.yaml' declares no schema 'Refusal'.
```

`ProjectDocuments`, in the OpenAPI front end, reads the raw document before the parser does. Each
component that a `$ref` names in another `HardenedOpenApiSpec` of the project is copied into the
referencing document's own `components`, with what it references in turn, and the `$ref` becomes the
local `#/components/<kind>/<name>`. The parser then reads an ordinary self-contained document. The
copy is parsed from the same text as the file that declares it, so `036`'s comparison finds the two
alike and the type is written once.

Because this works on the raw document, it also catches the property reference that `027` cannot.
A `$ref` to a file the project does not name is reported here rather than dropped by the reader.
With `HardenedOpenApiLoadExternalRefs` on, such a reference is left for the reader to follow.

A response is copied the same way. A named response generates an exception, a case type and an
`AsException()` factory in each file that uses it. `SharedSchemas` claims those by type name, so
the first file writes them and a later file that declares the response alike uses them. This holds
whether the later file copied the response in or declares it itself. A later file that generates a
type of the same name from a different declaration is `036`.

### Renumbered in 0.18

Codes moved so that every number has one meaning per prefix, and so findings from a Smithy model
stop being reported as `HOAT`. If a `NoWarn` or a suppression names an old code, update it:
`HOAT003`→`HOAT020`, `HOAT005`→`HOAT021`, `HOAT010`→`HOAT022`, `HOAT011`→`HOAT023`,
`HOAT013`→`HOAT024`, `HSPEC010`→`025` under the front end's prefix, `010`→`016` and `011`→`017`
under both prefixes for the publish checks, the silent-success `HSMT012`→`HSMT014`, and the
multiple-`PublishUrl` `HSMT012`→`HSMT015`. The targets-layout `003`/`004`/`005` and the CLI codes
`HSMT010`/`HSMT011` kept their numbers.

## Content negotiation

Not a diagnostic, but the other thing a service states once rather than per operation.

An operation says what it produces — the `content:` keys of its success response, or
`[Produces("text/plain", "text/csv")]` on a hand-written handler. An operation naming one media type
answers with it and does not read `Accept` at all. For an operation naming several, a request
carrying no `Accept`, or `*/*`, is answered with the first of them, and a request naming media types
gets its own preference order honoured within the set.

What happens when a client's `Accept` shares nothing with that set is one answer for the whole
service:

```yaml
x-hardened-content-negotiation: lenient   # at the document root
```

```csharp
[ContentNegotiation(ContentNegotiationMode.Lenient)]   // on the entry point
```

`Strict` is the default and answers 406 with a body naming what the operation produces. `Lenient`
serializes with the default serializer anyway, which is what the framework did before this existed.

It is one setting for the whole service, not per operation, and it is not derived from the document.

An operation that declares nothing negotiates as before: every registered serializer is a
candidate.
