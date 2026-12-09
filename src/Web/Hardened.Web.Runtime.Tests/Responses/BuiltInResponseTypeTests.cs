using System.Reflection;
using Hardened.Requests.Abstract.Responses;
using Hardened.Web.Runtime.Responses;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Responses;

/// <summary>
/// The built-in response types, and the two facts every one of them has to get right.
///
/// <para>
/// A type's status is a wire contract twice over: it is what the pipeline writes, and it is what
/// the generator reads to describe the endpoint in a document. Those come from two different places
/// - <c>[HttpStatus]</c> and <c>IHttpStatusResponse.Status</c> - which is deliberate, because one is
/// readable at compile time and the other without reflection at run time. The hazard that creates
/// is that they can disagree, and a document promising a 404 for a type that writes a 409 is worse
/// than either alone. The first test here is the one that makes that impossible to ship.
/// </para>
/// </summary>
public class BuiltInResponseTypeTests
{
    /// <summary>
    /// Every built-in response type, found by reflection rather than listed, so a type added later
    /// is covered by these without anyone remembering to add it.
    /// </summary>
    public static IEnumerable<Type> BuiltInResponseTypes => Carrying(typeof(IHttpStatusResponse));

    /// <summary>
    /// Every status marker, which carries the same attribute and answers a different question.
    /// </summary>
    /// <remarks>
    /// A marker is a status as a type, for <c>Status&lt;TCode, TBody&gt;</c> to close over - it is
    /// not a response and never reaches the wire, so the response invariants below do not apply to
    /// it and its own two do.
    /// </remarks>
    public static IEnumerable<Type> StatusMarkers => Carrying(typeof(IStatusCode));

    /// <remarks>
    /// The contract is a <c>Type</c> rather than a type argument: <c>IStatusCode</c> declares a
    /// <c>static abstract</c> member, and an interface that does cannot be one (CS8920).
    /// </remarks>
    private static IEnumerable<Type> Carrying(Type contract)
    {
        var data = new List<Type>();

        foreach (var type in typeof(NotFound).Assembly.GetExportedTypes())
        {
            if (
                type.GetCustomAttribute<HttpStatusAttribute>() != null
                && contract.IsAssignableFrom(type)
            )
            {
                data.Add(type);
            }
        }

        return data;
    }

    /// <summary>
    /// The two sets above are the whole of what carries the attribute.
    /// </summary>
    /// <remarks>
    /// Both are found by reflection so nothing has to be remembered, and this is what keeps that
    /// true: a third kind of <c>[HttpStatus]</c> type would otherwise be covered by neither and
    /// silently untested.
    /// </remarks>
    [VerifyTest]
    public void EveryTypeCarryingTheAttributeIsAResponseOrAMarker()
    {
        foreach (var type in typeof(NotFound).Assembly.GetExportedTypes())
        {
            if (type.GetCustomAttribute<HttpStatusAttribute>() == null)
            {
                continue;
            }

            Assert.True(
                typeof(IHttpStatusResponse).IsAssignableFrom(type)
                    || typeof(IStatusCode).IsAssignableFrom(type),
                type.Name + " carries [HttpStatus] and is neither a response nor a marker."
            );
        }
    }

    #region status agreement

    [VerifyTest]
    [RowSource(nameof(BuiltInResponseTypes), DeterministicReplay = true)]
    public void HttpStatusAttribute_AgreesWithTheStatusProperty(Type type)
    {
        var declared = type.GetCustomAttribute<HttpStatusAttribute>()!.StatusCode;
        var instance = (IHttpStatusResponse)Instantiate(type);

        Assert.Equal(declared, instance.Status);
    }

    /// <summary>
    /// Assignability between two types in one response set has no unambiguous match order - either
    /// arm accepts the value, so which runs depends on emit order. Sealing is what removes the
    /// question, and it only works if it is true of all of them.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(BuiltInResponseTypes), DeterministicReplay = true)]
    public void BuiltInResponseType_IsSealed(Type type)
    {
        Assert.True(type.IsSealed, type.Name + " must be sealed.");
    }

    [VerifyTest]
    [RowSource(nameof(BuiltInResponseTypes), DeterministicReplay = true)]
    public void BuiltInResponseType_DeclaresItselfAsAStatusResponse(Type type)
    {
        Assert.True(
            typeof(IHttpStatusResponse).IsAssignableFrom(type),
            type.Name + " must implement IHttpStatusResponse."
        );
    }

    #endregion

    #region declared status

    /// <summary>
    /// The third place a status is written, and the one a test reads.
    /// </summary>
    /// <remarks>
    /// <c>IDeclaresStatus</c> is opt-in on a user's own response type and mandatory on a built-in
    /// one, because the testing libraries reach every built-in through it. Its value is not asserted
    /// against the attribute here: each record reads <c>Status =&gt; StatusCode</c>, so the
    /// agreement test above already covers it, and asserting it twice would only prove the record
    /// still says what it says.
    /// </remarks>
    [VerifyTest]
    [RowSource(nameof(BuiltInResponseTypes), DeterministicReplay = true)]
    public void BuiltInResponseType_DeclaresItsStatusOnTheType(Type type)
    {
        Assert.True(
            typeof(IDeclaresStatus).IsAssignableFrom(type),
            type.Name + " must implement IDeclaresStatus."
        );

        var property = (
            type.IsGenericTypeDefinition ? type.MakeGenericType(typeof(string)) : type
        ).GetProperty(
            nameof(IDeclaresStatus.StatusCode),
            BindingFlags.Public | BindingFlags.Static
        );

        Assert.NotNull(property);
        Assert.Equal(
            type.GetCustomAttribute<HttpStatusAttribute>()!.StatusCode,
            property!.GetValue(null)
        );
    }

    /// <summary>
    /// A response carrying a caller's own body can be read back, so a test can name it.
    /// </summary>
    /// <remarks>
    /// The generic forms are the ones a test asserts through - <c>Returns&lt;NotFound&lt;Problem&gt;&gt;()</c>
    /// - and each one has to be reachable that way. A new one that forgot <c>IResponseExpectation</c>
    /// would compile, ship, and only be found by whoever first tried to assert on it.
    /// </remarks>
    [VerifyTest]
    [RowSource(nameof(BuiltInResponseTypes), DeterministicReplay = true)]
    public void AGenericResponseType_CanBeReadBackFromAResponse(Type type)
    {
        if (!type.IsGenericTypeDefinition)
        {
            return;
        }

        var closed = type.MakeGenericType(typeof(string));

        Assert.Contains(
            closed.GetInterfaces(),
            contract =>
                contract.IsGenericType
                && contract.GetGenericTypeDefinition() == typeof(IResponseExpectation<>)
                && contract.GenericTypeArguments[0] == closed
        );
    }

    /// <summary>
    /// The deliberate exclusion, pinned so it stays deliberate.
    /// </summary>
    /// <remarks>
    /// Each of these states something the handler knew and no client can recover: the resource that
    /// was looked for, the detail line, the challenge. Making one an expectation would mean
    /// inventing those values on the way back, so naming one in a test is a compile error that
    /// points at the generic form instead.
    /// </remarks>
    [VerifyTest]
    public void AResponseStatingWhatTheWireDoesNotCarry_IsNotAnExpectation()
    {
        Assert.All(
            new[] { typeof(NotFound), typeof(Conflict), typeof(Unauthorized), typeof(RateLimited) },
            type =>
                Assert.DoesNotContain(
                    type.GetInterfaces(),
                    contract =>
                        contract.IsGenericType
                        && contract.GetGenericTypeDefinition() == typeof(IResponseExpectation<>)
                )
        );
    }

    #endregion

    #region status markers

    /// <summary>
    /// The marker's own version of the agreement above, and it exists for the same reason.
    /// </summary>
    /// <remarks>
    /// A marker states its status twice for the reason <c>IStatusCode</c> documents: the generator
    /// reads attributes out of metadata and cannot evaluate a property body, and the runtime reads
    /// <c>TCode.Status</c> without reflecting. On a one-line struct the drift risk is small, and
    /// this is what makes it zero.
    /// </remarks>
    [VerifyTest]
    [RowSource(nameof(StatusMarkers), DeterministicReplay = true)]
    public void StatusMarker_AttributeAgreesWithTheStaticProperty(Type type)
    {
        var declared = type.GetCustomAttribute<HttpStatusAttribute>()!.StatusCode;

        var property = type.GetProperty(
            nameof(IStatusCode.Status),
            BindingFlags.Public | BindingFlags.Static
        );

        Assert.NotNull(property);
        Assert.Equal(declared, property!.GetValue(null));
    }

    /// <summary>
    /// A marker is a type argument and nothing else, so it is a struct - which is what makes
    /// <c>TCode.Status</c> devirtualize at compile time and keeps the escape hatch AOT-safe.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(StatusMarkers), DeterministicReplay = true)]
    public void StatusMarker_IsAValueType(Type type)
    {
        Assert.True(type.IsValueType, type.Name + " must be a struct.");
    }

    /// <summary>
    /// The escape hatch itself: a status the framework ships no record for, reached by closing one
    /// generic over a marker. Two statuses are two closed types, which is the only property CS0457
    /// cares about.
    /// </summary>
    [VerifyTest]
    public void Status_TakesItsStatusFromTheMarker()
    {
        Assert.Equal(418, Read(new Status<Http.ImATeapot, string>("body")));
        Assert.Equal(423, Read(new Status<Http.Locked>()));
    }

    [VerifyTest]
    public void Status_CarriesItsBodyRatherThanItself()
    {
        Assert.Equal(
            "body",
            ((ICarriesResponseBody)new Status<Http.ImATeapot, string>("body")).Body
        );
    }

    [VerifyTest]
    public void Status_WithNoBodySerializesNothing()
    {
        Assert.False(HasBody(new Status<Http.Locked>()));
        Assert.True(HasBody(new Status<Http.ImATeapot, string>("body")));
    }

    private static int Read(IHttpStatusResponse response) => response.Status;

    #endregion

    #region statuses

    [VerifyTest]
    public void Statuses_AreTheOnesTheTypesAreNamedFor()
    {
        Assert.Equal(401, new Unauthorized().Status);
        Assert.Equal(403, new Forbidden().Status);
        Assert.Equal(404, new NotFound("todo").Status);
        Assert.Equal(409, new Conflict().Status);
        Assert.Equal(410, new Gone().Status);
        Assert.Equal(412, new PreconditionFailed().Status);
        Assert.Equal(429, new RateLimited(TimeSpan.FromSeconds(30)).Status);
        Assert.Equal(503, new ServiceUnavailable().Status);
        Assert.Equal(201, new Created<string>("v", "/things/1").Status);
        Assert.Equal(202, new Accepted().Status);
        Assert.Equal(204, new NoContent().Status);
    }

    /// <summary>
    /// A body on a 204 is not merely redundant - some clients and intermediaries reject it - and a
    /// 202 describing work that has not happened is the shape most likely to be read as a result.
    /// </summary>
    /// <remarks>
    /// Read through the interface throughout, because <c>HasBody</c> is a default interface member -
    /// only the two types that override it carry it on the type itself. That is the shape that lets
    /// a user's own response type say nothing and still mean "has a body", which is the answer for
    /// almost all of them.
    /// </remarks>
    [VerifyTest]
    public void HasBody_IsFalseOnlyForTheBodylessStatuses()
    {
        Assert.False(HasBody(new NoContent()));
        Assert.False(HasBody(new Accepted()));

        Assert.True(HasBody(new NotFound("todo")));
        Assert.True(HasBody(new Conflict()));
        Assert.True(HasBody(new Created<string>("v", "/things/1")));
    }

    private static bool HasBody(IHttpStatusResponse response) => response.HasBody;

    #endregion

    #region problem type URIs

    /// <summary>
    /// RFC 9457 makes <c>type</c> the identity of a problem kind, and a client matching on it is
    /// making a branch decision. Two problems sharing a URI would silently merge those branches.
    /// </summary>
    [VerifyTest]
    public void ProblemTypes_AreDistinctFromEachOther()
    {
        var uris = new[]
        {
            new Unauthorized().Type,
            new Forbidden().Type,
            new NotFound("todo").Type,
            new Conflict().Type,
            new Gone().Type,
            new PreconditionFailed().Type,
            new RateLimited(TimeSpan.FromSeconds(1)).Type,
            new ServiceUnavailable().Type,
        };

        Assert.Equal(uris.Length, uris.Distinct().Count());
    }

    [VerifyTest]
    public void ProblemTypes_AreAllUnderTheOnePrefix()
    {
        Assert.All(
            new[]
            {
                new Unauthorized().Type,
                new NotFound("todo").Type,
                new ServiceUnavailable().Type,
            },
            uri => Assert.StartsWith(ProblemTypes.Prefix, uri, StringComparison.Ordinal)
        );
    }

    #endregion

    /// <summary>
    /// Builds one of each with whatever its constructor asks for. Only used to read a status off an
    /// instance, so the values are placeholders and none of them is asserted on.
    /// </summary>
    private static object Instantiate(Type type)
    {
        var concrete = type.IsGenericTypeDefinition ? type.MakeGenericType(typeof(string)) : type;

        var constructor = concrete.GetConstructors().OrderBy(c => c.GetParameters().Length).First();

        var arguments = constructor
            .GetParameters()
            .Select(p =>
                p.ParameterType == typeof(string) ? "placeholder"
                : p.ParameterType == typeof(TimeSpan) ? TimeSpan.FromSeconds(1)
                : p.HasDefaultValue ? p.DefaultValue
                : Activator.CreateInstance(p.ParameterType)
            )
            .ToArray();

        return constructor.Invoke(arguments);
    }
}
