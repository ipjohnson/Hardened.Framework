#!/usr/bin/env bash
#
# Verify the templates: build the framework, pack it and them, install the packed template,
# generate a project from every supported combination of all three templates, and prove each one
# restores, builds, tests and - where it serves HTTP - answers. This is the gate a release runs.
#
# The packed nupkg is installed rather than the template folder, deliberately. A template tested
# from source proves nothing about packaging, which is where the 0.8.0-rc1000 quickstart broke.
#
# Usage: scripts/verify-templates.sh [host:contract[:model[:client[:tests[:mocks[:serializer[:ui]]]]]] ...]
#        default: the template default (response) on three host/contract rows, throws and union
#        on both spec directions, kestrel:smithy rows when the pinned CLI is present, three rows
#        with --client refit, one row with --client none to prove the opt-out, rows off the
#        default test framework or mock library, two serializer rows and one --openapi-ui false
#
# The refusals are not combinations and are not in that list. They run after the loop whatever
# arguments were passed, because a template that stops turning down a combination it cannot build
# is a defect no combination anybody runs would show.
#
# smithy is skipped unless the Smithy CLI is on PATH at the pinned version - a build without it
# fails by design (HSMT011), and that is the toolchain's problem rather than the template's.
#
# The Kiota client is not skipped when Kiota is absent: the generated project restores the tool
# from NuGet inside its own build, so a machine that can restore packages can generate the
# client, and the client rows are the default rows. The Refitter client restores the same way.
set -euo pipefail

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# Unique per run, and that is not cosmetic. NuGet caches an extracted package by id and version
# in the global packages folder, so a fixed version means the second run restores the first run's
# content however many times the framework has been rebuilt since - a green run over stale
# packages, which is worse than no run at all.
#
# 99.0.0 rather than 0.0.0, and that is not cosmetic either. It has to sit above every floor any
# package declares, or a project fails to restore with NU1605 rather than exercising anything. It
# was Hardened.Amz that made this necessary: it depended on published Hardened packages with a
# floor of its own. Those packages pack from this run now, at this version, so that particular
# floor is gone and the reason to stay above the others is not.
VERSION="99.0.0-verify$(date +%s)"
FEED="${TMPDIR:-/tmp}/hardened-template-feed"
# Resolved with pwd -P, which is not cosmetic on macOS. $TMPDIR there is /var/folders/... and /var
# is a symlink to /private/var, so a launched process reports the resolved path in its command line
# while $OUT still holds the unresolved one - and `pkill -f "$OUT/src/Sample.Host"` below therefore
# matched nothing. Every generated application stayed running after its combination finished, and a
# later combination picking the same random port talked to an earlier one's server: a create that
# should answer 201 came back 409, because the todo already existed in a store from a previous run.
WORK="$(cd "${TMPDIR:-/tmp}" && pwd -P)/hardened-template-work"
SMITHY_PIN=1.73.0

COMBOS=("$@")
if [ ${#COMBOS[@]} -eq 0 ]; then
    # One combination per response model rather than the full cross product: the model is
    # orthogonal to the host, and proving that costs nothing beyond one of each.
    #
    # union is in the default list rather than opt-in. It needs the .NET 11 SDK, which this script
    # already requires for the framework itself, and the reason it is not conditional is that a row
    # nobody runs is a row nobody notices is broken: the first union generation failed on an XML
    # comment containing a double hyphen, which every other combination was immune to only because
    # that comment sat behind #if (unionMode).
    # The Kiota client is the default, so every row above exercises it. The refit rows cover the
    # other generator on both contract directions and on the throws model, whose client tests are
    # the ones that differ; the opt-out row is spelled with the model it keeps so the fourth field
    # reads as the fourth option.
    #
    # Every assertion in the test project forks on the test framework and the one mock test forks
    # on the mock library, so the rows that leave the defaults are placed where the fork has
    # something to say rather than where it is cheapest. NUnit sat on code-first Kiota, which is
    # the arrangement of files every other NUnit row already had: the branch that had never
    # reached the compiler was the one under a spec-first client, a Smithy client, a Refit client
    # or the throws model. So NUnit now runs on openapi, on smithy and on code-first throws with
    # Refit, and Moq moves onto the two client shapes whose mock test it had never been written
    # into - the Kiota one and the pipeline one - rather than only the Refit one.
    # azure-functions is served by the Functions host rather than by `dotnet run`, so its
    # local-run probe needs Azure Functions Core Tools on PATH and is skipped with a note without
    # it; the row still generates, builds and tests.
    # The serializer is the seventh field, so naming it means naming the six before it. Five rows,
    # all on Refit: it is the only generator that reads the Liquid templates, so a Kiota row would
    # prove the server half and say nothing about the client.
    #
    # Both modes on both contract directions, and the pairing is the point rather than the count.
    # Keyed spec-first is where the index is stated in the contract and an unstated one is a build
    # error. Named code-first is where the author writes the attribute and the build carries it
    # into the document. The two that were missing are the ones where the option reaches MSBuild
    # instead of the source: named spec-first is the only row that sets
    # <HardenedSerializer>MessagePackNamed</HardenedSerializer>, which a build task reads before
    # the compiler runs, and keyed code-first is the only row that writes integer keys onto a model
    # the author owns.
    #
    # Two of the five also leave the response model, and that is the other thing the pair of rows
    # was missing. The serializer-aware attribute in the generated controller sits inside each
    # response model's own block, written out once per mode, so a copy of it had only ever been
    # compiled inside the response one. The keyed row moves onto throws and the fourth row is union,
    # which is the mode that needs net11.0 and so is the one most likely to drift.
    #
    # The eighth field is the reference page, and false is the only value of any flag no row
    # passed. Turning it off drops the browser from the launch profile, so the row is checked on
    # the file as well as on the port.
    COMBOS=(kestrel:code aspnet:code cloud-run:code azure-functions:code kestrel:openapi
            kestrel:code:throws kestrel:openapi:throws
            kestrel:code:union kestrel:openapi:union
            kestrel:code:response:refit kestrel:code:throws:refit:nunit kestrel:openapi:response:refit
            kestrel:code:response:none:xunit:moq
            kestrel:openapi:response:kiota:nunit:moq
            kestrel:openapi:response:refit:xunit:moq
            kestrel:code:throws:none:nunit:fakeiteasy
            kestrel:openapi:response:refit:xunit:nsubstitute:message-pack-keyed
            kestrel:code:response:refit:xunit:nsubstitute:message-pack-named
            kestrel:openapi:response:refit:xunit:nsubstitute:message-pack-named
            kestrel:code:throws:refit:xunit:nsubstitute:message-pack-keyed
            kestrel:code:union:refit:xunit:nsubstitute:message-pack-named
            kestrel:code:response:kiota:xunit:nsubstitute:json:false)

    if command -v smithy >/dev/null 2>&1 && [ "$(smithy --version 2>/dev/null)" = "$SMITHY_PIN" ]; then
        # The throws model too, not only the default. Smithy's half of the property had never run:
        # the targets file did not pass $(HardenedResponseModel) at all, so a Smithy project asking
        # for a response set got throws mode and got it silently. A row that only ever exercises
        # the default is how that survived.
        #
        # The third is the NUnit one. A Smithy error is a named shape rather than a shared Problem,
        # so its assertions name types no other contract produces, and the NUnit half of them had
        # never been compiled against a generated client.
        COMBOS+=(kestrel:smithy kestrel:smithy:throws kestrel:smithy:response:kiota:nunit)
    else
        FOUND="$(command -v smithy >/dev/null 2>&1 && smithy --version || echo none)"
        echo "note: skipping the smithy contract - it needs the Smithy CLI at $SMITHY_PIN, found $FOUND"
    fi
fi

say() { printf '\n\033[1m== %s\033[0m\n' "$*"; }

# The defect class the second trial shipped, checked at generation rather than left to a build
# that cannot see it. A file whose whole body sits behind a false condition reaches the output as
# zero bytes, and a conditional inside a table cell can desynchronise the markdown evaluator and
# eat the rest of the README. Both build clean, which is exactly why they get their own check.
check_generated() {
    local out="$1"
    local empty

    empty=$(find "$out" -type f -empty -not -path '*/bin/*' -not -path '*/obj/*' | head -5)

    if [ -n "$empty" ]; then
        echo "   FAILED: generation left zero-byte file(s) in $out:"
        echo "$empty" | sed 's/^/     /'
        FAILED=1
    fi

    # Every version token is stamped at pack, and a token that reached the output restores nothing:
    # the framework one fails loudly, but the DependencyModules one sits behind the mock package and
    # would fail only the test project's restore, in a row that then never runs a test.
    if grep -rl '0.0.0-HARDENED-VERSION\|0.0.0-DEPENDENCYMODULES-VERSION\|0.0.0-VALIDATIONMODULES-VERSION' "$out" --exclude-dir=bin --exclude-dir=obj >/dev/null 2>&1; then
        echo "   FAILED: a version token reached the output unstamped in $out"
        FAILED=1
    fi

    # A directive that reached the output is one the engine never evaluated: a file type it has no
    # conditional syntax for, or a symbol misspelled into a line it copied through. Neither fails a
    # build wherever the directive sits on a comment line, and the reader is handed the template's
    # own source instead of their project. Safe to match on the bare word because no template
    # carries a real C# preprocessor directive: every #if in templates/ names a template symbol.
    local directives

    directives=$(grep -rn '^[[:space:]]*\(//\|#\|<!--\)\?[[:space:]]*#\(if\|else\|elseif\|endif\)\b' \
        "$out" --exclude-dir=bin --exclude-dir=obj 2>/dev/null | head -5 || true)

    if [ -n "$directives" ]; then
        echo "   FAILED: a template directive reached the output in $out:"
        echo "$directives" | sed 's/^/     /'
        FAILED=1
    fi

    # Every project file the template writes has to parse, and MSBuild will not say so if one does
    # not: it reads no properties from a file it cannot parse and carries on, so the first sign is
    # a downstream error naming something else. That is how a double hyphen inside an XML comment -
    # illegal, and easy to write when the comment quotes a command line - reached a release: the
    # two combinations hardened-function refuses had a Directory.Build.props MSBuild could not read,
    # so they never reached their own refusal and restore failed with "Invalid framework identifier"
    # instead.
    python3 - "$out" <<'PY' || FAILED=1
import pathlib, sys, xml.etree.ElementTree as ET

wrong = []

for path in sorted(pathlib.Path(sys.argv[1]).rglob("*")):
    if path.suffix not in (".props", ".csproj", ".targets"):
        continue
    if "bin" in path.parts or "obj" in path.parts:
        continue
    try:
        ET.parse(path)
    except ET.ParseError as error:
        wrong.append("   FAILED: " + str(path) + " is not well-formed XML: " + str(error))

for line in wrong:
    print(line)

sys.exit(1 if wrong else 0)
PY

    # A first `git add -A` without one commits bin/, obj/ and the generated client.
    if [ ! -f "$out/.gitignore" ]; then
        echo "   FAILED: $out has no .gitignore"
        FAILED=1
    fi

    # Every template's README ends with the same section and closing line, so a truncated one is
    # detectable without knowing which options were on.
    if [ -f "$out/README.md" ]; then
        if ! grep -q 'Where to go next' "$out/README.md" || \
           [ "$(tail -1 "$out/README.md")" != "  code rather than reading it" ]; then
            echo "   FAILED: $out/README.md does not end where the template's does"
            FAILED=1
        fi
        # A directive written inline on a fence line is swallowed to the next #endif with everything
        # between, so the fence never closes and the README still ends where it should. The 0.17
        # and 0.21 trials both shipped that; fences pair up, so an odd count is the tell.
        if [ $(( $(grep -c '^```' "$out/README.md") % 2 )) -ne 0 ]; then
            echo "   FAILED: $out/README.md has an unclosed code fence"
            FAILED=1
        fi
    fi

    check_environment_files "$out"
}

# Where a local run gets its development environment, checked on the files. With no environment
# named, a host runs as production, so a project whose entry point has neither a launch profile nor
# a local.settings.json naming development runs as production under F5 and `dotnet run`, and every
# probe below passes it on the production half. A Dockerfile names production itself.
check_environment_files() {
    python3 - "$1" <<'PY' || FAILED=1
import json, pathlib, sys

out = pathlib.Path(sys.argv[1])
wrong = []

for program in sorted(out.glob("src/*/Program.cs")):
    project = program.parent
    profile = project / "Properties" / "launchSettings.json"
    settings = project / "local.settings.json"

    if settings.exists():
        try:
            named = json.loads(settings.read_text()).get("Values", {}).get("HARDENED_ENVIRONMENT")
        except ValueError as error:
            wrong.append(f"{settings} is not JSON: {error}")
            continue
        if named != "development":
            wrong.append(f"{settings} sets HARDENED_ENVIRONMENT to {named!r}, not 'development'")
    elif profile.exists():
        try:
            profiles = json.loads(profile.read_text()).get("profiles", {})
        except ValueError as error:
            wrong.append(f"{profile} is not JSON: {error}")
            continue
        if not profiles:
            wrong.append(f"{profile} has no profile")
        for name, body in profiles.items():
            named = (body.get("environmentVariables") or {}).get("HARDENED_ENVIRONMENT")
            if named != "development":
                wrong.append(f"{profile} profile '{name}' sets HARDENED_ENVIRONMENT to {named!r}, not 'development'")
    else:
        wrong.append(f"{project} has neither a launch profile nor local.settings.json, so a local run is production")

dockerfile = out / "Dockerfile"
if dockerfile.exists() and "ENV HARDENED_ENVIRONMENT=production" not in dockerfile.read_text():
    wrong.append(f"{dockerfile} does not set HARDENED_ENVIRONMENT=production")

for line in wrong:
    print("   FAILED: " + line)

sys.exit(1 if wrong else 0)
PY
}

# The test project's two options, checked on the files rather than on the build. The wrong runner
# package, a stray xunit reference beside NUnit, or a support attribute for a library the csproj does
# not carry each build clean somewhere - and the last one fails only when a [Mock] parameter is
# resolved, with "Mock library not found".
#
# $1 the generated folder, $2 the test project name, $3 tests (default|xunit|nunit), $4 mocks
# (default|nsubstitute|moq|fakeiteasy).
check_test_options() {
    local out="$1" project="$2" tests="$3" mocks="$4"
    local csproj="$out/tests/$project/$project.csproj"
    local bootstrap="$out/tests/$project/Bootstrap.cs"
    local usings="$out/tests/$project/Usings.cs"

    [ "$tests" = default ] && tests=xunit
    [ "$mocks" = default ] && mocks=nsubstitute

    # The runner package, the framework's own packages, the self-executing output type xUnit v3
    # needs and NUnit must not have, and the global usings - each present for the chosen framework
    # and absent for the other. Matched on package references and using lines, because the
    # comments in either project are free to name the other runner.
    local xunit_refs='Include="\(xunit.v3\|xunit.v3.mtp-off\|xunit.runner.visualstudio\|DependencyModules.xUnit\|DependencyModules.xUnit4\)"'
    local nunit_refs='Include="\(NUnit\|NUnit3TestAdapter\|DependencyModules.NUnit\)"'
    local runner_ok=1
    case "$tests" in
        xunit)
            grep -q 'Include="DependencyModules.xUnit4"' "$csproj" || runner_ok=0
            grep -q 'Include="xunit.v3"\|Include="xunit.v3.mtp-off"' "$csproj" || runner_ok=0
            grep -q '<OutputType>Exe</OutputType>' "$csproj" || runner_ok=0
            grep -q "$nunit_refs" "$csproj" && runner_ok=0
            grep -q '^global using Xunit;' "$usings" || runner_ok=0
            grep -q '^global using DependencyModules.xUnit.Attributes;' "$usings" || runner_ok=0
            grep -q '^global using NUnit' "$usings" && runner_ok=0
            grep -q '^global using DependencyModules.NUnit' "$usings" && runner_ok=0
            ;;
        nunit)
            grep -q 'Include="DependencyModules.NUnit"' "$csproj" || runner_ok=0
            grep -q 'Include="NUnit3TestAdapter"' "$csproj" || runner_ok=0
            grep -q '<OutputType>' "$csproj" && runner_ok=0
            grep -q "$xunit_refs" "$csproj" && runner_ok=0
            grep -q '^global using NUnit.Framework;' "$usings" || runner_ok=0
            grep -q '^global using DependencyModules.NUnit.Attributes;' "$usings" || runner_ok=0
            grep -q '^global using Xunit' "$usings" && runner_ok=0
            grep -q '^global using DependencyModules.xUnit' "$usings" && runner_ok=0
            ;;
    esac

    if [ "$runner_ok" != 1 ]; then
        echo "   FAILED: $project is not a $tests project, or carries the other framework as well"
        FAILED=1
    fi

    # The mock package and the support attribute for the chosen library, and neither of the other
    # two anywhere the option writes.
    local package attribute others
    case "$mocks" in
        nsubstitute)
            package=DependencyModules.NSubstitute
            attribute=NSubstituteSupport
            others='DependencyModules.Moq\|DependencyModules.FakeItEasy\|MoqSupport\|FakeItEasySupport'
            ;;
        moq)
            package=DependencyModules.Moq
            attribute=MoqSupport
            others='DependencyModules.NSubstitute\|DependencyModules.FakeItEasy\|NSubstituteSupport\|FakeItEasySupport'
            ;;
        fakeiteasy)
            package=DependencyModules.FakeItEasy
            attribute=FakeItEasySupport
            others='DependencyModules.NSubstitute\|DependencyModules.Moq\|NSubstituteSupport\|MoqSupport'
            ;;
    esac

    if ! grep -q "Include=\"$package\"" "$csproj" || \
       ! grep -q "^\[assembly: $attribute\]" "$bootstrap" || \
       grep -q "Include=\"\($others\)\"\|^\[assembly: \($others\)\]" "$csproj" "$bootstrap" "$out/Directory.Packages.props"; then
        echo "   FAILED: $project does not carry $package and [assembly: $attribute] alone"
        FAILED=1
    fi
}

# dotnet test answers 0 for a project that discovered no tests - an NUnit project without its adapter,
# say - so a passing run is one that reports tests passed. The named test is the one that resolves a
# mock, so its passing is what proves the support attribute reached the output and answers [Mock].
#
# $1 the generated folder, $2 the test that resolves a mock, or empty for a project without one.
run_tests() {
    local out="$1" mock_test="${2:-}" log

    log="$out/test.log"

    if ! ( cd "$out" && dotnet test --no-build -v q --nologo ) >"$log" 2>&1 || ! grep -q 'Passed!' "$log"; then
        echo "   FAILED: the test run did not pass, or ran nothing"
        tail -30 "$log"
        FAILED=1
        return
    fi

    [ -z "$mock_test" ] && return

    if ! ( cd "$out" && dotnet test --no-build -v q --nologo --filter "FullyQualifiedName~$mock_test" ) >"$log.mock" 2>&1 || \
       ! grep -q 'Passed!' "$log.mock"; then
        echo "   FAILED: $mock_test did not run and pass"
        tail -30 "$log.mock"
        FAILED=1
    fi
}

# What the served document says about the two constraints the templates declare, which is the half
# the wire probes cannot see. A service is free to enforce a bound and describe none, and the
# consumer that generated its client from the document is the one that breaks - so the constraint
# and its published facet are asserted as one thing, the way the runtime and the document halves of
# the serializer option are.
#
# Read from the served document rather than from src/Sample/openapi/Sample.json, because the --client
# none rows write no file and still publish a document, and because what a consumer fetches is the
# claim being made.
#
# $1 the document this row served.
check_constraint_document() {
    python3 - "$1" <<'PY' || FAILED=1
import json, sys

try:
    doc = json.load(open(sys.argv[1]))
except Exception as error:
    print("   FAILED: the served document did not parse: " + str(error))
    sys.exit(1)

paths = doc.get("paths") or {}
wrong = []


def operation(path, method):
    return (paths.get(path) or {}).get(method) or {}


# The bound on the path token, on both operations that take one. Asserted on each rather than on
# either, because they are separate handlers carrying separate copies of the attribute and a
# generator that read one signature and not the other would publish a document that is half right.
for path, method in (("/todos/{id}", "get"), ("/todos/{id}", "delete")):
    where = method.upper() + " " + path
    found = operation(path, method)

    if not found:
        wrong.append(where + " is not in the document")
        continue

    declared = [
        parameter for parameter in found.get("parameters") or []
        if parameter.get("name") == "id" and parameter.get("in") == "path"
    ]

    if not declared:
        wrong.append(where + " declares no id path parameter")
    elif (declared[0].get("schema") or {}).get("minimum") != 1:
        wrong.append(where + " does not publish minimum 1 on id")

# The length on the title, reached by resolving the request body's $ref rather than by naming the
# schema: the name is the contract's to choose, and only the operation says which schema it sends.
create = operation("/todos", "post")
body = (((create.get("requestBody") or {}).get("content") or {})
        .get("application/json") or {}).get("schema") or {}
schema = ((doc.get("components") or {}).get("schemas") or {}).get(
    (body.get("$ref") or "").rsplit("/", 1)[-1]) or {}
title = (schema.get("properties") or {}).get("title") or {}

if title.get("minLength") != 1 or title.get("maxLength") != 64:
    wrong.append("the request body schema does not publish minLength 1 and maxLength 64 on title")

# The status those constraints answer with. Synthesized rather than echoed - no contract in the
# templates declares a 400 anywhere, and todos.yaml names 200, 404, 204, 201 and 409 - so this is
# what the generator decided rather than what the input said.
for path, method in (("/todos/{id}", "get"), ("/todos/{id}", "delete"), ("/todos", "post")):
    if "400" not in (operation(path, method).get("responses") or {}):
        wrong.append(method.upper() + " " + path + " publishes no 400")

# And the negative half, because a writer that put a 400 on every operation would pass all of the
# above. This one takes no parameters and has nothing to refuse.
if "400" in (operation("/todos", "get").get("responses") or {}):
    wrong.append("GET /todos publishes a 400 and has nothing to validate")

for line in wrong:
    print("   FAILED: " + line)

sys.exit(1 if wrong else 0)
PY
}

# The serializer option, on the files rather than on the build. Every piece of it builds clean
# when it is missing: a document with no x-message-pack-index, a client with no attributes and a
# service answering JSON to an Accept it said it honoured all compile and all pass the handler
# tests, because the tests drive JSON.
#
# $1 the generated folder, $2 the contract, $3 the client, $4 the serializer.
check_serializer() {
    local out="$1" contract="$2" client="$3" serializer="$4"
    local library="$out/src/Sample/Sample.csproj"
    local document="$out/src/Sample/openapi/Sample.json"
    local templates="$out/src/Sample.Client/templates"

    if [ "$serializer" = default ] || [ "$serializer" = json ]; then
        # The opt-out, checked the way --client none is: no package, no attribute, no MessagePack
        # template.
        if grep -q "MessagePack" "$library" "$out/src/Sample/TemplateModuleNameLibrary.cs" \
               "$out/src/Sample/SampleLibrary.cs" 2>/dev/null || \
           grep -rq "MessagePack" "$templates" 2>/dev/null || \
           [ -e "$out/src/Sample.Client/MessagePackContentSerializer.cs" ] || \
           [ -e "$out/tests/Sample.Tests/MessagePackClientFactory.cs" ]; then
            echo "   FAILED: --serializer json left MessagePack in the project"
            FAILED=1
        fi

        # A JSON Refit client has one template, the property hook that keeps an unset optional
        # member off the wire, under the name NJsonSchema looks for. Any other client has none.
        if [ "$client" = refit ]; then
            [ -s "$templates/Class.Property.Annotations.liquid" ] || {
                echo "   FAILED: $templates/Class.Property.Annotations.liquid did not reach the output"
                FAILED=1
            }
            if [ -n "$(find "$templates" -name '*.json.liquid' 2>/dev/null || true)" ]; then
                echo "   FAILED: a Liquid template reached the output under its template name"
                FAILED=1
            fi
        elif [ -d "$templates" ]; then
            echo "   FAILED: --client $client left Refitter's templates in the project"
            FAILED=1
        fi

        return
    fi

    grep -q 'Include="Hardened.Requests.Serializers.MessagePack"' "$library" || {
        echo "   FAILED: the MessagePack package did not reach $library"
        FAILED=1
    }

    grep -rq "MessagePackSerializerLibrary" "$out/src/Sample" || {
        echo "   FAILED: the MessagePack module attribute did not reach the library"
        FAILED=1
    }

    # The document is where the two halves meet: the server publishes the key and the client reads
    # it from there. An operation that never declared the media type, or a keyed contract whose
    # indices were dropped on the way out, both leave a document that says nothing.
    if [ -f "$document" ]; then
        grep -q "application/x-msgpack" "$document" || {
            echo "   FAILED: $document describes no MessagePack representation"
            FAILED=1
        }

        if [ "$serializer" = message-pack-keyed ]; then
            grep -q "x-message-pack-index" "$document" || {
                echo "   FAILED: $document publishes no x-message-pack-index"
                FAILED=1
            }
        fi
    fi

    if [ "$client" = refit ]; then
        # Under the names NJsonSchema looks for. A file left under its template name is a file the
        # generator never opens, and Refitter reports nothing about a template it did not find.
        for name in Class.Annotations.liquid Class.Property.Annotations.liquid; do
            [ -s "$templates/$name" ] || {
                echo "   FAILED: $templates/$name did not reach the output"
                FAILED=1
            }
        done

        if [ -n "$(find "$templates" -name '*.named.liquid' -o -name '*.keyed.liquid' -o -name '*.json.liquid' 2>/dev/null || true)" ]; then
            echo "   FAILED: a Liquid template reached the output under its template name"
            FAILED=1
        fi

        grep -q '"customTemplateDirectory"' "$out/src/Sample.Client/.refitter" || {
            echo "   FAILED: .refitter does not point at the template directory"
            FAILED=1
        }

        # What makes the attributes load-bearing. Refit reads its format from
        # RefitSettings.ContentSerializer and defaults to System.Text.Json, so a client with every
        # key in the right place still talks JSON without these two files - and every assertion
        # above would still pass. The handler tests run over MessagePack because of them, which is
        # what run_tests below is then proving.
        for file in src/Sample.Client/MessagePackContentSerializer.cs \
                    tests/Sample.Tests/MessagePackClientFactory.cs; do
            [ -s "$out/$file" ] || {
                echo "   FAILED: $file did not reach the output"
                FAILED=1
            }
        done

        # The attributes in the generated client, which is the only proof the templates were read.
        # Refitter falls back to the embedded template for a directory it cannot find and says
        # nothing, so the build is green either way.
        local generated
        generated=$(find "$out/src/Sample.Client/obj" -name 'SampleClient.cs' 2>/dev/null | head -1 || true)

        if [ -z "$generated" ]; then
            echo "   FAILED: the Refit client was not generated, so the templates are unproven"
            FAILED=1
        elif ! grep -q "MessagePack.MessagePackObject" "$generated"; then
            echo "   FAILED: the Liquid templates did not reach the generated client"
            FAILED=1
        elif [ "$serializer" = message-pack-keyed ] && ! grep -q "MessagePack.Key(0)" "$generated"; then
            echo "   FAILED: the generated client carries no integer keys"
            FAILED=1
        fi
    fi
}

# An optional member the caller leaves unset is not sent by a Refit client. The template's own
# contract cannot show it, because NewTodo has one required member, so this generates a second
# client from scripts/probes/OptionalMembers/optional-members.json with the scaffold's own
# .refitter, Liquid templates and tool pin, and runs a program that serializes a body the way Refit
# sends one. Before the fix an unset date-time went out as 0001-01-01 and an unset int as 0.
#
# $1 the generated folder
check_optional_members() {
    local out="$1"
    local client="$out/src/Sample.Client"
    local probe="$out/optional-members-probe"

    rm -rf "$probe"
    cp -R "$REPO/scripts/probes/OptionalMembers" "$probe"

    # The project's settings with only the document changed. Beside the real one, because Refitter
    # reads customTemplateDirectory relative to where it runs.
    sed "s|\"openApiPath\": *\"[^\"]*\"|\"openApiPath\": \"$probe/optional-members.json\"|" \
        "$client/.refitter" > "$client/.refitter.probe"

    if ! ( cd "$client" && dotnet refitter --settings-file .refitter.probe \
            --output "$probe/Generated.cs" --no-banner --no-logging ) > "$out/optional-members.log" 2>&1; then
        echo "   FAILED: Refitter could not generate the optional-member probe - see $out/optional-members.log"
        FAILED=1
    elif ( cd "$probe" && dotnet run -v q --nologo ) >> "$out/optional-members.log" 2>&1; then
        echo "   the Refit client sends no optional member the caller left unset"
        grep -E '^(unset|chosen):' "$out/optional-members.log" | sed 's/^/     /'
    else
        echo "   FAILED: the Refit client sends an optional member the caller left unset - see $out/optional-members.log"
        grep -E '^(unset|chosen):|FAILED' "$out/optional-members.log" | sed 's/^/     /'
        FAILED=1
    fi

    rm -rf "$probe" "$client/.refitter.probe"
}

# A local run of a hardened-function project resolves [IfEnvironment("development")] services and
# reads its environment as development. scripts/probes/EnvironmentProbe.cs is copied in before the
# build and writes the environment's name to HARDENED_ENVIRONMENT_PROBE at startup, which it can
# only do if the module system registered it. Before the fix the template registered
# IHardenedEnvironment alone, so the module system decided [IfEnvironment] against its own
# environment, which is Production, and this file was never written.
#
# $1 the file the probe writes, $2 the row's label
check_environment_probe() {
    local file="$1" label="$2"

    for _ in $(seq 1 40); do
        [ -s "$file" ] && break
        sleep 0.5
    done

    if [ "$(cat "$file" 2>/dev/null)" = development ]; then
        echo "   $label: a local run resolves [IfEnvironment(\"development\")] and reads development"
    elif [ -s "$file" ]; then
        echo "   FAILED: $label: a local run reads its environment as '$(cat "$file")', not development"
        FAILED=1
    else
        echo "   FAILED: $label: a local run did not resolve the [IfEnvironment(\"development\")] probe"
        FAILED=1
    fi
}

rm -rf "$FEED" "$WORK"
mkdir -p "$FEED" "$WORK"

# Previous runs' packages, which are never referenced again.
find "${NUGET_PACKAGES:-$HOME/.nuget/packages}" -maxdepth 2 -type d -name '99.0.0-verify*' \
    -exec rm -rf {} + 2>/dev/null || true

# Pack output is noisy with pre-existing NU5100/NU5128 about build tasks that deliberately sit
# outside lib/, so it is kept in a log and only shown when something actually fails.
pack() {
    local what="$1"; shift
    say "packing $what at $VERSION"
    if ! dotnet pack "$@" -c Release -o "$FEED" -p:Version="$VERSION" -v q --nologo \
            >"$WORK/pack-$what.log" 2>&1; then
        grep -E ": error" "$WORK/pack-$what.log" | head -20
        echo "   full log: $WORK/pack-$what.log"
        exit 1
    fi
}

# Built before packing, deliberately. The OpenAPI and Smithy packages include their MSBuild task
# assemblies by path out of another project's bin, and pack alone does not reliably put them
# there - so the package shipped a targets file pointing at a tasks/ folder that did not exist,
# and the first spec-first build failed with MSB4062. It passed locally only because the tree had
# been built by hand first.
say "building the framework"
if ! dotnet build "$REPO/Hardened.slnx" -c Release \
        -p:HardenedSmithyPinCliVersion=false -v q --nologo >"$WORK/build.log" 2>&1; then
    grep -E ": error" "$WORK/build.log" | head -20
    echo "   full log: $WORK/build.log"
    exit 1
fi

# The two Kiota pins the template carries have to agree before anything is scaffolded: the tool
# in .config/dotnet-tools.json generates the client, the bundle in Directory.Packages.props is
# what the generated code compiles against, and `kiota info` says which bundle a tool expects.
# The client project checks the same thing at build (HTPL003); checking here fails a release before
# a user's first build does.
say "checking the Kiota pins"
TEMPLATE="$REPO/src/Templates/Hardened.Templates/templates/hardened-web"
KIOTA_TOOL=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["tools"]["microsoft.openapi.kiota"]["version"])' "$TEMPLATE/.config/dotnet-tools.json")
KIOTA_BUNDLE=$(sed -n 's/.*<KiotaBundleVersion>\(.*\)<\/KiotaBundleVersion>.*/\1/p' "$TEMPLATE/Directory.Packages.props")
KIOTA_PROBE="$WORK/kiota-pins"
mkdir -p "$KIOTA_PROBE/.config"
cp "$TEMPLATE/.config/dotnet-tools.json" "$KIOTA_PROBE/.config/"
( cd "$KIOTA_PROBE" && dotnet tool restore >/dev/null )
KIOTA_EXPECTS=$( cd "$KIOTA_PROBE" && KIOTA_OFFLINE_ENABLED=true KIOTA_TUTORIAL_ENABLED=false dotnet kiota info --language CSharp --json \
    | python3 -c 'import json,sys; t=sys.stdin.read(); d=json.loads(t[t.index("{"):]); print(next(x["version"] for x in d["dependencies"] if x["name"]=="Microsoft.Kiota.Bundle"))' )
if [ "$KIOTA_EXPECTS" != "$KIOTA_BUNDLE" ]; then
    echo "   FAILED: kiota $KIOTA_TOOL (.config/dotnet-tools.json) expects Microsoft.Kiota.Bundle $KIOTA_EXPECTS, and KiotaBundleVersion (Directory.Packages.props) is $KIOTA_BUNDLE"
    exit 1
fi
echo "   kiota $KIOTA_TOOL and Microsoft.Kiota.Bundle $KIOTA_BUNDLE agree"

# The repository carries the same pair once more, for the client generated over the Web
# integration application, and a release moves all four together: a template pinned to one Kiota
# and an integration suite proving another is two claims about what a Hardened document generates.
REPO_TOOL=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["tools"]["microsoft.openapi.kiota"]["version"])' "$REPO/.config/dotnet-tools.json")
# src/Directory.Build.props, not the client csproj. The property moved there when the repository
# adopted central package management: src/Directory.Packages.props pins Microsoft.Kiota.Bundle to it,
# and that file is imported long before any project body, so a version it names has to be defined
# above it. Reading the old location silently produced an empty string, which fails this check with
# a message naming a blank version rather than a mismatch.
REPO_BUNDLE=$(sed -n 's/.*<KiotaBundleVersion[^>]*>\(.*\)<\/KiotaBundleVersion>.*/\1/p' "$REPO/src/Directory.Build.props")
if [ -z "$REPO_BUNDLE" ]; then
    echo "   FAILED: no <KiotaBundleVersion> in src/Directory.Build.props. It moved there from the client csproj; this check has to move with it."
    exit 1
fi
if [ "$REPO_TOOL" != "$KIOTA_TOOL" ] || [ "$REPO_BUNDLE" != "$KIOTA_BUNDLE" ]; then
    echo "   FAILED: the template pins kiota $KIOTA_TOOL / bundle $KIOTA_BUNDLE; the repository's .config/dotnet-tools.json and src/Directory.Build.props pin $REPO_TOOL / $REPO_BUNDLE"
    exit 1
fi
echo "   the integration client pins the same pair"

# UseLocalValidationModules=false so a sibling checkout cannot leak a version that was never
# published into the packed dependency graph.
pack framework "$REPO/Hardened.slnx" \
    -p:UseLocalValidationModules=false \
    -p:HardenedSmithyPinCliVersion=false

pack template "$REPO/src/Templates/Hardened.Templates/Hardened.Templates.csproj"

say "installing the packed template"
# Both spellings: a folder install from the inner loop registers under its path rather than the
# package id, and it shadows the packed one with the same template identity - so the verification would
# silently exercise the working tree instead of the artifact.
dotnet new uninstall Hardened.Templates >/dev/null 2>&1 || true
for TEMPLATE_DIR in "$REPO"/src/Templates/Hardened.Templates/templates/*/; do
    dotnet new uninstall "${TEMPLATE_DIR%/}" >/dev/null 2>&1 || true
done
dotnet new install "$FEED/Hardened.Templates.$VERSION.nupkg"

FAILED=0

for COMBO in "${COMBOS[@]}"; do
    # host:contract, then optionally model, client, test framework and mock library, in that
    # order. A field left off scaffolds without its flag at all, for the same reason
    # --HardenedVersion is not passed below: the default is what a real user gets, so the default
    # is what needs testing - and since 0.19.0 the default model is response, since 0.20.0 the
    # default client is kiota, and the test project defaults to xUnit and NSubstitute. Naming a
    # field exercises its flag.
    IFS=: read -r HOST CONTRACT MODEL CLIENT TESTS MOCKS SERIALIZER UI <<<"$COMBO"
    MODEL="${MODEL:-default}"
    CLIENT="${CLIENT:-default}"
    TESTS="${TESTS:-default}"
    MOCKS="${MOCKS:-default}"
    SERIALIZER="${SERIALIZER:-default}"
    UI="${UI:-default}"

    say "host: $HOST   contract: $CONTRACT   response model: $MODEL   client: $CLIENT   tests: $TESTS   mocks: $MOCKS   serializer: $SERIALIZER   openapi-ui: $UI"
    OUT="$WORK/$HOST-$CONTRACT-$MODEL"
    [ "$CLIENT" != "default" ] && OUT="$OUT-$CLIENT"
    [ "$TESTS" != "default" ] && OUT="$OUT-$TESTS"
    [ "$MOCKS" != "default" ] && OUT="$OUT-$MOCKS"
    [ "$SERIALIZER" != "default" ] && OUT="$OUT-$SERIALIZER"
    [ "$UI" != "default" ] && OUT="$OUT-ui$UI"

    # --HardenedVersion is deliberately NOT passed. The template stamps the version it was
    # packed with as the default, and that default is what a real user gets - so it is what
    # needs testing. Passing it here would test the flag and leave the default unexercised.
    ARGS=(--host "$HOST" --contract "$CONTRACT" --skip-restore)
    [ "$MODEL" != "default" ] && ARGS+=(--response-model "$MODEL")
    [ "$CLIENT" != "default" ] && ARGS+=(--client "$CLIENT")
    [ "$TESTS" != "default" ] && ARGS+=(--test-framework "$TESTS")
    [ "$MOCKS" != "default" ] && ARGS+=(--mocks "$MOCKS")
    [ "$SERIALIZER" != "default" ] && ARGS+=(--serializer "$SERIALIZER")
    [ "$UI" != "default" ] && ARGS+=(--openapi-ui "$UI")

    dotnet new hardened-web -n Sample -o "$OUT" "${ARGS[@]}"

    check_generated "$OUT"
    check_test_options "$OUT" Sample.Tests "$TESTS" "$MOCKS"

    # The whole of what --openapi-ui false removes that a running application cannot show. The
    # profile stays, because it is what names the development environment, and only the browser
    # it opens at /docs goes - a profile still pointing at a page the application no longer serves
    # passes every other check here. azure-functions has no profile, so the assertion is only made
    # where one exists.
    if [ "$HOST" != azure-functions ]; then
        PROFILE="$OUT/src/Sample.Host/Properties/launchSettings.json"

        if [ ! -s "$PROFILE" ]; then
            echo "   FAILED: $PROFILE did not reach the output"
            FAILED=1
        elif [ "$UI" = "false" ] && grep -q '"launchUrl"' "$PROFILE"; then
            echo "   FAILED: --openapi-ui false left a launch profile that opens /docs"
            FAILED=1
        elif [ "$UI" != "false" ] && ! grep -q '"launchUrl": "docs"' "$PROFILE"; then
            echo "   FAILED: $PROFILE does not open /docs"
            FAILED=1
        fi
    fi

    # The generated nuget.config names nuget.org only, which is what a real user wants. The
    # verification run also needs the framework build that has not been published yet.
    dotnet nuget add source "$FEED" --name template-verify-local --configfile "$OUT/nuget.config" >/dev/null

    ( cd "$OUT" && dotnet build -v q --nologo )

    # After the build, because two of the things it reads are build outputs: the document the
    # library writes, and the client Refitter generates from it.
    check_serializer "$OUT" "$CONTRACT" "$CLIENT" "$SERIALIZER"

    run_tests "$OUT" GetTodo_ReadsTheMockedStore

    # The System.Text.Json DOM types, on the rows where Refitter reads a document the server's
    # code wrote. Their schemas once carried a property named this[], which Refitter refused, and
    # the template's own handlers reach none of them. After the tests, because DocumentStatusTests
    # fails on an operation it sends no request to, and removed again so the probes below serve
    # the application as scaffolded. Not on the MessagePack rows, whose Liquid templates key every
    # generated member and have no formatter for a free-form one.
    if [ "$CONTRACT" = code ] && [ "$CLIENT" = refit ] && \
       { [ "$SERIALIZER" = default ] || [ "$SERIALIZER" = json ]; }; then
        cp "$REPO/scripts/probes/JsonDomController.cs" "$OUT/src/Sample/JsonDomController.cs"

        if ! ( cd "$OUT" && dotnet build src/Sample.Client -v q --nologo ) > "$OUT/dom-probe.log" 2>&1; then
            echo "   FAILED: the Refit client does not compile over the System.Text.Json DOM types - see $OUT/dom-probe.log"
            FAILED=1
        elif ! grep -rq '/dom/element"' "$OUT/src/Sample.Client/obj" --include='*.cs'; then
            echo "   FAILED: the System.Text.Json DOM probe did not reach the Refit client"
            FAILED=1
        else
            echo "   the Refit client compiles over the System.Text.Json DOM types"
        fi

        rm "$OUT/src/Sample/JsonDomController.cs"
    fi

    # Not on the MessagePack rows, whose generated models carry MessagePack attributes the probe
    # program has no package for. Their property templates write the same JsonIgnore, and the
    # client's own build above compiles it.
    if [ "$CLIENT" = refit ] && { [ "$SERIALIZER" = default ] || [ "$SERIALIZER" = json ]; }; then
        check_optional_members "$OUT"
    fi

    # The client rows: the document the library's build wrote is what the client generated from,
    # and it is the file a consumer commits - so it has to exist, and it has to be the served
    # document. The opt-out row: no property, no file, no client project.
    # The handler tests reach the output as one file under one name whichever client was chosen:
    # the pipeline variant for --client none, the client variant otherwise - the same rename the
    # Refit client project uses. A rename that stopped applying would leave the file under its
    # template name, or leave no TodoTests.cs at all, and the build is green either way.
    if [ ! -s "$OUT/tests/Sample.Tests/TodoTests.cs" ]; then
        echo "   FAILED: tests/Sample.Tests/TodoTests.cs did not reach the output"
        FAILED=1
    fi
    if [ -n "$(find "$OUT/tests/Sample.Tests" -name 'TodoTests.*.cs')" ]; then
        echo "   FAILED: a TodoTests variant reached the output under its template name"
        FAILED=1
    fi
    if [ "$CLIENT" = "none" ]; then
        if [ -d "$OUT/src/Sample.Client" ] || [ -e "$OUT/src/Sample/openapi" ] || [ -d "$OUT/.config" ] || \
           grep -q "Returns<\|SampleClient" "$OUT/tests/Sample.Tests/TodoTests.cs" || \
           grep -q "KiotaTesting" "$OUT/tests/Sample.Tests/Bootstrap.cs"; then
            echo "   FAILED: --client none left client files behind"
            FAILED=1
        fi
        if grep -q "HardenedOpenApiOutput\|Kiota\|Refit\|Sample.Client" "$OUT/src/Sample/Sample.csproj" "$OUT/Sample.sln" "$OUT/Directory.Packages.props" "$OUT/tests/Sample.Tests/Sample.Tests.csproj"; then
            echo "   FAILED: --client none left the client in a project or solution file"
            FAILED=1
        fi
    else
        if [ ! -s "$OUT/src/Sample/openapi/Sample.json" ]; then
            echo "   FAILED: the build did not write src/Sample/openapi/Sample.json"
            FAILED=1
        fi
        if ! grep -q "Returns<" "$OUT/tests/Sample.Tests/TodoTests.cs"; then
            echo "   FAILED: the handler tests do not drive the generated client"
            FAILED=1
        fi
        # Each generator's output, and none of the other's: the two sets of files reach the output
        # under one set of names, so a rename that stopped applying would leave both generators'
        # files behind and build only by accident. Matched on the identifiers a stray file would
        # carry - package and tool ids, the assembly attribute - because the comments in either
        # set are free to name the other generator.
        if [ "$CLIENT" = "refit" ]; then
            if [ -z "$(find "$OUT/src/Sample.Client/obj" -path '*/refitter/*' -name '*.cs' 2>/dev/null)" ]; then
                echo "   FAILED: Refitter did not generate the client"
                FAILED=1
            fi
            if [ -n "$(find "$OUT/src/Sample.Client/obj" -name 'kiota-lock.json' 2>/dev/null)" ] || \
               grep -q "Microsoft.Kiota\|Hardened.Kiota\|microsoft.openapi.kiota\|KiotaTesting" \
                   "$OUT/Directory.Packages.props" "$OUT/.config/dotnet-tools.json" "$OUT/tests/Sample.Tests/Bootstrap.cs"; then
                echo "   FAILED: --client refit left Kiota behind"
                FAILED=1
            fi
        else
            if [ -z "$(find "$OUT/src/Sample.Client/obj" -name 'kiota-lock.json' 2>/dev/null)" ]; then
                echo "   FAILED: Kiota did not generate the client"
                FAILED=1
            fi
            if [ -e "$OUT/src/Sample.Client/.refitter" ] || \
               grep -q "\"Refit\"\|Hardened.Refit\|\"refitter\"\|RefitTesting" \
                   "$OUT/Directory.Packages.props" "$OUT/.config/dotnet-tools.json" "$OUT/tests/Sample.Tests/Bootstrap.cs"; then
                echo "   FAILED: --client kiota left Refit behind"
                FAILED=1
            fi
        fi
        # MessagePackContentSerializer.cs is hand-written and belongs beside the csproj; everything
        # else in this folder is Refitter's or Kiota's and belongs under obj/.
        if [ -n "$(find "$OUT/src/Sample.Client" -maxdepth 1 -name '*.cs' \
                        -not -name 'MessagePackContentSerializer.cs')" ]; then
            echo "   FAILED: generated code landed beside the client csproj rather than under obj/"
            FAILED=1
        fi
    fi

    # dotnet run launches the built binary as a child, so killing the wrapper leaves the
    # application holding the port. Everything below matches on the generated output directory,
    # which is unique per combination, and each probe gets its own port - without both, the
    # second probe silently talks to the first probe's process.
    #
    # The environment is never exported for development. The launch profile, or local.settings.json
    # under the Functions host, is what names it, which is the run a developer gets. Production is
    # run with no environment variable at all and without the profile, which is the run a
    # deployment that names nothing gets. The Functions host has no way to skip
    # local.settings.json, and a variable already set wins over it there, so production is
    # exported for that host alone.
    serve() {
        local port="$1" env_name="$2" log="$3"
        local unset=(env -u HARDENED_ENVIRONMENT -u DOTNET_ENVIRONMENT -u ASPNETCORE_ENVIRONMENT)
        if [ "$HOST" = azure-functions ]; then
            # The Functions host, from Core Tools, starting the built worker: there is no server
            # in the project to `dotnet run`. The host's route prefix is cleared by the
            # template's host.json, so the routes below answer at the same paths. The script
            # root is the build output, where the Worker SDK wrote functions.metadata and the
            # host's extensions; without it Core Tools looks beside the project and finds no
            # functions.
            local root
            root=$(dirname "$(find "$OUT/src/Sample.Host/bin/Debug" -maxdepth 2 -name functions.metadata | head -1)")
            if [ "$env_name" = production ]; then
                unset+=(HARDENED_ENVIRONMENT=production)
            fi
            ( cd "$OUT/src/Sample.Host" && "${unset[@]}" \
                func start --no-build --port "$port" --script-root "$root" >"$log" 2>&1 & )
        elif [ "$env_name" = production ]; then
            ( cd "$OUT/src/Sample.Host" && PORT="$port" "${unset[@]}" \
                dotnet run --no-build --no-launch-profile >"$log" 2>&1 & )
        else
            ( cd "$OUT/src/Sample.Host" && PORT="$port" "${unset[@]}" \
                dotnet run --no-build >"$log" 2>&1 & )
        fi

        # The Functions host takes longer to come up than Kestrel, so it gets a longer wait.
        for _ in $(seq 1 150); do
            local code
            code=$(curl -s -o /dev/null -w '%{http_code}' --max-time 1 \
                "http://localhost:$port/todos/1" || true)
            [ "$code" = "200" ] && return 0
            sleep 0.4
        done

        return 1
    }

    stop() {
        # The Functions host is not started from the output directory, so its own process line
        # does not carry the path; its port does.
        pkill -f "func start --no-build --port" 2>/dev/null || true
        pkill -f "$OUT/src/Sample.Host" 2>/dev/null || true
        sleep 0.5
    }

    # A Functions app is served by Core Tools, and a machine without them cannot run this probe.
    # Skipped with a note rather than failed, the way the smithy rows are without their CLI: the
    # row has generated, built and tested by this point, and templates.yaml installs the tools so
    # CI does not skip.
    if [ "$HOST" = azure-functions ] && ! command -v func >/dev/null 2>&1; then
        echo "   note: skipping the local run of the azure-functions row - it needs Azure Functions Core Tools (func) on PATH"
        continue
    fi

    # Whatever happens after this point, the servers this combination started are not left running.
    # An abandoned one holds its port, and the next combination that lands on it is talking to the
    # previous application's state rather than its own.
    trap 'pkill -f "$WORK/.*/src/Sample.Host" 2>/dev/null || true; pkill -f "$WORK/amz-.*/src/Sample" 2>/dev/null || true; pkill -f "func start --no-build --port" 2>/dev/null || true' EXIT

    # Retried rather than asked once. A 000 from a server still warming up is indistinguishable
    # from a 404 by a gate, and the difference decides whether this script fails the build.
    status_of() {
        local url="$1" code=000

        for _ in $(seq 1 10); do
            code=$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 "$url" || true)
            [ "$code" != "000" ] && break
            sleep 0.5
        done

        echo "$code"
    }

    # A request and what the validation envelope said about it: the status, then every field error
    # as field:code, comma-joined. Both halves, because a status alone does not say which constraint
    # refused - and a 400 from the binder failing to read the value looks exactly like a 400 from the
    # bound it was checked against, which is the thing these checks are here to tell apart.
    #
    # The codes are ValidationModules' constants, so they are the wire contract rather than prose:
    # "range", "string_length". A body error's field is pathed under the handler's own parameter
    # name, which the two front ends are free to name differently, so callers match the leaf.
    refusal() {
        local body="$WORK/refusal-body" status fields

        status=$(curl -s --max-time 5 -o "$body" -w '%{http_code}' "$@" || echo 000)

        fields=$(python3 -c 'import json,sys
try: doc = json.load(open(sys.argv[1]))
except Exception: sys.exit(0)
print(",".join(str(e.get("field","")) + ":" + str(e.get("code","")) for e in doc.get("errors") or []))' \
            "$body" 2>/dev/null || true)

        echo "$status ${fields:-no-envelope}"
    }

    PORT=$((5300 + RANDOM % 200))
    CODE=000
    BODY=""
    DOCS_DEV=000

    if serve "$PORT" development "$OUT/run.log"; then
        CODE=200
        BODY=$(curl -s --max-time 2 "http://localhost:$PORT/todos/1" || true)
        DOCS_DEV=$(status_of "http://localhost:$PORT/docs")

        # How many operations the served document actually describes.
        #
        # /docs answering 200 was the only thing asserted here, and an empty document renders as a
        # reference page with zero operations - which is indistinguishable from a working page by
        # every check above. That is exactly how the template shipped with
        # [Enable<OpenApiDocumentPublishing>] on the host module, where the generator sees no routes
        # and writes "paths": {}.
        #
        # Counted rather than grepped. The strings "/todos" and "paths" appear in a document that
        # describes nothing - in its own schema names, or in a Smithy AST's @http uri values - so a
        # text match credits a document for operations it does not have.
        #
        # --compressed because the document is stored and served gzipped; without it this parses the
        # gzip magic number.
        #
        # Every contract, not code-first only. This was gated on code-first because a spec-first
        # document was taken to be the contract file served back, which it is not: PublishUrl serves
        # the document generated from the model and SourceUrl serves the file, so /openapi.json is
        # generated in all three directions and is the one a consumer generates a client from.
        #
        # Fetched to a file rather than piped, because the constraint checks below read the same
        # document and asking twice is two documents.
        DOC="$OUT/served-openapi.json"
        curl -s --compressed --max-time 5 -o "$DOC" "http://localhost:$PORT/openapi.json" || true

        DOC_OPS=$(python3 -c 'import json,sys; print(len(json.load(open(sys.argv[1])).get("paths") or {}))' \
            "$DOC" 2>/dev/null || echo 0)

        # The declared error paths, over a real socket. A response model exercised only at 200 is
        # indistinguishable from having no declared set at all, which is the thing worth proving
        # here - and the sample's 404 and 409 are the two statuses every mode has to answer the
        # same way, whether it reaches them by returning a case or by throwing.
        # The list route, and asserted as an array rather than as 200. A Smithy @httpPayload list
        # generated an empty record and answered {} - a 200 with nothing in it, which every check
        # phrased as a status code passes.
        LISTED=$(curl -s --max-time 5 "http://localhost:$PORT/todos" || true)

        MISSING=$(status_of "http://localhost:$PORT/todos/9999")
        DUPLICATE=$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 \
            -X POST -H 'Content-Type: application/json' \
            -d '{"title":"Add an endpoint"}' \
            "http://localhost:$PORT/todos" || true)

        # Which status a create answers with, and the three-way split is the point.
        #
        # Code-first throws mode has one success type per handler and nowhere to name a status beside
        # it, so it answers 200. Specification-first throws mode answers 201, because the contract names
        # the status and the generated dispatch carries it - what that mode cannot do is name more
        # than one. The declared models answer 201 from the case itself, either way.
        #
        # Asserting the difference is what proves the flag reached the generated code rather than
        # only the csproj.
        CREATED=$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 \
            -X POST -H 'Content-Type: application/json' \
            -d '{"title":"Written by the verification run"}' \
            "http://localhost:$PORT/todos" || true)

        if [ "$MODEL" = "throws" ] && [ "$CONTRACT" = "code" ]; then
            EXPECT_CREATED=200
        else
            EXPECT_CREATED=201
        fi

        # The constraints the templates declare, over a socket. There are exactly two of them - a
        # bound on the id path token and a length on the title - and all three contract directions
        # declare the same pair: [Range(Min = 1)] and [StringLength(1, 64)] code-first, minimum and
        # minLength/maxLength in todos.yaml, @range and @length in todos.smithy. So one expectation
        # holds for every row and none of this forks on the contract.
        #
        # Worth its own block because nothing else here sends a value that should be refused. The
        # template's own comment beside the title says the build turns the constraint into a filter
        # in front of the generated handler, and until now a build that emitted no filter at all
        # passed every check in this script.
        BELOW_RANGE=$(refusal "http://localhost:$PORT/todos/0")

        # The companion to it, and the reason the two are asserted together: both are 400 and only
        # the code tells them apart. "abc" never becomes an integer, so no constraint on it was
        # evaluated and the binder reports invalid; "0" reads as one and fails the bound, which
        # reports range. A filter that had stopped running would answer 200 to the second and still
        # answer 400 to this one, because binding refuses it before any constraint is consulted.
        #
        # A 400 rather than the 404 a route constraint would give: the template routes /{id} with no
        # :int on the token, so every token matches and the refusal happens after the route.
        UNREADABLE_ID=$(refusal "http://localhost:$PORT/todos/abc")

        # Both ends of the length, because a filter is free to enforce one and not the other.
        TOO_LONG=$(refusal -X POST -H 'Content-Type: application/json' \
            -d "{\"title\":\"$(printf 'x%.0s' $(seq 1 65))\"}" \
            "http://localhost:$PORT/todos")

        TOO_SHORT=$(refusal -X POST -H 'Content-Type: application/json' \
            -d '{"title":""}' "http://localhost:$PORT/todos")

        # The other half of the contract. A filter that refused everything would pass all three
        # above, and 64 characters is the value the bound admits rather than an arbitrary valid one.
        AT_THE_BOUND=$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 \
            -X POST -H 'Content-Type: application/json' \
            -d "{\"title\":\"$(printf 'y%.0s' $(seq 1 64))\"}" \
            "http://localhost:$PORT/todos" || true)

        # What a refusal answers when the caller asked for MessagePack. Every probe above sends and
        # accepts JSON, so the negotiated path was exercised by nothing here - and the template
        # carries [JsonErrorBodies], which says successes stay negotiated while failures answer JSON,
        # labelled application/problem+json because every refusal is a problem document.
        # Both halves, because a service that answered JSON to everything would satisfy the second.
        NEGOTIATED_OK=""
        NEGOTIATED_REFUSAL=""
        if [ "${SERIALIZER#message-pack}" != "$SERIALIZER" ]; then
            NEGOTIATED_OK=$(curl -s -o /dev/null -w '%{content_type}' --max-time 5 \
                -H 'Accept: application/x-msgpack' "http://localhost:$PORT/todos/1" || true)

            NEGOTIATED_REFUSAL=$(curl -s -o /dev/null -w '%{http_code} %{content_type}' --max-time 5 \
                -H 'Accept: application/x-msgpack' "http://localhost:$PORT/todos/0" || true)
        fi
    fi

    stop

    # The same application in another environment, on its own port, to prove the reference page
    # is gated rather than simply absent.
    PROD_PORT=$((PORT + 1))
    DOCS_PROD=000

    if serve "$PROD_PORT" production "$OUT/run-prod.log"; then
        DOCS_PROD=$(status_of "http://localhost:$PROD_PORT/docs")
    fi

    stop

    if [ "$CODE" = "200" ] && [ -n "$BODY" ]; then
        echo "   serving: $CODE $BODY"
        echo "   declared errors: /todos/9999=$MISSING  duplicate POST=$DUPLICATE"

        echo "   create: $CREATED (expected $EXPECT_CREATED for $MODEL)"

        if [ "$MISSING" != "404" ] || [ "$DUPLICATE" != "409" ]; then
            echo "   FAILED: expected 404 and 409, got $MISSING and $DUPLICATE"
            FAILED=1
        fi

        case "$LISTED" in
            \[*\]) echo "   list: $LISTED" ;;
            *)
                echo "   FAILED: GET /todos should answer a JSON array, got '$LISTED'"
                FAILED=1
                ;;
        esac

        if [ "$CREATED" != "$EXPECT_CREATED" ]; then
            echo "   FAILED: $CONTRACT/$MODEL should create at $EXPECT_CREATED, got $CREATED"
            FAILED=1
        fi

        echo "   /openapi.json describes $DOC_OPS path(s)"

        if [ "$DOC_OPS" -lt 1 ] 2>/dev/null; then
            echo "   FAILED: the published document describes no operations"
            FAILED=1
        fi

        echo "   constraints: /todos/0=$BELOW_RANGE  /todos/abc=$UNREADABLE_ID"
        echo "   title: 65 chars=$TOO_LONG  empty=$TOO_SHORT  64 chars=$AT_THE_BOUND"

        # The status and the code, not the status alone. A 400 says the request was refused; the code
        # says the bound is what refused it, and a binder that failed to read "0" as an integer would
        # answer the same status with "invalid".
        case "$BELOW_RANGE" in
            "400 id:range") ;;
            *)
                echo "   FAILED: GET /todos/0 should be refused 400 id:range, got '$BELOW_RANGE'"
                FAILED=1
                ;;
        esac

        case "$UNREADABLE_ID" in
            "400 id:invalid") ;;
            *)
                echo "   FAILED: GET /todos/abc should be refused 400 id:invalid, got '$UNREADABLE_ID'"
                FAILED=1
                ;;
        esac

        # The leaf rather than the whole path: a body error is pathed under the handler's own
        # parameter name, which is "request" code-first and "body" through the generated interface,
        # and neither is a claim this script is making.
        check_title_refusal() {
            case "$2" in
                "400 "*"title:$3") ;;
                *)
                    echo "   FAILED: $1 should be refused 400 title:$3, got '$2'"
                    FAILED=1
                    ;;
            esac
        }

        check_title_refusal "a 65-character title" "$TOO_LONG" string_length

        # An empty title is the length bound it failed, in every direction. The specification-first
        # front ends used to answer `required`, because their Required constraint refused an empty
        # string before the bound was checked. A contract's `required` says only that the member is
        # present, so they now emit Required(AllowEmptyStrings = true). The code is the wire
        # contract a client switches on, so one contract written three ways answers with one code.
        check_title_refusal "an empty title" "$TOO_SHORT" string_length

        if [ "$AT_THE_BOUND" != "$EXPECT_CREATED" ]; then
            echo "   FAILED: a 64-character title is inside the bound and should create at $EXPECT_CREATED, got $AT_THE_BOUND"
            FAILED=1
        fi

        if [ -n "$NEGOTIATED_OK" ]; then
            echo "   negotiated: success=$NEGOTIATED_OK  refusal=$NEGOTIATED_REFUSAL"

            case "$NEGOTIATED_OK" in
                application/x-msgpack*) ;;
                *)
                    echo "   FAILED: a success asked for as MessagePack answered '$NEGOTIATED_OK'"
                    FAILED=1
                    ;;
            esac

            case "$NEGOTIATED_REFUSAL" in
                "400 application/problem+json"*) ;;
                *)
                    echo "   FAILED: [JsonErrorBodies] should answer a refusal 400 application/problem+json, got '$NEGOTIATED_REFUSAL'"
                    FAILED=1
                    ;;
            esac
        fi

        # The same two constraints in the document the client is generated from, which is the half a
        # wire probe cannot see: a service can enforce a bound and describe none, and the consumer
        # that trusts the document is the one that breaks.
        check_constraint_document "$DOC"

        # Something on the console. A generated application that starts, serves and prints nothing
        # gives whoever just ran it no reason to believe it is working - and no logging provider is
        # registered by the framework, so this is the template's to get right.
        if ! grep -q . "$OUT/run.log" 2>/dev/null; then
            echo "   FAILED: the application produced no console output"
            FAILED=1
        fi

        # Both halves, because a gate that never opens looks exactly like a gate that works.
        # Both were probed while their server was up; re-asking here would ask a dead port.
        echo "   /docs  development=$DOCS_DEV  production=$DOCS_PROD"

        if [ "$UI" = "false" ]; then
            # The opt-out, and it is the environment gate's negative twin. Every other row proves
            # the page is withheld in production, which a page that was never registered also
            # passes - so the row that asks for no page has to be told apart from them by asking
            # in the environment where a registered page does answer.
            if [ "$DOCS_DEV" = "200" ]; then
                echo "   FAILED: --openapi-ui false still served the reference page in development"
                FAILED=1
            fi
        else
            # Asserted for every contract. Code-first gates with
            # [HardenedOpenApiUi(Environments = ...)]; spec-first with UiEnvironments metadata on
            # the contract item. Both reach the same module, so both are held to the same answer.
            if [ "$DOCS_DEV" != "200" ]; then
                echo "   FAILED: the reference page should be served in development"
                FAILED=1
            fi
        fi

        if [ "$DOCS_PROD" = "200" ]; then
            echo "   FAILED: the reference page reached production"
            FAILED=1
        fi
    else
        echo "   FAILED: status=$CODE body='$BODY'"
        tail -20 "$OUT/run.log" || true
        FAILED=1
    fi
done

say "hardened-library"
# Framework packages only, so this one is verified against the build under test like hardened-web.
# The default first, then each of NUnit, Moq and FakeItEasy once: the library's one [Mock] test is
# written three ways, and the row that fails is the one that names its library.
for LIB_OPTIONS in "default:default" "nunit:default" "default:moq" "nunit:fakeiteasy"; do
    IFS=: read -r TESTS MOCKS <<<"$LIB_OPTIONS"
    LIB="$WORK/library"
    ARGS=(--skip-restore)
    [ "$TESTS" != "default" ] && { LIB="$LIB-$TESTS"; ARGS+=(--test-framework "$TESTS"); }
    [ "$MOCKS" != "default" ] && { LIB="$LIB-$MOCKS"; ARGS+=(--mocks "$MOCKS"); }

    dotnet new hardened-library -n Sample -o "$LIB" "${ARGS[@]}"
    check_generated "$LIB"
    check_test_options "$LIB" Sample.Tests "$TESTS" "$MOCKS"
    dotnet nuget add source "$FEED" --name template-verify-local --configfile "$LIB/nuget.config" >/dev/null
    if ( cd "$LIB" && dotnet build -v q --nologo ); then
        run_tests "$LIB" ASubstitutedDependencyIsUsedByTheRealService
        echo "   tests: $TESTS   mocks: $MOCKS   builds and tests"
    else
        echo "   FAILED: hardened-library with tests: $TESTS   mocks: $MOCKS"
        FAILED=1
    fi
done

# A dotted project name is the .NET norm and it is not merely cosmetic here: the module class is
# named after the project, and an unfiltered substitution produced "public partial class
# Acme.ApiLibrary" - which does not compile. Every template that names a class after the project
# needs the safe-identifier form, so the check runs against a name that has a dot in it.
say "dotted project names"
for TEMPLATE in hardened-library hardened-web; do
    DOTTED="$WORK/dotted-$TEMPLATE"
    dotnet new "$TEMPLATE" -n Acme.Sample -o "$DOTTED" --skip-restore
    check_generated "$DOTTED"
    dotnet nuget add source "$FEED" --name template-verify-local --configfile "$DOTTED/nuget.config" >/dev/null
    if ( cd "$DOTTED" && dotnet build -v q --nologo ); then
        echo "   $TEMPLATE builds as Acme.Sample"
    else
        echo "   FAILED: $TEMPLATE does not build with a dotted name"
        FAILED=1
    fi
done

# Everything comes from this run's feed now. The rows used to combine the local framework with
# Hardened.Amz.* from nuget.org, and that arrangement is what broke: the published generator emitted
# a two-argument GetFunctionHandler against an interface that had grown a third. One feed means a
# template can only ever name packages this build produced.
say "cloud function templates"
# Every trigger on every host that admits it, because each cell is a different adapter package, a
# different payload shape and a different generated façade - a row nobody runs is a row nobody
# notices is broken. AWS carries all seven. Google and Azure carried two each and the other eight
# cells had never been scaffolded, so six adapter packages had never been restored by a generated
# project and the two conditions that name a host and a trigger together had never been emitted.
#
# The runner and mock permutations ride on the cells rather than taking rows of their own. They are
# orthogonal to the trigger, so the only thing that decides where they sit is which fork has never
# reached the compiler: every assertion in the generated test project forks on the test framework,
# and NUnit had only ever compiled the invoke one. It now sits on a row per remaining trigger.
#
# Each row is the template and its flags, then the test framework and mock library the flags named,
# so the generated test project can be checked against what was asked for.
#
# The Azure rows are served by the Functions host, which is Azure Functions Core Tools: the host
# starts the built worker, asks it for its functions and prints what it indexed, which is the
# generated metadata provider's answer and the thing worth proving. A source's listener needs a
# namespace or its emulator, which this run does not start, so the host reports the listener and
# the row is judged on the index. Without `func` on PATH the run is skipped with a note.
probe_azure_function() {
    local out="$1" flags="$2" env_probe="${3:-}"

    if ! command -v func >/dev/null 2>&1; then
        echo "   note: skipping the local run of hardened-function $flags - it needs Azure Functions Core Tools (func) on PATH"
        return 0
    fi

    local port=$((6100 + RANDOM % 200))
    # The script root is the build output, for the reason serve() gives.
    local root
    root=$(dirname "$(find "$out/src/Sample/bin/Debug" -maxdepth 2 -name functions.metadata | head -1)")
    ( cd "$out/src/Sample" && HARDENED_ENVIRONMENT_PROBE="$env_probe" \
        func start --no-build --port "$port" --script-root "$root" >"$out/serve.log" 2>&1 & )

    local indexed=""
    for _ in $(seq 1 120); do
        if grep -qE '^\s+(Queue|Topic|Timer|Change|Stream|Blob)_[A-Za-z0-9_]+: ' "$out/serve.log" 2>/dev/null; then
            indexed=$(grep -oE '(Queue|Topic|Timer|Change|Stream|Blob)_[A-Za-z0-9_]+: [A-Za-z]+' "$out/serve.log" | head -1)
            break
        fi
        sleep 1
    done

    [ -n "$env_probe" ] && check_environment_probe "$env_probe" "hardened-function $flags"
    pkill -f "func start --no-build --port $port" 2>/dev/null || true
    pkill -f "$out/src/Sample" 2>/dev/null || true

    if [ -n "$indexed" ]; then
        echo "   hardened-function $flags: the Functions host indexes $indexed"
    else
        echo "   FAILED: hardened-function $flags: the Functions host did not index the function"
        tail -20 "$out/serve.log"
        FAILED=1
    fi
}

# The AWS rows are packaged the way `sam build` packages them, which is Amazon.Lambda.Tools reading
# the project. The templates set the framework in Directory.Build.props, where the tools do not
# look, so the project's aws-lambda-tools-defaults.json is what names it; without that file the
# build stops at "Missing required parameter: --framework". The template.yaml is the smallest one
# that has a function, written beside the generated solution. Without `sam` on PATH the run is
# skipped with a note.
probe_sam_build() {
    local out="$1" project="$2" flags="$3"

    if ! command -v sam >/dev/null 2>&1; then
        echo "   note: skipping sam build of $flags - it needs the AWS SAM CLI (sam) on PATH"
        return 0
    fi

    cat >"$out/template.yaml" <<EOF
AWSTemplateFormatVersion: "2010-09-09"
Transform: AWS::Serverless-2016-10-31
Resources:
  Function:
    Type: AWS::Serverless::Function
    Properties:
      CodeUri: src/$project
      Handler: $project
      Runtime: dotnet8
EOF

    if ( cd "$out" && sam build --build-dir "$out/.aws-sam/build" >"$out/sam-build.log" 2>&1 ) \
        && [ -f "$out/.aws-sam/build/Function/$project.dll" ]; then
        echo "   $flags: sam build packages $project"
    else
        echo "   FAILED: $flags: sam build did not package $project"
        tail -20 "$out/sam-build.log"
        FAILED=1
    fi
}

for AMZ in "hardened-function --trigger invoke|default|default" \
           "hardened-function --trigger queue|default|default" \
           "hardened-function --trigger topic|default|default" \
           "hardened-function --trigger timer|default|default" \
           "hardened-function --trigger change|default|default" \
           "hardened-function --trigger stream|default|default" \
           "hardened-function --trigger blob|default|default" \
           "hardened-web --host aws-lambda|default|default" \
           "hardened-function --host gcp --trigger invoke|default|default" \
           "hardened-function --host gcp --trigger queue|default|default" \
           "hardened-function --host gcp --trigger topic --test-framework nunit|nunit|default" \
           "hardened-function --host gcp --trigger timer --test-framework nunit|nunit|default" \
           "hardened-function --host gcp --trigger change|default|default" \
           "hardened-function --host gcp --trigger blob|default|default" \
           "hardened-function --host azure --trigger queue|default|default" \
           "hardened-function --host azure --trigger timer|default|default" \
           "hardened-function --host azure --trigger topic|default|default" \
           "hardened-function --host azure --trigger change --test-framework nunit --mocks moq|nunit|moq" \
           "hardened-function --host azure --trigger stream --test-framework nunit|nunit|default" \
           "hardened-function --host azure --trigger blob --test-framework nunit --mocks fakeiteasy|nunit|fakeiteasy" \
           "hardened-function --trigger invoke --test-framework nunit --mocks moq|nunit|moq" \
           "hardened-function --trigger queue --test-framework nunit --mocks fakeiteasy|nunit|fakeiteasy"; do
    IFS='|' read -r AMZ_COMMAND TESTS MOCKS <<<"$AMZ"
    set -- $AMZ_COMMAND
    AMZ_TEMPLATE="$1"; shift
    AMZ_OUT="$WORK/amz-$AMZ_TEMPLATE-$(echo "$*" | tr -cd 'a-z')"

    dotnet new "$AMZ_TEMPLATE" -n Sample -o "$AMZ_OUT" "$@" --skip-restore
    check_generated "$AMZ_OUT"
    check_test_options "$AMZ_OUT" Sample.Tests "$TESTS" "$MOCKS"
    dotnet nuget add source "$FEED" --name template-verify-local --configfile "$AMZ_OUT/nuget.config" >/dev/null

    # A function row carries the environment probe, which check_environment_probe describes. The
    # web row's local run is probed through /docs in the web loop above instead.
    ENV_PROBE=""
    if [ "$AMZ_TEMPLATE" = hardened-function ]; then
        cp "$REPO/scripts/probes/EnvironmentProbe.cs" "$AMZ_OUT/src/Sample/EnvironmentProbe.cs"
        ENV_PROBE="$AMZ_OUT/environment-probe.txt"
        rm -f "$ENV_PROBE"
    fi

    # The web row carries the mock test; the function has no seam to mock, so its rows prove the
    # runner ran the handler tests and nothing more.
    MOCK_TEST=""
    [ "$AMZ_TEMPLATE" = hardened-web ] && MOCK_TEST=GetTodo_ReadsTheMockedStore

    if ( cd "$AMZ_OUT" && dotnet build -v q --nologo ); then
        run_tests "$AMZ_OUT" "$MOCK_TEST"
        echo "   $AMZ_TEMPLATE $*: builds and tests"

        if [[ "$*" == *"--host azure"* ]]; then
            probe_azure_function "$AMZ_OUT" "$*" "$ENV_PROBE"
        else
        # The generated Main starts the AWS Lambda Test Tool when nothing else is running the
        # function, which is the whole local story and the reason there is no Harness project any
        # more. Proved over a socket: the web host answers through the tool's API Gateway emulator
        # on PORT, and a function brings the tool's page up on the emulator port. Random ports, so
        # a row never talks to a tool an earlier row left behind, and the tool is restored by the
        # generated project's own build from the manifest the template pins it in.
        # A Cloud Run function is the process itself, on PORT, and there is no tool: it is probed
        # with the request its source would send, an invocation's POST or a Pub/Sub push, both of
        # which the handler answers 200.
        EMULATOR_PORT=$((5600 + RANDOM % 200))
        PROBE_METHOD=GET
        PROBE_BODY=""
        # Expanded below as ${PROBE_HEADERS[@]+...}: bash 3.2, which is what macOS ships and what
        # /usr/bin/env bash finds there, treats "${empty[@]}" under set -u as an unbound variable.
        PROBE_HEADERS=()
        if [[ "$*" == *"--host gcp"* ]]; then
            GCP_PORT=$((5900 + RANDOM % 200))
            ( cd "$AMZ_OUT/src/Sample" && PORT="$GCP_PORT" HARDENED_ENVIRONMENT_PROBE="$ENV_PROBE" \
                dotnet run --no-build >"$AMZ_OUT/serve.log" 2>&1 & )
            PROBE_METHOD=POST
            # The request each source actually sends, per trigger, because a Cloud Run function is
            # one process behind one port and the envelope that recognises the request is the whole
            # of the routing. A row probed with the wrong shape reaches no handler and answers 404,
            # which is indistinguishable from an adapter that was never registered.
            case "$*" in
                *"--trigger queue"*)
                    # A push subscription posts the body straight to the service root.
                    # {"id":"A-1","quantity":1}, base64, from a subscription named orders.
                    PROBE="http://localhost:$GCP_PORT/"
                    PROBE_BODY='{"message":{"data":"eyJpZCI6IkEtMSIsInF1YW50aXR5IjoxfQ==","messageId":"1"},"subscription":"projects/p/subscriptions/orders"}'
                    ;;
                *"--trigger topic"*)
                    # The same push body, wrapped. A push subscription's body never says which
                    # topic the message was published to, so Eventarc delivers it as a CloudEvent
                    # and the topic is the last segment of ce-source. That is what [Topic("orders")]
                    # is matched against, and why this row carries headers the queue row does not.
                    PROBE="http://localhost:$GCP_PORT/"
                    PROBE_BODY='{"message":{"data":"eyJpZCI6IkEtMSIsInF1YW50aXR5IjoxfQ==","messageId":"1"},"subscription":"projects/p/subscriptions/eventarc-orders-sub"}'
                    PROBE_HEADERS=(-H 'ce-specversion: 1.0' -H 'ce-id: evt-1'
                                   -H 'ce-source: //pubsub.googleapis.com/projects/p/topics/orders'
                                   -H 'ce-type: google.cloud.pubsub.topic.v1.messagePublished'
                                   -H 'ce-time: 2026-09-07T10:00:00Z')
                    ;;
                *"--trigger timer"*)
                    # Cloud Scheduler posts to a URL per job and carries the job name beside it.
                    # The two have to agree: a job wired to another timer's URL is refused rather
                    # than run under the wrong name, so sending both is what proves the route.
                    PROBE="http://localhost:$GCP_PORT/_triggers/timer/nightly"
                    PROBE_HEADERS=(-H 'X-CloudScheduler: true'
                                   -H 'X-CloudScheduler-JobName: nightly'
                                   -H 'X-CloudScheduler-ScheduleTime: 2026-09-07T02:00:00Z'
                                   -H 'User-Agent: Google-Cloud-Scheduler')
                    ;;
                *"--trigger blob"*)
                    # An object change as Eventarc sends it: the bucket is the last segment of
                    # ce-source, which is what [Blob("uploads")] is matched against, and the body is
                    # the object's own metadata rather than the object.
                    PROBE="http://localhost:$GCP_PORT/"
                    PROBE_BODY='{"kind":"storage#object","bucket":"uploads","name":"report.pdf","size":"1024","contentType":"application/pdf","generation":"7"}'
                    PROBE_HEADERS=(-H 'ce-specversion: 1.0' -H 'ce-id: evt-1'
                                   -H 'ce-source: //storage.googleapis.com/projects/_/buckets/uploads'
                                   -H 'ce-type: google.cloud.storage.object.v1.finalized'
                                   -H 'ce-subject: objects/report.pdf'
                                   -H 'ce-time: 2026-09-07T10:00:00Z')
                    ;;
                *"--trigger change"*)
                    # Not probed, and this is the one row here that says so. Firestore delivers a
                    # document event as protobuf, not JSON: the body is a serialised
                    # DocumentEventData, which curl cannot build and a shell has no business
                    # hand-encoding. The envelope is covered by
                    # Hardened.Gcp.CloudRun.Runtime.Tests and by the Change integration SUT; what
                    # this row adds is that the template's project restores, compiles and tests.
                    PROBE=""
                    ;;
                *)
                    PROBE="http://localhost:$GCP_PORT/_triggers/invoke/Process"
                    PROBE_BODY='{"id":"A-1","quantity":1}'
                    ;;
            esac
        elif [ "$AMZ_TEMPLATE" = hardened-web ]; then
            LAMBDA_PORT=$((5800 + RANDOM % 200))
            ( cd "$AMZ_OUT/src/Sample.Host" && PORT="$LAMBDA_PORT" HARDENED_LAMBDA_EMULATOR_PORT="$EMULATOR_PORT" \
                dotnet run --no-build >"$AMZ_OUT/serve.log" 2>&1 & )
            PROBE="http://localhost:$LAMBDA_PORT/todos/1"
        else
            ( cd "$AMZ_OUT/src/Sample" && HARDENED_LAMBDA_EMULATOR_PORT="$EMULATOR_PORT" \
                HARDENED_ENVIRONMENT_PROBE="$ENV_PROBE" dotnet run --no-build >"$AMZ_OUT/serve.log" 2>&1 & )
            PROBE="http://localhost:$EMULATOR_PORT/"
        fi
        if [ -z "$PROBE" ]; then
            # The application still has to come up, even where there is no request to send it:
            # a Cloud Run function that cannot start is a defect this row would otherwise miss,
            # and the log is where it says so.
            for _ in $(seq 1 60); do
                grep -q . "$AMZ_OUT/serve.log" 2>/dev/null && break
                sleep 0.5
            done

            [ -n "$ENV_PROBE" ] && check_environment_probe "$ENV_PROBE" "$AMZ_TEMPLATE $*"
            pkill -f "$AMZ_OUT/src/Sample" 2>/dev/null || true

            if grep -q . "$AMZ_OUT/serve.log" 2>/dev/null; then
                echo "   $AMZ_TEMPLATE $*: runs locally on PORT; no wire probe, see the case above"
            else
                echo "   FAILED: $AMZ_TEMPLATE $*: the application printed nothing and may not have started"
                FAILED=1
            fi
        else
        CODE=000
        for _ in $(seq 1 100); do
            CODE=$(curl -s -o /dev/null -w '%{http_code}' --max-time 2 -X "$PROBE_METHOD" \
                -H 'Content-Type: application/json' \
                ${PROBE_HEADERS[@]+"${PROBE_HEADERS[@]}"} \
                ${PROBE_BODY:+-d "$PROBE_BODY"} "$PROBE" || true)
            [ "$CODE" = "200" ] && break
            sleep 0.5
        done
        [ -n "$ENV_PROBE" ] && check_environment_probe "$ENV_PROBE" "$AMZ_TEMPLATE $*"
        # SIGTERM to the application takes the tool it started down with it.
        pkill -f "$AMZ_OUT/src/Sample" 2>/dev/null || true
        if [ "$CODE" = "200" ]; then
            if [[ "$*" == *"--host gcp"* ]]; then
                echo "   $AMZ_TEMPLATE $*: runs locally on PORT and answers its trigger"
            else
                echo "   $AMZ_TEMPLATE $*: runs locally against the AWS Lambda Test Tool"
            fi
        else
            echo "   FAILED: $AMZ_TEMPLATE $*: $PROBE answered $CODE"
            tail -20 "$AMZ_OUT/serve.log"
            FAILED=1
        fi
        fi
        fi
        if [[ "$*" != *"--host gcp"* && "$*" != *"--host azure"* ]]; then
            if [ "$AMZ_TEMPLATE" = hardened-web ]; then
                probe_sam_build "$AMZ_OUT" Sample.Host "$AMZ_TEMPLATE $*"
            else
                probe_sam_build "$AMZ_OUT" Sample "$AMZ_TEMPLATE $*"
            fi
        fi
        # Worth printing: it is what says these resolved to this run's packages rather than to
        # something left in the global cache.
        #
        # `|| true` because the script runs under `set -e` and a grep that matches nothing exits 1.
        # It looked for Hardened.Amz.* until those left the templates, and the day they did this
        # line began killing the run after the first row rather than printing nothing.
        grep -hoE '"Hardened\.(Aws\.Lambda|Gcp\.CloudRun|Azure\.Functions)[A-Za-z.]*/[^"]+"' "$AMZ_OUT"/src/*/obj/project.assets.json 2>/dev/null \
            | tr -d '"' | sort -u | head -2 | sed 's/^/     resolved /' || true
    else
        echo "   FAILED: $AMZ_TEMPLATE $*"
        FAILED=1
    fi
done

say "host independence"
# The framework's claim is that handlers, filters, binding and routing do not change with the
# host. If that is true, only the host project may differ between two generated applications.
# Comparable only across hosts at the same contract, which is the claim being checked.
# The -default suffix, because that is what the bare rows' output directories are named now that
# they scaffold without the flag. The old suffixless paths matched nothing, so this check was
# silently skipped on every run - which is why it now says so instead of saying nothing.
A="$WORK/kestrel-code-default"
# Three times: the ASP.NET Core host, the Cloud Run host, whose test project is the Kestrel one
# line for line because the Cloud Run runtime composes Kestrel, and the Azure Functions host,
# whose test project names the worker's test host in place of Kestrel's and carries no socket
# test, because the socket is the Functions host's.
for OTHER in aspnet cloud-run azure-functions; do
B="$WORK/$OTHER-code-default"
if [ -d "$A" ] && [ -d "$B" ]; then
    # Source only. bin/ and obj/ carry absolute paths and compiler output, which differ for
    # reasons that have nothing to do with the host.
    # The client too: it is generated from the library's document and references nothing from
    # the host, so it has no reason to differ.
    # The socket smoke test names the host it runs on, by design - [KestrelRuntime] or
    # [AspNetCoreRuntime], the attribute the application names its host with - and Bootstrap.cs
    # names the testing package that answers for it, so those attributes, their usings, the one
    # package line in the test csproj, and the comments beside them that say what the host is,
    # are the whole of what may differ in the test project. The rest of that project, and
    # everything else, may not: a test project that referenced the host project would still
    # fail here.
    strip_the_host() {
        perl -0pe 's/<!--.*?-->//gs' "$1" | grep -v '^[[:space:]]*//' | grep -v "$2" | grep -v '^[[:space:]]*$'
    }
    same_but_the_host() {
        local host='Hardened\.Web\.Kestrel\.\|Hardened\.Web\.AspNetCore\.\|Hardened\.Azure\.Functions\.Testing\|^\[KestrelRuntime\]\|^\[AspNetCoreRuntime\]\|^\[assembly: KestrelTesting\]\|^\[assembly: AspNetCoreTesting\]\|^\[assembly: AzureFunctionsWebTesting\]'
        diff <(strip_the_host "$1" "$host") <(strip_the_host "$2" "$host") >/dev/null 2>&1
    }
    # The socket test may be absent on a host that has no socket of its own, and then there is
    # nothing to compare; present on both, it may differ only in the host it names.
    same_socket_test() {
        [ ! -f "$2" ] || same_but_the_host "$1" "$2"
    }
    for PART in src/Sample src/Sample.Client tests/Sample.Tests; do
        if diff -r -x bin -x obj -x SampleSocketTests.cs -x Sample.Tests.csproj -x Bootstrap.cs "$A/$PART" "$B/$PART" >/dev/null 2>&1 \
           && { [ "$PART" != tests/Sample.Tests ] \
                || { same_but_the_host "$A/$PART/Sample.Tests.csproj" "$B/$PART/Sample.Tests.csproj" \
                     && same_socket_test "$A/$PART/SampleSocketTests.cs" "$B/$PART/SampleSocketTests.cs" \
                     && same_but_the_host "$A/$PART/Bootstrap.cs" "$B/$PART/Bootstrap.cs"; }; }; then
            echo "   identical across hosts: $PART (kestrel and $OTHER)"
        else
            echo "   FAILED: $PART differs between kestrel and $OTHER"
            diff -r -x bin -x obj "$A/$PART" "$B/$PART" | head -20
            FAILED=1
        fi
    done
else
    echo "   skipped: kestrel and $OTHER are not both in this run's combinations"
fi
done

say "refusals"
# The combinations the templates turn down, which nothing here had ever asked for. Every row above
# is made of options that work together, so a template that quietly stopped refusing would scaffold
# a project that cannot run and no row would notice: the files would be written, the exit code
# would be zero and the first sign of trouble would be a deployed function that fails to load its
# own assembly.
#
# Each is refused twice, and the two halves are asserted separately because they can fail
# separately. dotnet new has no constraint that reads a symbol, so the refusal at generation is a
# post action the CLI cannot run, whose non-zero exit is the whole mechanism. The generated project
# then carries an MSBuild target that fails the first build, which is what a build says to anyone
# who scaffolded past that exit - and the engine does not unwind what it created, so the files are
# there to build either way.
#
# The two templates refuse at different points and the rows say which. hardened-web spends a post
# action on it; hardened-function does not, and its refusals arrive at the build alone. Asserting
# the difference rather than accepting a failure anywhere is what keeps a post action that stopped
# running from looking like a template with nothing to refuse.
#
# Fields: template, flags, the code the build has to name, and where generation itself must fail.
for REFUSAL in "hardened-web|--host aws-lambda --response-model union|HTPL001|generation" \
               "hardened-web|--host azure-functions --response-model union|HTPL007|generation" \
               "hardened-web|--contract smithy --serializer message-pack-keyed|HTPL008|generation" \
               "hardened-function|--host gcp --trigger stream|HTPL005|build" \
               "hardened-function|--host azure --trigger invoke|HTPL006|build"; do
    IFS='|' read -r R_TEMPLATE R_FLAGS R_CODE R_WHEN <<<"$REFUSAL"
    R_OUT="$WORK/refused-$(echo "$R_CODE" | tr 'A-Z' 'a-z')"

    # The Smithy row builds a Smithy model on the way to the refusal, so without the CLI it would
    # fail at HSMT011 and report the toolchain rather than the template. Skipped with a note for
    # the same reason the smithy contract rows are.
    if [[ "$R_FLAGS" == *"--contract smithy"* ]] && \
       { ! command -v smithy >/dev/null 2>&1 || [ "$(smithy --version 2>/dev/null)" != "$SMITHY_PIN" ]; }; then
        echo "   note: skipping the $R_CODE refusal - it needs the Smithy CLI at $SMITHY_PIN"
        continue
    fi

    say "refusing: $R_TEMPLATE $R_FLAGS"

    # set -e is on and a non-zero exit is the thing being tested, so the status is captured rather
    # than allowed to end the run.
    R_STATUS=0
    dotnet new "$R_TEMPLATE" -n Sample -o "$R_OUT" $R_FLAGS --skip-restore \
        >"$R_OUT.new.log" 2>&1 || R_STATUS=$?

    if [ "$R_WHEN" = generation ]; then
        if [ "$R_STATUS" = 0 ]; then
            echo "   FAILED: dotnet new reported success for a combination the template refuses"
            FAILED=1
        else
            echo "   dotnet new exits $R_STATUS, and says why:"
            grep -i "cannot be combined" "$R_OUT.new.log" | head -2 | sed 's/^/     /' || true
        fi
    elif [ "$R_STATUS" != 0 ]; then
        echo "   FAILED: dotnet new exited $R_STATUS, and this template refuses at the build rather than at generation"
        tail -20 "$R_OUT.new.log"
        FAILED=1
    fi

    # The backstop. Asserted on every row, including the ones whose generation already refused,
    # because it is the half a user actually meets: the files are on disk and the next thing they
    # type is a build.
    if [ ! -f "$R_OUT/nuget.config" ]; then
        echo "   FAILED: $R_OUT was not written, so the build refusal cannot be checked"
        FAILED=1
        continue
    fi

    dotnet nuget add source "$FEED" --name template-verify-local --configfile "$R_OUT/nuget.config" >/dev/null

    R_BUILD=0
    ( cd "$R_OUT" && dotnet build -v q --nologo ) >"$R_OUT/build.log" 2>&1 || R_BUILD=$?

    if [ "$R_BUILD" = 0 ]; then
        echo "   FAILED: the build succeeded, and $R_CODE is what should have refused it"
        FAILED=1
    elif ! grep -q "$R_CODE" "$R_OUT/build.log"; then
        echo "   FAILED: the build failed without naming $R_CODE, so something else refused it first"
        grep -E ": error" "$R_OUT/build.log" | head -5 | sed 's/^/     /' || true
        FAILED=1
    else
        echo "   the build refuses with $R_CODE"
    fi
done

say "renamed value"
# --response-model standard was the throws mode's name until 0.19.0. The choice stays accepted for
# one release and scaffolds the same project, and this is the row that notices if either half
# stops being true - at generation, because the claim is about the template, not the build.
if [ -d "$WORK/kestrel-code-throws" ]; then
    OUT_ALIAS="$WORK/alias-standard"
    dotnet new hardened-web -n Sample -o "$OUT_ALIAS" --host kestrel --contract code \
        --response-model standard --skip-restore
    # openapi/ too: the throws row was built and its build wrote the document; this one was only
    # scaffolded, and the claim is about what the template writes.
    if diff -r -x bin -x obj -x nuget.config -x openapi \
        "$WORK/kestrel-code-throws/src" "$OUT_ALIAS/src" >/dev/null 2>&1; then
        echo "   --response-model standard scaffolds the throws project"
    else
        echo "   FAILED: --response-model standard no longer scaffolds what throws scaffolds"
        FAILED=1
    fi
else
    echo "   skipped: kestrel:code:throws is not in this run's combinations"
fi

dotnet new uninstall Hardened.Templates >/dev/null 2>&1 || true

say "$([ $FAILED -eq 0 ] && echo 'templates verified' || echo 'TEMPLATE VERIFICATION FAILED')"
exit $FAILED
