using System;
using System.Collections.Generic;
using Hardened.Generation;
using Hardened.Generation.Models;

namespace Hardened.Idl;

/// <summary>
/// Problems a spec can describe that generate C# which will not compile.
/// </summary>
/// <remarks>
/// <para>
/// Reported against the spec file, because that is what the author edits. Left undetected these
/// surface as compiler errors in generated code under <c>obj/</c> - a file nobody can open and fix,
/// with a message that never mentions the document that caused it.
/// </para>
/// <para>
/// <b><c>025</c> is gone rather than reworded.</b> It rejected two error responses at one status on
/// one operation, which is a thing a valid Smithy model says routinely - two <c>@error("client")</c>
/// shapes both default to 400 - and it was reported because the case type was named for the
/// operation and the status, so the two generated one record twice. The case type is named for the
/// error now, or binds to a shipped wrapper over the payload the error carries, and two shapes at
/// one status are two types either way. The diagnostic was a consequence of the naming rule and
/// left with it.
/// </para>
/// <para>
/// Codes are the front end's prefix plus 020-024, 026, 027, 032-035, 037, 039 and 040, one number per
/// finder. 032 rather than the retired 025, because a project still carrying a NoWarn for what 025
/// used to be would silence a diagnostic about something else; 028-031 belong to the document
/// export. The prefix is a
/// parameter because this pass runs for every front end and a finding belongs to the document
/// that caused it: a Smithy model's mixed enum reported as HOAT anything sends its author to the
/// OpenAPI documentation. 020 up is this pass's block; everything below it belongs to the task
/// shell, the packaged targets and the Smithy CLI task, per docs/design/generator-diagnostics.md.
/// </para>
/// </remarks>
internal static class SpecDiagnostics
{
    internal readonly struct Problem
    {
        public Problem(string code, string message, bool fatal = true)
        {
            Code = code;
            Message = message;
            Fatal = fatal;
        }

        public string Code { get; }

        public string Message { get; }

        /// <summary>
        /// Whether the build stops. False where the generator has already chosen an answer and is
        /// only reporting it.
        /// </summary>
        /// <remarks>
        /// Both problems here used to be fatal, and both told the author to rename something in the
        /// document. That is reasonable advice for a specification you own and impossible for one
        /// you fetched: renaming a schema in GitHub's 9.4 MB description, and again on every
        /// update, is not a workflow. The generator resolves them and says what it did.
        /// </remarks>
        public bool Fatal { get; }
    }

    /// <summary>
    /// A <c>oneOf</c> that could not become a type, and why.
    /// </summary>
    /// <remarks>
    /// The property lands on <c>JsonElement</c>, which works and is the weakest thing that does -
    /// the caller gets unparsed JSON and no help deciding what is in it. Worth saying out loud
    /// rather than leaving to be discovered: the fix is a discriminator in the document, or
    /// ShapeMatchOneOf if the branches really can be told apart by shape. A choice that is only ever
    /// the item of a stream is not reported, because the server writes it and never reads one.
    /// </remarks>
    private static void FindUnresolvableChoices(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        var onlyStreamed = OnlyStreamed(model);

        foreach (var schema in model.Schemas)
        {
            if (
                schema.Kind != SchemaKind.OneOf
                || schema.DiscriminatorPropertyName != null
                || onlyStreamed.Contains(schema.Name)
            )
            {
                continue;
            }

            var plan = ChoiceResolution.Resolve(schema.OneOf, model.Schemas);

            if (plan.FullyProved)
            {
                continue;
            }

            var names = new List<string>();

            foreach (var branch in plan.Overlapping)
            {
                names.Add(ChoiceResolution.CSharpType(branch.Model));
            }

            problems.Add(
                new Problem(
                    prefix + "022",
                    $"'{schema.Name}' declares no discriminator and nothing in the schemas separates "
                        + $"{string.Join(" from ", names)}, so those are told apart by reading the payload "
                        + "into each and requiring exactly one to fit. A payload matching several is an "
                        + "error at that point. Declaring a discriminator would decide it here instead.",
                    fatal: false
                )
            );
        }
    }

    /// <summary>The schemas a stream's item names and nothing else does.</summary>
    private static HashSet<string> OnlyStreamed(ServiceSpecModel model)
    {
        var streamed = new HashSet<string>(StringComparer.Ordinal);
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var service in model.Services)
        {
            foreach (var operation in service.Operations)
            {
                if (operation.ItemSchemaRef != null)
                {
                    var name = TypeMapper.GetRefName(operation.ItemSchemaRef);

                    streamed.Add(name);
                    uses.TryGetValue(name, out var count);
                    uses[name] = count - 1;
                }
            }
        }

        foreach (var reference in ModelRefs.All(model))
        {
            if (reference.Value != null)
            {
                var name = TypeMapper.GetRefName(reference.Value);

                uses.TryGetValue(name, out var count);
                uses[name] = count + 1;
            }
        }

        streamed.RemoveWhere(name => uses[name] != 0);

        return streamed;
    }

    /// <summary>
    /// An <c>itemSchema</c> that generates no stream, and why.
    /// </summary>
    /// <remarks>
    /// A warning, because the operation still generates. Its method returns something other than the
    /// stream the description promises, and the only report used to be <c>HRDR012</c>, which said
    /// nothing writes the media type and did not mention the <c>itemSchema</c>.
    /// </remarks>
    private static void FindUnstreamedItems(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        foreach (var service in model.Services)
        {
            foreach (var operation in service.Operations)
            {
                foreach (var item in operation.UnstreamedItems)
                {
                    problems.Add(
                        new Problem(
                            prefix + "040",
                            $"The itemSchema operation '{operation.OperationId}' declares for "
                                + $"{item.ContentType} generates no stream, because {item.Reason}. A "
                                + "stream is generated where an itemSchema is a $ref to an object, an "
                                + "enum or a oneOf component, is itself a oneOf or anyOf of $refs, or "
                                + "describes whole events whose data has a contentSchema that is a "
                                + "$ref.",
                            fatal: false
                        )
                    );
                }
            }
        }
    }

    /// <summary>
    /// Keywords the description declared and the parser did not map.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A warning, not an error. The application is correct in every other respect and refusing to
    /// build it would be worse than the omission; what it must not do is accept the keyword in
    /// silence, which is what happened for every keyword in this class until now. A caller reading
    /// the description sees <c>multipleOf: 5</c> and expects 3 to be refused, and nothing anywhere
    /// said otherwise.
    /// </para>
    /// <para>
    /// <b>One warning per distinct keyword, not per site.</b> A large description declaring
    /// <c>uniqueItems</c> on forty arrays has one thing wrong with it and forty messages would bury
    /// it - the same failure as a Smithy CLI error emitting one MSBuild line per line of output.
    /// The count and a representative location carry what the extra thirty-nine would have.
    /// </para>
    /// <para>
    /// This does not catch a keyword that was read and then flattened. That is a different class,
    /// found by auditing the parser rather than by asking the model, and the difference is worth
    /// keeping straight: nothing here would have found <c>summary</c> being folded into
    /// <c>description</c>, because the parser mapped it.
    /// </para>
    /// </remarks>
    private static void FindUnmappedKeywords(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        if (model.UnmappedKeywords.Count == 0)
        {
            return;
        }

        var byKeyword = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = new List<string>();

        // Deduped on keyword and location together, because a parser may meet the same member more
        // than once and one member is one place however many times it was read. Smithy's does: an
        // operation's input structure is walked for the schema and walked again for the request
        // body's properties, so every member of it is built twice. Counting that as two sites would
        // put "and 1 other place" on a message about one, which is worse than not counting at all.
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var unmapped in model.UnmappedKeywords)
        {
            if (!seen.Add(unmapped.Keyword + "\u001f" + unmapped.Location))
            {
                continue;
            }

            if (!byKeyword.TryGetValue(unmapped.Keyword, out var locations))
            {
                locations = new List<string>();
                byKeyword[unmapped.Keyword] = locations;
                order.Add(unmapped.Keyword);
            }

            locations.Add(unmapped.Location);
        }

        // Declared order rather than alphabetical, so the first message names the first thing the
        // author would find reading their own document top to bottom.
        foreach (var keyword in order)
        {
            var locations = byKeyword[keyword];

            var where =
                locations.Count == 1
                    ? $"at {locations[0]}"
                    : $"at {locations[0]} and {locations.Count - 1} other "
                        + (locations.Count == 2 ? "place" : "places");

            // A keyword the version removed is a different thing from a rule that is not
            // enforced, and takes different advice: nothing was promised and left unapplied, the
            // reader never saw the keyword at all. See NullableKeyword.
            if (keyword == NullableKeyword)
            {
                problems.Add(
                    new Problem(
                        prefix + "032",
                        $"'nullable' is declared {where} and was not read. OpenAPI 3.1 removed the "
                            + "keyword, so a reader on this document's version ignores it: the member "
                            + "generates as non-null and a null the service sends fails to deserialize. "
                            + "Write the null in the type instead, as type: [<type>, \"null\"].",
                        fatal: false
                    )
                );

                continue;
            }

            problems.Add(
                new Problem(
                    prefix + "024",
                    $"'{keyword}' is declared {where} and is not enforced. The description promises it "
                        + "and the generated application does not apply it, so a payload this rejects on "
                        + "paper is accepted at runtime. Remove it, or keep it and enforce the rule in the "
                        + "handler.",
                    // Explicitly, because the constructor's default is fatal. An application declaring
                    // a keyword this does not honour is otherwise correct, and refusing to build it
                    // would be a worse answer than the omission it is reporting.
                    fatal: false
                )
            );
        }
    }

    /// <summary>
    /// The keyword <c>OpenApiSpecParser.NoteUnmappedNullable</c> records, which earns its own code.
    /// </summary>
    /// <remarks>
    /// Its own code so it can be silenced on its own. A document carrying <c>nullable</c> under a
    /// 3.1 banner is usually one converted from 3.0 in bulk, which is exactly the case where the
    /// warning fires on every member at once and the author wants to keep the rest of 024.
    /// </remarks>
    private const string NullableKeyword = "nullable";

    /// <summary>
    /// An <c>enum</c> declaring both strings and numbers, which is not a C# enum in either form.
    /// </summary>
    /// <remarks>
    /// Fatal rather than resolved. Honouring the strings puts the numbers out of reach and honouring
    /// the numbers puts the strings out of reach, so either choice silently drops half the values a
    /// caller may send - which is the shape of defect the whole enum vocabulary work exists to
    /// close. The document has to say which it means.
    /// </remarks>
    private static void FindMixedEnums(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        foreach (var schema in model.Schemas)
        {
            if (schema.Kind == SchemaKind.Enum && schema.Type == MixedEnumType)
            {
                problems.Add(
                    new Problem(
                        prefix + "023",
                        $"Enum '{schema.Name}' declares both string and numeric values. A C# enum "
                            + "carries one wire form or the other, and picking one here would put every "
                            + "value of the other kind out of reach. Declare the members as all strings or "
                            + "all numbers.",
                        fatal: true
                    )
                );
            }
        }
    }

    /// <summary>
    /// What the parser marks a mixed enum's type as. Spelled here rather than referenced, because
    /// this assembly does not see the OpenAPI parser.
    /// </summary>
    internal const string MixedEnumType = "mixed-enum";

    /// <summary>
    /// References the description makes to something it never declares.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Fatal, unlike everything else in the 020 block that resolves to a workable answer. There is
    /// no answer here: a dangling reference in a response degraded the success case to a bodyless
    /// one, so a handler written against the generated interface compiled and answered 200 with an
    /// empty body. The only errors were CS0246s a hop away in application code that happened to
    /// name the missing model, or nothing at all.
    /// </para>
    /// <para>
    /// One report per reference rather than per name: a document referencing a schema it dropped
    /// usually does so from several places, and each is a separate edit.
    /// </para>
    /// </remarks>
    /// <summary>
    /// A path template naming a token the operation declares no parameter for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// OpenAPI requires every template expression in a path to have a matching path parameter, and
    /// Smithy's <c>@http</c> uri the same. A description that breaks the rule builds clean and
    /// produces three things that disagree: the route table registers the token, so the route still
    /// matches; the service interface omits it, so the handler cannot read the segment that decided
    /// which resource was asked for; and the generated link method takes it, because a token that
    /// binds nothing still needs a value to be linkable.
    /// </para>
    /// <para>
    /// A warning. The generator has an answer - the token is matched and its value discarded - and
    /// a description fetched from elsewhere is not always the author's to correct.
    /// </para>
    /// <para>
    /// A name differing only in case is called out on its own. Path parameters are matched by exact
    /// name, and a case-only difference is never what anyone meant.
    /// </para>
    /// </remarks>
    private static void FindUnboundPathTokens(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        foreach (var service in model.Services)
        {
            foreach (var operation in service.Operations)
            {
                if (string.IsNullOrEmpty(operation.Path))
                {
                    continue;
                }

                foreach (var token in PathTokens(operation.Path))
                {
                    var declared = false;
                    string? differingByCase = null;

                    foreach (var parameter in operation.Parameters)
                    {
                        if (parameter.In != "path")
                        {
                            continue;
                        }

                        if (string.Equals(parameter.Name, token, StringComparison.Ordinal))
                        {
                            declared = true;

                            break;
                        }

                        if (
                            string.Equals(parameter.Name, token, StringComparison.OrdinalIgnoreCase)
                        )
                        {
                            differingByCase = parameter.Name;
                        }
                    }

                    if (declared)
                    {
                        continue;
                    }

                    problems.Add(
                        new Problem(
                            prefix + "026",
                            $"'{operation.HttpMethod} {operation.Path}' declares '{{{token}}}' and "
                                + "the operation declares no path parameter of that name"
                                + (
                                    differingByCase == null
                                        ? ". "
                                        : $" - '{differingByCase}' differs from it only in case. "
                                )
                                + "The route still matches and the value is discarded, so the handler cannot "
                                + "read the segment that chose the resource. Declare the parameter, or take "
                                + "the token out of the path.",
                            fatal: false
                        )
                    );
                }
            }
        }
    }

    /// <summary>
    /// The template expressions in a path, braces stripped.
    /// </summary>
    /// <remarks>
    /// Anything after a <c>:</c> goes with the braces. A description writes a plain
    /// <c>{name}</c>, but a path can reach here carrying the route-constraint form, and the
    /// parameter it names is the part before the colon either way.
    /// </remarks>
    private static IEnumerable<string> PathTokens(string path)
    {
        var index = 0;

        while (index < path.Length)
        {
            var open = path.IndexOf('{', index);

            if (open < 0)
            {
                yield break;
            }

            var close = path.IndexOf('}', open);

            if (close < 0)
            {
                yield break;
            }

            var token = path.Substring(open + 1, close - open - 1);
            var constraint = token.IndexOf(':');

            if (constraint >= 0)
            {
                token = token.Substring(0, constraint);
            }

            token = token.TrimStart('*');

            if (token.Length > 0)
            {
                yield return token;
            }

            index = close + 1;
        }
    }

    private static void FindDanglingReferences(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        foreach (var dangling in model.DanglingReferences)
        {
            // A reference into another file that did not resolve is already 037, which names the
            // file and why.
            if (model.UnresolvedFileReferences.Count > 0 && NamesAnotherFile(dangling.Reference))
            {
                continue;
            }

            problems.Add(
                new Problem(
                    prefix + "027",
                    $"'{dangling.Location}' references '{dangling.Reference}', which the description "
                        + "does not declare. Nothing is generated for it, so the member it types would be "
                        + "absent and a response body would be dropped. Declare the schema, or point the "
                        + "reference at one that exists."
                )
            );
        }
    }

    private static bool NamesAnotherFile(string reference) =>
        reference.Length > 0 && reference[0] != '#';

    /// <summary>
    /// A <c>$ref</c> to another file that names no description of the project, or a component
    /// that file does not declare.
    /// </summary>
    /// <remarks>
    /// Fatal, for the reason <c>027</c> is. The reader drops an unresolved reference on a schema
    /// property without a word, so the member would become <c>JsonElement</c> and the build would
    /// succeed.
    /// </remarks>
    private static void FindUnresolvedFileReferences(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        foreach (var message in model.UnresolvedFileReferences)
        {
            problems.Add(new Problem(prefix + "037", message));
        }
    }

    /// <summary>
    /// A paging trait naming a member the operation does not have, or one of the wrong shape.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Fatal, and for the reason <c>027</c> is: the members generate as ordinary members either
    /// way, so the build would succeed and the operation would not page the way its contract says.
    /// </para>
    /// <para>
    /// Smithy-only today. The Smithy CLI refuses the same models, so a model built from
    /// <c>.smithy</c> sources never reaches this and a committed AST can.
    /// </para>
    /// </remarks>
    private static void FindPaginationMismatches(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        foreach (var mismatch in model.PaginationMismatches)
        {
            problems.Add(
                new Problem(
                    prefix + "035",
                    $"Operation '{mismatch.Operation}' is @paginated, and {mismatch.Detail}. The "
                        + "members generate as ordinary members, so the operation would build and not "
                        + "page the way the model says."
                )
            );
        }
    }

    public static IReadOnlyList<Problem> Find(ServiceSpecModel model, string diagnosticPrefix)
    {
        var problems = new List<Problem>();

        FindUnresolvedFileReferences(model, diagnosticPrefix, problems);
        FindDanglingReferences(model, diagnosticPrefix, problems);
        FindPaginationMismatches(model, diagnosticPrefix, problems);
        FindDuplicateSchemaNames(model, diagnosticPrefix, problems);
        FindUnresolvableChoices(model, diagnosticPrefix, problems);
        FindMixedEnums(model, diagnosticPrefix, problems);
        FindUnmappedKeywords(model, diagnosticPrefix, problems);
        FindUnboundPathTokens(model, diagnosticPrefix, problems);
        FindMessagePackKeys(model, diagnosticPrefix, problems);
        FindMessagePackUnions(model, diagnosticPrefix, problems);
        FindValidationBodiesWithoutFieldErrors(model, diagnosticPrefix, problems);
        FindUnstreamedItems(model, diagnosticPrefix, problems);

        foreach (var schema in model.Schemas)
        {
            var typeName = NamingHelper.ToPascalCase(schema.Name);

            foreach (var property in schema.Properties)
            {
                // The parser has already renamed the member; compare against the wire name to see
                // whether it had to.
                if (NamingHelper.ToPascalCase(property.Name) != typeName)
                {
                    continue;
                }

                // C# forbids it outright: CS0542, "member names cannot be the same as their
                // enclosing type". The emitted record would be
                // "record Message(string Message)", which is not a compilable declaration.
                problems.Add(
                    new Problem(
                        diagnosticPrefix + "020",
                        $"Schema '{schema.Name}' declares property '{property.Name}', which would "
                            + $"generate a member named '{typeName}' inside a type of the same name - C# does "
                            + $"not allow that (CS0542). The member is generated as '{property.MemberName}'; "
                            + "the wire name is unchanged.",
                        fatal: false
                    )
                );
            }
        }

        return problems;
    }

    /// <summary>
    /// A member the keyed serializer has no index for, and two members sharing one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Nothing is invented, and that is the whole of the design.</b> A keyed wire format is
    /// worth having because the key is stable: a client generated last month and a server built
    /// today agree about field identity without agreeing about anything else. An index assigned
    /// from declaration order moves the moment a property is inserted above it, and the document
    /// diff that moved it reads as an addition. An index hashed from the name is stable and
    /// collides, which is the same failure arriving at a different time.
    /// </para>
    /// <para>
    /// So an unkeyed property is a build error naming the property and the next free index, and
    /// the author writes it into the contract once. Verbose, and nothing moves by accident.
    /// </para>
    /// <para>
    /// Only under <see cref="SpecSerializer.MessagePackKeyed"/>. The named mode identifies a member
    /// by its name and the JSON mode has no MessagePack attributes at all, so an index is
    /// meaningless in both - and a contract carrying indices stays valid for a project that is not
    /// using them.
    /// </para>
    /// <para>
    /// A member bound to a response header is skipped. It leaves as a header rather than in the
    /// body, so it is not in the payload the keys identify - <c>SchemaEmitter</c> gives it
    /// <c>[IgnoreMember]</c>, and demanding an index for it would be demanding one for something
    /// nothing ever writes.
    /// </para>
    /// </remarks>
    private static void FindMessagePackKeys(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        if (model.Serializer != SpecSerializer.MessagePackKeyed)
        {
            return;
        }

        foreach (var schema in model.Schemas)
        {
            if (schema.Kind != SchemaKind.Object)
            {
                continue;
            }

            var taken = new Dictionary<int, string>();
            var next = 0;

            foreach (var property in schema.Properties)
            {
                if (property.IsHeaderBound || property.MessagePackIndex is not { } index)
                {
                    continue;
                }

                if (index >= next)
                {
                    next = index + 1;
                }

                if (taken.TryGetValue(index, out var first))
                {
                    problems.Add(
                        new Problem(
                            prefix + "033",
                            $"Schema '{schema.Name}' keys both '{first}' and '{property.Name}' to "
                                + $"x-message-pack-index {index}. One index identifies one member; give "
                                + "one of them another."
                        )
                    );

                    continue;
                }

                taken.Add(index, property.Name);
            }

            foreach (var property in schema.Properties)
            {
                if (property.IsHeaderBound || property.MessagePackIndex.HasValue)
                {
                    continue;
                }

                problems.Add(
                    new Problem(
                        prefix + "033",
                        $"Property '{property.Name}' of schema '{schema.Name}' declares no "
                            + "x-message-pack-index, and $(HardenedSerializer) is MessagePackKeyed. Nothing "
                            + "assigns one, because an index this build chose would move when a property is "
                            + $"added above it. Write \"x-message-pack-index: {next}\" on the property."
                    )
                );

                next++;
            }
        }
    }

    /// <summary>
    /// A <c>oneOf</c> under a MessagePack serializer, which does not carry one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A choice is a JSON-only shape here, deliberately.</b> The JSON side resolves one with a
    /// generated converter that reads a discriminator out of the payload before it knows which
    /// type to build. MessagePack binds a formatter to a static type at build and has no
    /// equivalent step, and a binary format that carries no discriminator of its own is not the
    /// place to put a choice. So the choice type gets no formatter and no
    /// <c>[MessagePackObject]</c>.
    /// </para>
    /// <para>
    /// Reported rather than left to the runtime. The failure is otherwise a
    /// <c>MessagePackSerializationException</c> on the first response that carries the choice - a
    /// 500 in front of a caller, from a contract that built clean.
    /// </para>
    /// <para>
    /// A warning, not a build error. A contract is free to declare a choice that no MessagePack
    /// operation ever answers with, and the JSON representation of it works exactly as it did; what
    /// is worth saying is that one representation of this document is short of a shape the other
    /// has.
    /// </para>
    /// </remarks>
    private static void FindMessagePackUnions(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        if (model.Serializer == SpecSerializer.Json)
        {
            return;
        }

        foreach (var schema in model.Schemas)
        {
            if (schema.Kind != SchemaKind.OneOf)
            {
                continue;
            }

            problems.Add(
                new Problem(
                    prefix + "034",
                    $"Schema '{schema.Name}' is a oneOf, and MessagePack does not carry one - a choice "
                        + "is resolved from a discriminator in the payload, which is a JSON-only shape here. "
                        + "It is generated and serialized as JSON as before; an operation that answers it as "
                        + "application/x-msgpack fails at the response. Declare that operation as JSON only.",
                    fatal: false
                )
            );
        }
    }

    /// <summary>
    /// A body declared at an operation's validation status with no member to carry the field
    /// errors.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A validation failure answers with the body the operation declares at that status, because
    /// that is what the document publishes there. <see cref="ValidationErrorBody"/> fills its
    /// <c>errors</c> array or map, or puts the errors' summary in its <c>detail</c> or a Smithy
    /// error's <c>message</c>. A body with none of those answers with the status alone, and a
    /// client cannot tell its user which field to fix.
    /// </para>
    /// <para>
    /// A warning, because the body is what the contract says and the build is right to send it.
    /// Once per schema and status, naming the operations, because one <c>Problem</c> is usually
    /// declared by every operation. An operation with no parameter and no body cannot fail
    /// validation, so it is not named. A body with a required member nothing can fill is not
    /// named either: no shared instance of it exists, so the failure answers with
    /// <c>RequestValidationError</c> and its field list.
    /// </para>
    /// </remarks>
    private static void FindValidationBodiesWithoutFieldErrors(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        var found = new List<(string Schema, int Status, List<string> Operations)>();

        foreach (var service in model.Services)
        {
            foreach (var operation in service.Operations)
            {
                if (
                    !ValidationErrorBody.CanFail(operation)
                    || ValidationErrorBody.SchemaFor(operation, model.Schemas) is not { } schema
                )
                {
                    continue;
                }

                var status = ValidationErrorBody.Status(operation);

                if (ValidationErrorBody.Arguments(model.Schemas, schema, status, "") != null)
                {
                    continue;
                }

                var index = found.FindIndex(entry =>
                    entry.Schema == schema && entry.Status == status
                );

                if (index == -1)
                {
                    found.Add((schema, status, new List<string>()));
                    index = found.Count - 1;
                }

                found[index].Operations.Add(operation.OperationId);
            }
        }

        foreach (var entry in found)
        {
            problems.Add(
                new Problem(
                    prefix + "039",
                    $"Schema '{entry.Schema}' is the body {string.Join(", ", entry.Operations)} "
                        + $"declare at {entry.Status}, which is the status a validation failure answers "
                        + "with, and it has no member to carry the field errors. The failure answers with "
                        + "the status alone. Declare an 'errors' array or map, or a 'detail' string, on "
                        + "the schema.",
                    fatal: false
                )
            );
        }
    }

    /// <summary>
    /// Two schemas that would generate one C# type.
    /// </summary>
    /// <remarks>
    /// Reachable now that objects written inline are lifted into named schemas: <c>Pet</c> with an
    /// inline <c>address</c> synthesizes <c>PetAddress</c>, which a document is free to have
    /// declared already. Renaming one of them silently would give the author a public type they did
    /// not write and cannot find in their specification, so they are told instead.
    ///
    /// <para>
    /// Also catches two declared schemas whose names differ only in a way PascalCasing removes -
    /// <c>pet_address</c> and <c>petAddress</c> - which produced a duplicate type declaration that
    /// only surfaced as CS0101 in generated code.
    /// </para>
    /// </remarks>
    private static void FindDuplicateSchemaNames(
        ServiceSpecModel model,
        string prefix,
        List<Problem> problems
    )
    {
        var seen = new Dictionary<string, string>();

        foreach (var schema in model.Schemas)
        {
            var typeName = NamingHelper.ToPascalCase(schema.Name);

            if (seen.TryGetValue(typeName, out var first))
            {
                // Both kinds of collision are resolved before this runs - synthesized names are
                // made unique as they are invented, declared ones are renamed afterwards. This is
                // the assertion that neither missed, and it does not stop the build, because a
                // duplicate type name surfaces immediately as CS0101 anyway.
                problems.Add(
                    new Problem(
                        prefix + "021",
                        $"Schemas '{first}' and '{schema.Name}' both generate a type named "
                            + $"'{typeName}', which should have been resolved automatically. Rename one of "
                            + "them in the document.",
                        fatal: false
                    )
                );

                continue;
            }

            seen.Add(typeName, schema.Name);
        }
    }
}
