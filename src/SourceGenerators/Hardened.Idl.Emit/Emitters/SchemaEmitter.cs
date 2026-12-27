using System;
using System.Collections.Generic;
using System.Linq;
using CSharpAuthor;
using Hardened.Generation;
using Hardened.Generation.Models;
using Hardened.Idl;
using Hardened.Idl.Validation;

namespace Hardened.Idl.Emitters;

/// <summary>
/// One schema, as a record or an enum.
/// </summary>
/// <remarks>
/// Both kinds arrive as a <see cref="SchemaModel"/>, so the dispatch belongs here rather than in
/// every caller. These were two emitters when each one produced a file of its own; the split was
/// along output files rather than along input.
/// </remarks>
internal static class SchemaEmitter
{
    /// <summary>
    /// Adds the schema's type to <paramref name="container"/> and returns it, so the caller can
    /// decide anything that is not the type's own business - see <see cref="Coverage"/>.
    /// </summary>
    public static IOutputComponent? Emit(
        IConstructContainer container,
        SchemaModel schema,
        string modelsNamespace,
        PatternRegistry patterns,
        IReadOnlyList<SchemaModel>? allSchemas = null,
        ICollection<string>? streamedItems = null,
        SpecSerializer serializer = SpecSerializer.Json
    ) =>
        schema.Kind switch
        {
            SchemaKind.Object => EmitRecord(
                container,
                schema,
                modelsNamespace,
                patterns,
                allSchemas,
                serializer
            ),
            SchemaKind.Enum => EmitEnumWithConverter(container, schema, modelsNamespace),
            SchemaKind.OneOf => EmitOneOf(
                container,
                schema,
                modelsNamespace,
                allSchemas,
                streamedItems != null
                    && streamedItems.Contains(NamingHelper.ToPascalCase(schema.Name))
            ),
            _ => null,
        };

    /// <summary>
    /// The enum and the converter that maps it to the values the description declares.
    /// </summary>
    private static IOutputComponent EmitEnumWithConverter(
        IConstructContainer container,
        SchemaModel schema,
        string modelsNamespace
    )
    {
        var type = EmitEnum(container, schema, modelsNamespace);

        EnumConverterEmitter.Emit(container, schema, modelsNamespace);

        return type;
    }

    /// <summary>
    /// The choice type and the converter that resolves it, which are one thing in two declarations.
    /// </summary>
    private static IOutputComponent EmitOneOf(
        IConstructContainer container,
        SchemaModel schema,
        string modelsNamespace,
        IReadOnlyList<SchemaModel>? allSchemas,
        bool streamed
    )
    {
        var type = OneOfEmitter.Emit(container, schema, modelsNamespace, streamed);

        OneOfConverterEmitter.Emit(
            container,
            schema,
            modelsNamespace,
            allSchemas ?? System.Array.Empty<SchemaModel>()
        );

        return type;
    }

    /// <summary>
    /// A positional record, or a declaration-only one when the schema carries no properties.
    /// </summary>
    private static ClassDefinition EmitRecord(
        IConstructContainer container,
        SchemaModel schema,
        string modelsNamespace,
        PatternRegistry patterns,
        IReadOnlyList<SchemaModel>? allSchemas,
        SpecSerializer serializer
    )
    {
        var record = container.AddClass(NamingHelper.ToPascalCase(schema.Name));

        record.TypeKeyword = ClassKeyword.Record;
        record.Modifiers |= ComponentModifier.Public | ComponentModifier.Partial;

        // Sealed unless the document says something derives from it. A validator for a sealed type
        // needs no rules for a type that might inherit it, which is the whole of the win - and a
        // request or response model is the case where nothing does inherit it.
        //
        // Sealed and partial answer different questions, which is why both are set. Sealed forbids
        // deriving; partial permits extending in place, which is how an application adds an
        // interface or a computed member to a type it did not write. The response case types have
        // been emitted this way since headers landed.
        if (IsLeaf(schema, allSchemas))
        {
            record.Modifiers |= ComponentModifier.Sealed;
        }

        record.Comment = DocComment.Format(schema.Description);

        EmitMessagePackObject(record, serializer);

        if (schema.IsDeprecated)
        {
            Deprecation.Apply(record);
        }

        EmitBaseType(record, schema, modelsNamespace, allSchemas);

        var parameters = SchemaShape.Constructor(schema);
        var members = SchemaShape.Members(schema, allSchemas);

        // A member bound to a response header keeps its place on the record and leaves as a header
        // instead of in the body. The type the handler already returns is therefore the type that
        // carries the header, so nothing has to be wrapped to hold it.
        var headerBound = new List<PropertyModel>();

        foreach (var property in schema.Properties)
        {
            if (property.IsHeaderBound)
            {
                headerBound.Add(property);
            }
        }

        // A record with a body cannot be terminated with a semicolon - the two are alternative
        // declaration forms, and TerminateWithSemicolon writes the signature and stops, so members
        // set on it would never be written at all.
        record.TerminateWithSemicolon = members.Count == 0 && headerBound.Count == 0;

        // No parameters means no parameter list at all - "record Empty;" rather than "record
        // Empty();". The two are different declarations, and the second gives the type a constructor
        // the spec did not ask for.
        if (parameters.Count > 0)
        {
            var constructor = record.AddConstructor();
            constructor.IsPrimary = true;

            foreach (var property in parameters)
            {
                EmitConstructorParameter(
                    constructor,
                    property,
                    modelsNamespace,
                    patterns,
                    allSchemas,
                    serializer
                );
            }
        }

        foreach (var property in members)
        {
            EmitInitOnlyMember(record, property, modelsNamespace, serializer);
        }

        EmitApplyHeaders(record, headerBound);

        return record;
    }

    /// <summary>
    /// The interface the dispatch calls, implemented from the members bound to headers.
    /// </summary>
    /// <remarks>
    /// The same interface <c>Created&lt;T&gt;</c> implements by hand, so a generated payload and a
    /// hand-written response type reach the wire through one path. The members stay on the record
    /// and are excluded from serialization instead - see <c>EmitDirection</c> and
    /// <c>JsonTypeInfoEmitter</c> - because the handler still has to set them.
    /// </remarks>
    private static void EmitApplyHeaders(
        ClassDefinition record,
        IReadOnlyList<PropertyModel> headerBound
    )
    {
        if (headerBound.Count == 0)
        {
            return;
        }

        record.AddBaseType(
            TypeDefinition.Get("Hardened.Requests.Abstract.Responses", "IProvidesResponseHeaders")
        );

        var method = record.AddMethod("ApplyHeaders");

        method.Modifiers |= ComponentModifier.Public;
        method.AddParameter(
            new GenericTypeDefinition(
                typeof(IDictionary<,>),
                new ITypeDefinition[]
                {
                    TypeDefinition.Get(typeof(string)),
                    TypeDefinition.Get("Microsoft.Extensions.Primitives", "StringValues"),
                }
            ),
            "headers"
        );

        foreach (var property in headerBound)
        {
            // Null is a header the handler chose not to send, which is different from sending an
            // empty one - a nullable member with no value has to leave no header behind.
            if (property.IsNullable || !property.IsRequired)
            {
                method.AddIndentedStatement(
                    "if ("
                        + property.MemberName
                        + " is not null) headers[\""
                        + property.HeaderName
                        + "\"] = "
                        + property.MemberName
                );
            }
            else
            {
                method.AddIndentedStatement(
                    "headers[\"" + property.HeaderName + "\"] = " + property.MemberName
                );
            }
        }
    }

    /// <summary>One property, as a positional record parameter.</summary>
    private static void EmitConstructorParameter(
        ConstructorDefinition constructor,
        PropertyModel property,
        string modelsNamespace,
        PatternRegistry patterns,
        IReadOnlyList<SchemaModel>? allSchemas,
        SpecSerializer serializer
    )
    {
        var csType = TypeMapper.MapPropertyToCSharpType(property);
        var typeDefinition = TypeMapper.GetTypeDefinition(
            modelsNamespace,
            csType,
            property.IsCSharpNullable
        );

        var parameter = constructor.AddParameter(typeDefinition, property.MemberName);

        parameter.Comment = DocComment.Format(property.Description);

        if (property.HasDefault)
        {
            // The spec's own default where it has a constant form, and the type's otherwise.
            var literal = DefaultLiteral.Format(property.Default, csType) ?? "default";

            parameter.DefaultValue = new CodeOutputComponent(literal) { Indented = false };
        }

        // property:, because a positional record's parameter and the property it declares are one
        // syntactic position. Without the target the attribute stays on the parameter, where a
        // generator reading properties never sees it - which is what VM0051 warns about.
        EmitJsonPropertyName(parameter, property).Target = "property";
        if (EmitDirection(parameter, property) is { } direction)
        {
            direction.Target = "property";
        }

        if (EmitOmitWhenNull(parameter, property) is { } omit)
        {
            omit.Target = "property";
        }

        if (
            EmitNullRefusal(parameter, property, csType, modelsNamespace, allSchemas) is { } refusal
        )
        {
            refusal.Target = "property";
        }

        if (EmitMessagePackMember(parameter, property, serializer) is { } key)
        {
            key.Target = "property";
        }

        // Required, except where the type already guarantees it - see
        // TypeMapper.IsNonNullableValueType.
        var emitRequired =
            property.ConstrainedAsRequired
            && !TypeMapper.IsNonNullableValueType(csType, allSchemas);

        // Presence is the deserializer's job; content is the validator's.
        //
        // A required member of a value type gets no [Required] - the validation generator would
        // emit `value.x is null` against an int, which is CS0037 - so absence used to become
        // default(T) in silence: an omitted enum became its first declared member and the API
        // answered 201 with a value the caller never sent. [JsonRequired] rather than a nullable
        // member, so the model's shape is unchanged and a handler still reads an int.
        //
        // A required reference member carries it too. It used to be left to [Required] alone,
        // because the validator aggregates and the deserializer was thought to stop at the first
        // fault - but System.Text.Json aggregates missing members as well, and splitting the one
        // question across two layers meant whichever fired first hid the other's answer. A body
        // that omitted an integer and three strings was told about the integer, and the three
        // strings arrived one round trip later. Asked in one place, all four come back at once.
        //
        // Emitted here *and* as IsRequired in JsonTypeInfoEmitter, because the two deserializers
        // read different things: the reflection-based one reads this attribute, and the
        // source-generated resolver builds JsonPropertyInfo by hand and never sees it. readOnly is
        // enforced twice for the same reason - a null Setter there, [ResponseOnly] here.
        if (property.ConstrainedAsRequired)
        {
            parameter
                .AddAttribute(
                    TypeDefinition.Get("System.Text.Json.Serialization", "JsonRequiredAttribute")
                )
                .Target = "property";
        }

        foreach (
            var constraint in ConstraintAttributes.ForProperty(
                property,
                emitRequired,
                patterns,
                csType
            )
        )
        {
            ValidationEmitter.Apply(parameter, constraint).Target = "property";
        }

        // Descend into a value that carries constraints of its own.
        //
        // This was emitted on an operation's body parameter and nowhere else, so a constraint on
        // an array's items or on a nested object was generated, registered in DI, and never
        // called: `lines: [{quantity: 0}]` against `minimum: 1` was accepted and the order placed.
        // Only the mark was missing - ValidationModules already validates each element of a
        // collection and each value of a dictionary, indexed, once told to.
        //
        // Guarded rather than unconditional: naming a validator the validation generator declined
        // to emit is CS0234 in a file nobody can edit. NestedValidation is where both sides ask.
        if (NestedValidation.Descends(property, allSchemas, patterns))
        {
            ValidationEmitter
                .Apply(
                    parameter,
                    new ConstraintAttributes.Model(
                        ConstraintAttributes.ValidateNested(),
                        System.Array.Empty<string>()
                    )
                )
                .Target = "property";
        }
    }

    /// <summary>
    /// One <c>readOnly</c> property, as an init-only member.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Outside the constructor is what makes it read-only on the wire: deserialization populates a
    /// record through its constructor, and <c>JsonTypeInfoEmitter</c> gives the property no setter,
    /// so a client sending the value has it discarded. The application still assigns it, through
    /// <c>init</c> - <c>body with { Id = NewId() }</c> - because that is a C# initializer and the
    /// JSON resolver plays no part in it.
    /// </para>
    /// <para>
    /// Non-nullable properties are initialized to <c>default!</c>. The value is null between
    /// construction and the <c>with</c> that populates it, which is a window only the deserializer
    /// sees; typing it nullable instead would push a null check onto every consumer reading a field
    /// the specification says is always present in a response.
    /// </para>
    /// <para>
    /// No validation constraints - see <see cref="PropertyModel.Constrained"/>.
    /// </para>
    /// </remarks>
    private static void EmitInitOnlyMember(
        ClassDefinition record,
        PropertyModel property,
        string modelsNamespace,
        SpecSerializer serializer
    )
    {
        var csType = TypeMapper.MapPropertyToCSharpType(property);
        var typeDefinition = TypeMapper.GetTypeDefinition(
            modelsNamespace,
            csType,
            property.IsCSharpNullable
        );

        var member = record.AddProperty(typeDefinition, property.MemberName);

        member.Modifiers |= ComponentModifier.Public;
        member.Set = new PropertyMethodDefinition { IsInit = true };
        member.Comment = DocComment.Format(property.Description);

        if (!property.IsCSharpNullable)
        {
            member.DefaultValue = new CodeOutputComponent("default!") { Indented = false };
        }

        EmitJsonPropertyName(member, property);
        EmitDirection(member, property);
        EmitOmitWhenNull(member, property);
        EmitMessagePackMember(member, property, serializer);
    }

    /// <summary>
    /// The base a derived record inherits, and the arguments it passes to it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A derived schema carries its base's properties as well as its own - <c>allOf</c> merges them
    /// - so the record declares all of them positionally and forwards the base's share. That is the
    /// standard shape for record inheritance: <c>record Dog(string PetType, string Name, string
    /// Breed) : Pet(PetType, Name)</c> declares <c>Breed</c> and inherits the other two rather than
    /// redeclaring them.
    /// </para>
    /// <para>
    /// The arguments are ordered by the base's declaration order, not this schema's. The two agree
    /// on membership but not necessarily on order, since each sorts its own required properties
    /// first.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Whether nothing in the document derives from <paramref name="schema"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two ways a schema is a base, and both disqualify it. Another schema names it as its
    /// <c>BaseRef</c> - an <c>allOf</c> that composes it - or it declares a discriminator, which
    /// makes it a polymorphic base whether or not this slice of the document happens to contain
    /// anything mapped to it.
    /// </para>
    /// <para>
    /// <b>Unknown means unsealed.</b> <paramref name="allSchemas"/> is optional, and a caller that
    /// passes nothing is not saying the schema is a leaf - it is saying it does not know. Sealing on
    /// no evidence would emit a type a later slice cannot derive from, and the failure would land in
    /// the consumer's build rather than here.
    /// </para>
    /// <para>
    /// Compared on the pascal-cased name, the same way <see cref="SchemaShape.Base"/> resolves one,
    /// so the two agree about what a reference points at rather than agreeing by inspection.
    /// </para>
    /// </remarks>
    private static bool IsLeaf(SchemaModel schema, IReadOnlyList<SchemaModel>? allSchemas)
    {
        if (allSchemas == null || schema.IsPolymorphicBase)
        {
            return false;
        }

        var name = NamingHelper.ToPascalCase(schema.Name);

        foreach (var candidate in allSchemas)
        {
            if (candidate.BaseRef == null)
            {
                continue;
            }

            if (NamingHelper.ToPascalCase(TypeMapper.GetRefName(candidate.BaseRef)) == name)
            {
                return false;
            }
        }

        return true;
    }

    private static void EmitBaseType(
        ClassDefinition record,
        SchemaModel schema,
        string modelsNamespace,
        IReadOnlyList<SchemaModel>? allSchemas
    )
    {
        if (schema.BaseRef == null)
        {
            return;
        }

        var baseName = NamingHelper.ToPascalCase(TypeMapper.GetRefName(schema.BaseRef));
        var baseType = TypeDefinition.Get(modelsNamespace, baseName);

        var baseSchema = SchemaShape.Base(schema, allSchemas);

        // The base's own constructor parameters, which is not the same as its property list: a
        // readOnly property is a member the derived record inherits rather than an argument it
        // passes.
        var inherited =
            baseSchema == null ? new List<PropertyModel>() : SchemaShape.Constructor(baseSchema);

        if (inherited.Count == 0)
        {
            record.AddBaseType(baseType);

            return;
        }

        var arguments = new List<IOutputComponent>();

        foreach (var property in inherited)
        {
            arguments.Add(new CodeOutputComponent(property.MemberName) { Indented = false });
        }

        record.AddBaseType(baseType, arguments.ToArray());
    }

    /// <summary>
    /// Pins the wire name to what the spec said, rather than to whatever a naming policy makes of
    /// the C# name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Emitted for every property, not only where the two differ. The name in the document is the
    /// contract; deriving it from the C# identifier means the contract depends on a
    /// <c>JsonSerializerOptions</c> setting an application is free to change.
    /// </para>
    /// <para>
    /// The two serialization paths disagreed without it. <c>JsonTypeInfoEmitter</c> writes
    /// <c>PropertyName</c> straight from the spec, so the AOT resolver was always right, while
    /// <c>SystemTextJsonResponseSerializer</c> runs reflection over <c>JsonSerializerDefaults.Web</c>
    /// and camel-cases the C# name. A spec property <c>random_number</c> became <c>RandomNumber</c>,
    /// which the resolver reported as <c>random_number</c> and reflection as <c>randomNumber</c> -
    /// one spec, two wire formats, decided by which serializer an application happened to register.
    /// Nothing caught it because every spec in this repository is already camelCase, where the round
    /// trip is lossless.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// The caller sets <c>Target</c>: a positional record parameter needs <c>property:</c> to reach
    /// the property it declares, while a member declared in the body is already the property.
    /// </remarks>
    /// <summary>
    /// Which direction the description says the value travels, where it says so.
    /// </summary>
    /// <remarks>
    /// Documentation rather than a missing accessor. Withholding one was how this used to be
    /// expressed, and it made the value unreachable in the direction the contract does allow - a
    /// response's <c>created_at</c> was dropped on the way in, a request's password could not be
    /// written on the way out. See <c>ResponseOnlyAttribute</c>.
    /// </remarks>
    private static AttributeDefinition? EmitDirection(
        BaseOutputComponent target,
        PropertyModel property
    )
    {
        // Bound to a header, so it is not in the body in either direction. [JsonIgnore] rather than
        // one of the direction attributes, which say "one direction only" rather than "neither".
        if (property.IsHeaderBound)
        {
            return target.AddAttribute(
                TypeDefinition.Get("System.Text.Json.Serialization", "JsonIgnoreAttribute")
            );
        }

        if (!property.IsReadOnly && !property.IsWriteOnly)
        {
            return null;
        }

        return target.AddAttribute(
            TypeDefinition.Get(
                "Hardened.Requests.Abstract.Attributes",
                property.IsReadOnly ? "ResponseOnlyAttribute" : "RequestOnlyAttribute"
            )
        );
    }

    /// <summary>
    /// <c>[MessagePackObject]</c>, where the project asked for MessagePack.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>true</c> under the named mode is <c>keyAsPropertyName</c>: a member is identified on the
    /// wire by a name rather than by an integer. Which name is <see cref="EmitMessagePackMember"/>'s
    /// answer, and it is the document's rather than the member's. Under the keyed mode the argument
    /// is absent and every member carries an index instead.
    /// </para>
    /// <para>
    /// The record is already <c>partial</c>, which MessagePack's own source generator needs to
    /// reach the members it writes a formatter from. Nothing here has to arrange that.
    /// </para>
    /// </remarks>
    private static AttributeDefinition? EmitMessagePackObject(
        ClassDefinition record,
        SpecSerializer serializer
    ) =>
        serializer switch
        {
            SpecSerializer.MessagePackNamed => record.AddAttribute(
                TypeDefinition.Get("MessagePack", "MessagePackObjectAttribute"),
                new CodeOutputComponent("true") { Indented = false }
            ),
            SpecSerializer.MessagePackKeyed => record.AddAttribute(
                TypeDefinition.Get("MessagePack", "MessagePackObjectAttribute")
            ),
            _ => null,
        };

    /// <summary>
    /// What MessagePack is told about one member: its key, or that it is not on the wire.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>[IgnoreMember]</c> for a member bound to a response header, under either MessagePack
    /// mode, for the reason <see cref="EmitDirection"/> gives it <c>[JsonIgnore]</c>: it leaves as
    /// a header rather than in the body, so it is in neither payload. It cannot simply be left
    /// unannotated - a keyed object demands an answer for every member, and the named mode would
    /// otherwise write the header into the body under its own name.
    /// </para>
    /// <para>
    /// <c>[Key(n)]</c> for everything else under the keyed mode, from the index the contract
    /// stated.
    /// </para>
    /// <para>
    /// <c>[Key("name")]</c> under the named mode, with the name the document publishes rather than
    /// the C# member's. <c>keyAsPropertyName</c> on its own writes the member name, and the member
    /// name here is a PascalCasing of the wire name - so a contract declaring <c>unit_price</c>
    /// would go out as <c>UnitPrice</c>, agreeing with a generated client only for as long as two
    /// unrelated PascalCase implementations agree. The document states the name; both ends pin it,
    /// the way <c>[JsonPropertyName]</c> already pins it for JSON.
    /// </para>
    /// <para>
    /// An unkeyed body property under the keyed mode never reaches here - it is a build error
    /// against the contract, raised before anything is emitted, because an index this emitter
    /// invented would move the next time a property was inserted above it. See
    /// <c>SpecDiagnostics</c>.
    /// </para>
    /// </remarks>
    private static AttributeDefinition? EmitMessagePackMember(
        BaseOutputComponent target,
        PropertyModel property,
        SpecSerializer serializer
    )
    {
        if (serializer == SpecSerializer.Json)
        {
            return null;
        }

        if (property.IsHeaderBound)
        {
            return target.AddAttribute(TypeDefinition.Get("MessagePack", "IgnoreMemberAttribute"));
        }

        if (serializer == SpecSerializer.MessagePackNamed)
        {
            return target.AddAttribute(
                TypeDefinition.Get("MessagePack", "KeyAttribute"),
                new CodeOutputComponent($"\"{property.Name}\"") { Indented = false }
            );
        }

        return property.MessagePackIndex is { } index
            ? target.AddAttribute(
                TypeDefinition.Get("MessagePack", "KeyAttribute"),
                new CodeOutputComponent(
                    index.ToString(System.Globalization.CultureInfo.InvariantCulture)
                )
                {
                    Indented = false,
                }
            )
            : null;
    }

    private static AttributeDefinition EmitJsonPropertyName(
        BaseOutputComponent parameter,
        PropertyModel property
    ) =>
        parameter.AddAttribute(
            TypeDefinition.Get("System.Text.Json.Serialization", "JsonPropertyNameAttribute"),
            new CodeOutputComponent($"\"{property.Name}\"") { Indented = false }
        );

    /// <summary>
    /// Absent rather than null, for a member the description declares optional and not nullable.
    /// </summary>
    /// <remarks>
    /// <para>
    /// See <see cref="PropertyModel.OmittedWhenNull"/> for what the two words mean together and
    /// what reading a null cost. A server that publishes a document must not answer a body that
    /// document forbids.
    /// </para>
    /// <para>
    /// Emitted here <em>and</em> as <c>IgnoreCondition</c> in <c>JsonTypeInfoEmitter</c>, the way
    /// <c>[JsonRequired]</c> is: the reflection-based serializer reads this attribute, and the
    /// source-generated resolver builds <c>JsonPropertyInfo</c> by hand and never sees it.
    /// </para>
    /// </remarks>
    private static AttributeDefinition? EmitOmitWhenNull(
        BaseOutputComponent target,
        PropertyModel property
    ) =>
        property.OmittedWhenNull
            ? target.AddAttribute(
                TypeDefinition.Get("System.Text.Json.Serialization", "JsonIgnoreAttribute"),
                new CodeOutputComponent(
                    "Condition = global::System.Text.Json.Serialization."
                        + "JsonIgnoreCondition.WhenWritingNull"
                )
                {
                    Indented = false,
                }
            )
            : null;

    /// <summary>
    /// <c>NonNullableMemberConverter</c>, for a member a request may leave out and may not send as
    /// <c>null</c>.
    /// </summary>
    /// <remarks>
    /// See <see cref="PropertyModel.RefusesNull"/>. The converter's type argument is the member's
    /// type as System.Text.Json sees it: a value type keeps its <c>?</c>, and a reference type's
    /// annotation is not part of its type. Emitted here and as <c>Converter</c> in
    /// <c>JsonTypeInfoEmitter</c>, the way <c>[JsonRequired]</c> is.
    /// </remarks>
    private static AttributeDefinition? EmitNullRefusal(
        BaseOutputComponent target,
        PropertyModel property,
        string csType,
        string modelsNamespace,
        IReadOnlyList<SchemaModel>? allSchemas
    )
    {
        if (!property.RefusesNull)
        {
            return null;
        }

        var memberType = TypeMapper.GetTypeDefinition(
            modelsNamespace,
            csType,
            TypeMapper.IsNonNullableValueType(csType, allSchemas)
        );

        return target.AddAttribute(
            TypeDefinition.Get("System.Text.Json.Serialization", "JsonConverterAttribute"),
            SyntaxHelpers.TypeOf(
                new GenericTypeDefinition(
                    TypeDefinitionEnum.ClassDefinition,
                    NullRefusalNamespace,
                    NullRefusalConverter,
                    new[] { memberType }
                )
            )
        );
    }

    internal const string NullRefusalNamespace = "Hardened.Requests.Runtime.Serializer";

    internal const string NullRefusalConverter = "NonNullableMemberConverter";

    private static EnumDefinition EmitEnum(
        IConstructContainer container,
        SchemaModel schema,
        string modelsNamespace
    )
    {
        var enumDefinition = container.AddEnum(NamingHelper.ToPascalCase(schema.Name));

        enumDefinition.Modifiers |= ComponentModifier.Public;
        enumDefinition.Comment = DocComment.Format(schema.Description);

        if (schema.IsDeprecated)
        {
            Deprecation.Apply(enumDefinition);
        }

        // The wire values are the description's; the member names are C#. The generated converter is
        // what keeps the two in step, so it is not optional decoration.
        //
        // It names that converter rather than JsonStringEnumConverter, which was here before and is
        // wrong whenever the two differ: JsonStringEnumConverter writes the C# member name, so a
        // value declared as "dog" left as "Dog". The generated converter was already emitted beside
        // every enum and registered in the resolver - but an attribute on the type wins over a
        // converter the resolver supplies, so the resolver's was never consulted.
        //
        // Unexercised until a Smithy model arrived: an OpenAPI enum declared inline on a property
        // maps to string and generates no enum at all, and the OpenAPI fixture has only those. Every
        // Smithy enum is a named shape, so every one of them hit it.
        enumDefinition.AddAttribute(
            TypeDefinition.Get("System.Text.Json.Serialization", "JsonConverterAttribute"),
            new CodeOutputComponent(
                $"typeof(global::{modelsNamespace}.{EnumConverterEmitter.ConverterName(schema.Name)})"
            )
            {
                Indented = false,
            }
        );

        // An integer enum's members are its declared numbers, so the C# member carries the value it
        // stands for rather than a position. A string enum's numbering is meaningless and stays
        // implicit, which keeps every existing generated enum byte-identical.
        var underlying = EnumWireForm.UnderlyingType(schema);

        if (underlying != null)
        {
            enumDefinition.BaseType = TypeDefinition.Get("System", "Int64");
        }

        var numeric = EnumWireForm.IsNumeric(schema);

        // Allocated, not derived - see NameAllocator. Two wire values can reach C# as one member
        // name, and deciding that here would be deciding it in one of the places that used to.
        var members = EnumWireForm.MemberNames(schema);

        for (var index = 0; index < members.Count; index++)
        {
            // The literal itself, not a component wrapping it - AddValue renders the argument with
            // ToString(), so a component lands in the output as its own type name.
            if (numeric)
            {
                enumDefinition.AddValue(members[index], schema.EnumValues[index]);
            }
            else
            {
                enumDefinition.AddValue(members[index]);
            }
        }

        return enumDefinition;
    }
}
