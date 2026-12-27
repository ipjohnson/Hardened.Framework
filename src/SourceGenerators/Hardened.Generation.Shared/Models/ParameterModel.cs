namespace Hardened.Generation.Models;

internal class ParameterModel : IEquatable<ParameterModel>, IConstraintFacets
{
    public string Name { get; set; } = "";
    public string In { get; set; } = "";
    public bool IsRequired { get; set; }

    /// <summary>
    /// The schema's <c>nullable</c>. Orthogonal to <see cref="IsRequired"/> in OpenAPI 3.0: a value
    /// may be required to be present and still permitted to be null.
    /// </summary>
    public bool IsNullable { get; set; }

    /// <summary>
    /// Whether the generated C# type is nullable — required-and-nullable is <c>string?</c> too.
    /// </summary>
    /// <remarks>
    /// An optional parameter with a <see cref="Default"/> the binder can pass is never null when
    /// the handler sees it, because an absent value arrives as the default. Only <c>nullable</c>
    /// makes that one nullable.
    /// </remarks>
    public bool IsCSharpNullable => (!IsRequired && !HasBoundDefault) || IsNullable;

    /// <summary>
    /// Whether <see cref="Default"/> renders as a C# constant of the parameter's type, which is
    /// what the binder hands <c>ParseWithDefault</c>.
    /// </summary>
    public bool HasBoundDefault =>
        DefaultLiteral.Format(Default, TypeMapper.MapParameterToCSharpType(this)) != null;

    /// <summary>
    /// Whether the generated parameter carries <c>= default</c>. Requiredness alone decides this:
    /// a required-but-nullable value still has to be supplied.
    /// </summary>
    public bool HasDefault => !IsRequired;

    /// <summary>
    /// Whether a <c>[Required]</c> constraint applies. It does not when the spec permits null —
    /// ValidationModules' <c>[Required]</c> rejects null, which would refuse a value the spec
    /// allows.
    /// </summary>
    public bool ConstrainedAsRequired => IsRequired && !IsNullable;

    /// <summary>
    /// The spec's <c>default</c>, as written. Rendered into a C# literal at emit time, because what
    /// it renders as depends on the type the value lands in.
    /// </summary>
    public string? Default { get; set; }

    /// <summary>The parameter's <c>description</c>, as its <c>&lt;param&gt;</c> doc comment.</summary>
    public string? Description { get; set; }
    public string? Type { get; set; }
    public string? Format { get; set; }

    /// <summary>
    /// The C# member name, where it cannot be the camelCased wire name.
    /// </summary>
    /// <remarks>
    /// OpenAPI scopes a parameter's uniqueness to its name <em>and</em> location, so one operation
    /// may legally declare two called the same thing: Kubernetes' proxy routes take <c>path</c> in
    /// the path and <c>path</c> in the query. Both would generate one member.
    /// </remarks>
    public string? MemberNameOverride { get; set; }

    /// <summary>The name this parameter carries in generated C#.</summary>
    public string MemberName => MemberNameOverride ?? Generation.NamingHelper.ToParameterName(Name);

    public string? Ref { get; set; }
    public bool IsArray { get; set; }
    public string? ArrayItemsType { get; set; }
    public string? ArrayItemsRef { get; set; }
    public string? ArrayItemsFormat { get; set; }

    // Validation constraints
    public int? MinLength { get; set; }
    public int? MaxLength { get; set; }
    public decimal? Minimum { get; set; }
    public decimal? Maximum { get; set; }
    public bool ExclusiveMinimum { get; set; }
    public bool ExclusiveMaximum { get; set; }
    public string? Pattern { get; set; }

    /// <summary>
    /// The route-constraint name this parameter contributes to its route template, or null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set only for a <c>path</c> parameter's pattern, and only where another operation answers the
    /// same verb on the same shape of path, so that the pattern is what routes a value to one or the
    /// other. Everywhere else the pattern stays on the validation path, and a value that fails it
    /// answers 400 naming the parameter. <c>RouteConstraintEmitter</c> decides which.
    /// </para>
    /// <para>
    /// Additive to the serialized model rather than a version bump: an older file yields null,
    /// which is the behaviour before this existed.
    /// </para>
    /// </remarks>
    public string? RouteConstraint { get; set; }
    public int? MinItems { get; set; }
    public int? MaxItems { get; set; }
    public List<string>? EnumValues { get; set; }

    /// <summary>
    /// The facets a compilation read off a hand-written handler's parameter, as the inside of a
    /// schema object, or null. A described parameter states its facets in the typed members above
    /// and never sets this.
    /// </summary>
    /// <remarks>
    /// A transport field, like <see cref="MemberNameOverride"/>: the code-first web generator
    /// describes its handlers through this model on their way to the shared builder, and the
    /// document writer derives such a parameter's schema from its C# type rather than from
    /// <see cref="Type"/>, which is empty here - so the facets arrive already spelled, from the
    /// same reader that spells them for a body model's properties, and are spliced in beside the
    /// derived schema.
    /// </remarks>
    public string? SchemaFacets { get; set; }

    /// <summary>
    /// A hand-written handler parameter's C# default as a JSON literal, or null. A described
    /// parameter states its default in <see cref="Default"/> and never sets this.
    /// </summary>
    /// <remarks>
    /// A transport field, like <see cref="SchemaFacets"/>, and for the same reader.
    /// </remarks>
    public string? SchemaDefault { get; set; }

    /// <summary>
    /// Whether <c>[Required]</c> is written on a hand-written handler's parameter. Kept apart from
    /// <see cref="IsRequired"/>, which the binder reads: the constraint is the validator's to
    /// enforce and the document's to state, not a reason for the binder to refuse the request.
    /// </summary>
    public bool RequiredByConstraint { get; set; }

    /// <summary>
    /// Whether anything declared here still reaches a generated validator.
    /// </summary>
    /// <remarks>
    /// Two of these declarations are the router's rather than the validator's, and neither counts.
    /// A path parameter is present whenever the route matched, so <c>required</c> on one is a check
    /// that cannot fail; a pattern compiled into a route constraint has already refused every value
    /// that would have failed it. Counted, each one promised a 400 for an operation that declared
    /// nothing else - <c>OperationParameters</c> emits no attribute for either, so there was no
    /// validator to answer it.
    /// </remarks>
    public bool HasValidationConstraints =>
        (IsRequired && !IsPath)
        || MinLength.HasValue
        || MaxLength.HasValue
        || Minimum.HasValue
        || Maximum.HasValue
        || ExclusiveMinimum
        || ExclusiveMaximum
        || (Pattern != null && RouteConstraint == null)
        || MinItems.HasValue
        || MaxItems.HasValue
        || EnumValues is { Count: > 0 };

    /// <summary>Whether the parameter binds from a path segment.</summary>
    private bool IsPath => string.Equals(In, "path", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Every member, including the ones only the document reads.
    /// </summary>
    /// <remarks>
    /// This type rides Roslyn's incremental cache once a handler model carries it, so a member
    /// left out of equality is a member whose edit produces a cached document that no longer
    /// matches the contract. EnumValues, the refs and the array item facts were left out when
    /// nothing downstream read them; the document writer reads them now.
    /// </remarks>
    public bool Equals(ParameterModel? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;
        return Name == other.Name
            && In == other.In
            && IsRequired == other.IsRequired
            && IsNullable == other.IsNullable
            && Default == other.Default
            && Description == other.Description
            && MemberNameOverride == other.MemberNameOverride
            && Type == other.Type
            && Format == other.Format
            && Ref == other.Ref
            && IsArray == other.IsArray
            && ArrayItemsType == other.ArrayItemsType
            && ArrayItemsRef == other.ArrayItemsRef
            && ArrayItemsFormat == other.ArrayItemsFormat
            && MinLength == other.MinLength
            && MaxLength == other.MaxLength
            && Minimum == other.Minimum
            && Maximum == other.Maximum
            && ExclusiveMinimum == other.ExclusiveMinimum
            && ExclusiveMaximum == other.ExclusiveMaximum
            && Pattern == other.Pattern
            && RouteConstraint == other.RouteConstraint
            && MinItems == other.MinItems
            && MaxItems == other.MaxItems
            && SchemaFacets == other.SchemaFacets
            && SchemaDefault == other.SchemaDefault
            && RequiredByConstraint == other.RequiredByConstraint
            && SameEnumValues(other);
    }

    private bool SameEnumValues(ParameterModel other)
    {
        if (EnumValues is null || EnumValues.Count == 0)
        {
            return other.EnumValues is null || other.EnumValues.Count == 0;
        }

        if (other.EnumValues is null || other.EnumValues.Count != EnumValues.Count)
        {
            return false;
        }

        for (var i = 0; i < EnumValues.Count; i++)
        {
            if (EnumValues[i] != other.EnumValues[i])
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as ParameterModel);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = Name.GetHashCode();
            hash = (hash * 397) ^ In.GetHashCode();
            hash = (hash * 397) ^ IsRequired.GetHashCode();
            hash = (hash * 397) ^ (MinLength?.GetHashCode() ?? 0);
            hash = (hash * 397) ^ (MaxLength?.GetHashCode() ?? 0);
            hash = (hash * 397) ^ (Pattern?.GetHashCode() ?? 0);
            return hash;
        }
    }
}
