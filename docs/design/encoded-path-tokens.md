# Encoded path tokens

A route token's value is the client's text for it, percent-decoded once. `a%2Fb` binds `a/b` and
`a%252Fb` binds `a%2Fb`. A catch-all keeps `%2F` as written. A `length`, `minlength`, `maxlength`
or custom constraint is tested before the final decode. `docs/guide/routing.md` states this for a
reader, under "A slash or a percent sign in a token", with a row per host. This note holds what that
table rests on: what was measured, where each cloud claim comes from, and what nobody has measured.
It came out of #649 and pull requests #654 to #657.

**`Path` cannot carry the rule.** Kestrel decodes every escape in the path except `%2F`, because a
decoded slash would change the number of segments. `%25` is decoded, so `a%2Fb` and `a%252Fb` reach
the pipeline as the same `Path`, `/one/a%2Fb`. Only the request target tells them apart, and
`KnownTransportKeys.RequestTargetPath` (`hardened.request.target_path`) carries it, query removed and
nothing decoded. A transport that has no record of the target answers null, and the token keeps the
value the match bound from `Path`.

## Kestrel 8.0.31, measured

Measured on 2026-12-01, on macOS arm64, against `Microsoft.AspNetCore.App` 8.0.31. Both processes
loaded that runtime, checked with `lsof`. `Hardened.IntegrationTests.Kestrel.SUT` serves the Kestrel
host and `/echo/path/{id}`. `Hardened.IntegrationTests.WebApp.SUT` serves the ASP.NET Core host, with
`/notices/{id}/dismiss`, `/notices/{id}.json` and `/binding/files/{*path}`. Each ran from its net8.0
build output, and each request went out with `curl --path-as-is`.

| Sent | Kestrel host, `{id}` | ASP.NET Core host, `{id}` in `/notices/{id}/dismiss` |
|---|---|---|
| `a%20b` | `a b` | |
| `caf%C3%A9` | `café` | `café` |
| `a%2Fb` | `a/b` | `a/b` |
| `a%2fb` | `a/b` | |
| `a%252Fb` | `a%2Fb` | `a%2Fb` |
| `a%25b` | `a%b` | `a%b` |
| `a%2525b` | `a%25b` | |
| `a%zz` | `a%zz` | `a%zz` |
| `a%5Cb` | `a\b` | |

On the ASP.NET Core host, `/notices/a%2Fb.json` binds `a/b` and `/notices/a%252Fb.json` binds
`a%2Fb`, so a token that shares its segment with a literal follows the rule. The catch-all
`/binding/files/{*path}` binds `a%2Fb/c` for `a%2Fb/c`, `a%2Fb` for `a%252Fb`, and `a/b` for `a/b`.
`/notices/x/../a%2Fb/dismiss` binds `a%2Fb`: Kestrel removed the dot segments, the target no longer
decodes to `Path`, and the token keeps the value the match bound.

What Kestrel puts in `Path` is held by `EncodedPathOverASocketTests` in
`Hardened.Web.Kestrel.Runtime.Tests`. That project runs on the test framework, `net10.0`, so its rows
are Kestrel 10's. They agree with the table above. The same test found that Kestrel decodes `%2F` as
well in an absolute-form target, `GET http://host/a%2Fb`, so `Path` already holds the separator there
and there is nothing to re-read.

`EncodedTokenTests` in `Hardened.Web.Runtime.Tests` and in `Hardened.IntegrationTests.WebApp.SUT.Tests`
hold the rule, the fallbacks and the constraint cases on every build.

## The cloud front doors, and the source for each

**AWS.** AWS documents none of this. The captures attached to hotsock/voker pull request 8
(September 2026) show a function URL, a REST API and an Application Load Balancer delivering the
path as the client sent it, and an HTTP API on payload format 2.0 delivering `rawPath` decoded. An
HTTP API decodes twice: `%252F` arrives as `/`, and `percent%25done` is refused with a 400 before the
function runs. `HttpApiPath` in `Hardened.Aws.Lambda.Testing` is fitted to those captures, and its
class comment names the three parts that are guesses. An HTTP API on payload format 1.0 has no
capture. It is treated as encoded because AWS's Lambda Test Tool sends it encoded.
`LambdaHttpTransportInfo` answers `RequestTargetPath` for a function URL and null for an HTTP API
on 2.0. `LambdaProxyTransportInfo` answers it for a REST API, a load balancer and a 1.0 HTTP API.

**Azure Functions.** Two layers lose the target. The Functions host builds the URL it hands the
worker from ASP.NET Core's `Request.Path`, which Kestrel has decoded, and matches the route values
against that path (azure-functions-host, `GrpcMessageConversionExtensions` and
`FunctionInvocationMiddleware`). The worker receives nothing that holds the path as sent, so
`HttpFunctionRequest`'s transport answers null. In front of the host, App Service's front end is
reported to turn `%2F` into `/`. azure-functions-host issue 9290, "Routing fails if parameters
contains slash", is still open. Pull request 9402 proposed an opt-in middleware, behind the
`WEBSITE_RESTORE_RAW_REQUEST_PATH` app setting, that restored the path from `X-Waws-Unencoded-Url`.
It was closed without being merged. Its description quotes App Service staff from dotnet/aspnetcore
issues 40532 and 44461: the front end canonicalises the URL by design, and that header holds the
bytes as they were received.

**Google Cloud Run.** Cloud Run's known-issues page
(<https://cloud.google.com/run/docs/known-issues>) says that Cloud Run decodes some encoded
characters in a service's URL before they reach the container, and gives `%41` becoming `A` as the
example. It does not list which. Decoding an unreserved character does not change what a token
binds, because Kestrel would have decoded it too. Cloud Functions 2nd gen runs on Cloud Run, and
`CloudFunctionHost` builds a `FeatureExecutionContext` from the Functions Framework's Kestrel, so it
has the same transport and the same front door.

## Unmeasured

- An API Gateway HTTP API on payload format 1.0. No capture exists. The guide says the rule is
  expected to hold there.
- `%2F` and `%25` in a Cloud Run path, and so in a Cloud Functions path. If Cloud Run decodes `%2F`,
  the row becomes the HTTP API's: a `/` the client escaped arrives as a separator.
- Dot segments on a REST API and on an Application Load Balancer. The captures do not show whether
  either removes `.` and `..`, or `%2E%2E`. Static content refuses a path that resolves outside its
  directory either way, and `StaticContentTraversalTests` holds that.
- `X-Waws-Unencoded-Url` outside App Service: Flex Consumption, Container Apps hosting and
  `func start`. Nothing in the repository reads the header. Where no front end sets it, a client can
  send it, so reading it would let a client choose its own token values. Measure where it is set
  before a transport reads it.

## Why the check sits in `WebExecutionHandlerService.Dispatch`

`Dispatch` re-reads the values after the match, in `WebExecutionHandlerService.EncodedTokens.cs`.
The route tables, `RuntimeRouteTable` and `PathTokenCollection` did not change.

**The match has to stay on `Path`.** Literal segments, static content and logging read `Path` with
Kestrel's meaning. Which route answers is decided there, and only the values a route bound are read
again.

**Every provider goes through `Dispatch`.** The generated table of each assembly, `RuntimeRouteTable`,
static content as a fallback and an application's own `IWebExecutionRequestHandlerProvider` all
return through `Match` to one method. So does the trailing-slash alternative. A fix in the tables
would have been one per table, a change to the routing generator's emitted code with every golden
fixture re-recorded, and nothing at all for a provider written outside the repository.

**A table has no transport.** `GetExecutionRequestHandler` gets the context and binds slices of
`Path`. The re-read needs the target, a second match against it with `%2F` and `%25` still escaped,
and a check that the second match reached the same handler with the same number of values. When it
did not, because a constraint told the two forms apart, the route that answered was chosen by `Path`
and keeps `Path`'s values. That comparison is between two matches, so it belongs above any one table.

**It costs nothing on a request with no `%`.** `HoldsPercent` reads the path once with `IndexOf`
before it reads a value, and the transport is asked only when a bound value holds a `%`. A table
that decoded its own slices would pay on every token of every request.

The cost of the placement is the constraint case. A constraint runs inside the table, during the
first match, against the value with `%2F` and `%25` still escaped. `{code:maxlength(3)}` refuses
`/short/a%2Fb`, although `a/b` is three characters. Only `length`, `minlength`, `maxlength` and an
application's own constraints can see the difference, and the guide says so.
