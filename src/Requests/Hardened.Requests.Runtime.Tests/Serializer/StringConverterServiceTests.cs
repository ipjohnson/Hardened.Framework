using System.Globalization;
using Hardened.Requests.Abstract.Serializer;
using Hardened.Requests.Runtime.Errors;
using Hardened.Requests.Runtime.Serializer;
using Hardened.Requests.Runtime.Validation;
using Microsoft.Extensions.Primitives;
using NSubstitute;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.Serializer;

public class StringConverterServiceTests
{
    private readonly StringConverterService _service;

    public StringConverterServiceTests()
    {
        _service = new StringConverterService(Array.Empty<IStringConverter>());
    }

    [VerifyTest]
    public void ParseRequired_ReturnsParsedInt()
    {
        var result = _service.ParseRequired<int>("42", "testValue");
        Assert.Equal(42, result);
    }

    [VerifyTest]
    public void ParseRequired_ReturnsParsedLong()
    {
        var result = _service.ParseRequired<long>("9999999999", "testValue");
        Assert.Equal(9999999999L, result);
    }

    [VerifyTest]
    public void ParseRequired_ReturnsParsedGuid()
    {
        var guid = Guid.NewGuid();
        var result = _service.ParseRequired<Guid>(guid.ToString(), "testValue");
        Assert.Equal(guid, result);
    }

    [VerifyTest]
    public void ParseRequired_ReturnsParsedDateTime()
    {
        var result = _service.ParseRequired<DateTime>("2024-01-15", "testValue");
        Assert.Equal(new DateTime(2024, 1, 15), result);
    }

    [VerifyTest]
    public void ParseRequired_ReturnsParsedString()
    {
        var result = _service.ParseRequired<string>("hello", "testValue");
        Assert.Equal("hello", result);
    }

    [VerifyTest]
    public void ParseRequired_ReturnsParsedBool()
    {
        var result = _service.ParseRequired<bool>("true", "testValue");
        Assert.True(result);
    }

    /// <summary>
    /// The nullable shapes, which are what a generated binder actually calls.
    /// </summary>
    /// <remarks>
    /// An optional parameter is emitted as <c>ParseOptional&lt;int?&gt;</c>, not
    /// <c>ParseOptional&lt;int&gt;</c>, so the type argument is the nullable one and the conversion
    /// takes a different branch from the required case. Asserting the required forms alone left
    /// that branch to the integration tests.
    /// </remarks>
    [VerifyTest]
    public void ParseOptional_ReturnsParsedNullableInt()
    {
        var result = _service.ParseOptional<int?>("42", "testValue");
        Assert.Equal(42, result);
    }

    [VerifyTest]
    public void ParseOptional_ReturnsParsedNullableLong()
    {
        var result = _service.ParseOptional<long?>("9999999999", "testValue");
        Assert.Equal(9999999999L, result);
    }

    [VerifyTest]
    public void ParseOptional_ReturnsParsedNullableGuid()
    {
        var guid = Guid.NewGuid();
        var result = _service.ParseOptional<Guid?>(guid.ToString(), "testValue");
        Assert.Equal(guid, result);
    }

    [VerifyTest]
    public void ParseOptional_ReturnsParsedNullableBool()
    {
        var result = _service.ParseOptional<bool?>("false", "testValue");
        Assert.False(result);
    }

    [VerifyTest]
    public void ParseOptional_ReturnsParsedNullableDateTime()
    {
        var result = _service.ParseOptional<DateTime?>("2024-01-15", "testValue");
        Assert.Equal(new DateTime(2024, 1, 15), result);
    }

    [VerifyTest]
    public void ParseOptional_ReturnsNull_WhenNullableValueIsAbsent()
    {
        var result = _service.ParseOptional<int?>("", "testValue");
        Assert.Null(result);
    }

    /// <summary>
    /// A malformed nullable value is still an error rather than an absent one - the distinction the
    /// class exists to keep - and the conversion branch it takes is not the required one.
    /// </summary>
    [VerifyTest]
    public void ParseOptional_Throws_WhenNullableValueIsMalformed()
    {
        Assert.Throws<ValidationException>(() =>
            _service.ParseOptional<int?>("not-a-number", "testValue")
        );
    }

    /// <summary>
    /// Culture-invariant whatever the machine is set to, which is only observable on a type whose
    /// literal form differs between cultures.
    /// </summary>
    [VerifyTest]
    public void ParseRequired_ParsesDateTimeInvariantly()
    {
        var original = Thread.CurrentThread.CurrentCulture;

        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");

            var result = _service.ParseRequired<DateTime>("2024-01-15", "testValue");

            Assert.Equal(new DateTime(2024, 1, 15), result);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }

    /// <summary>
    /// A missing required value reports under the same code a missing required property does, so a
    /// caller handling "you left something out" handles both without knowing that one came from the
    /// URL and the other from the body.
    /// </summary>
    [VerifyTest]
    [Row("")]
    [Row(null)]
    public void ParseRequired_Throws_WhenValueIsAbsent(string? value)
    {
        var ex = Assert.Throws<ValidationException>(() =>
            _service.ParseRequired<int>(value!, "testValue")
        );

        var error = Assert.Single(ex.ValidationResult.Errors);
        Assert.Equal("testValue", error.Field);
        Assert.Equal(ValidationModules.ValidationCodes.Required, error.Code);
    }

    [VerifyTest]
    public void ParseRequired_ThrowsBadRequestException_ForMalformedValue()
    {
        var ex = Assert.Throws<ValidationException>(() =>
            _service.ParseRequired<int>("not-a-number", "testValue")
        );

        var error = Assert.Single(ex.ValidationResult.Errors);
        Assert.Equal("testValue", error.Field);
        Assert.Equal("invalid", error.Code);
    }

    [VerifyTest]
    public void ParseWithDefault_ReturnsDefault_ForEmptyString()
    {
        var result = _service.ParseWithDefault("", "testValue", 99);
        Assert.Equal(99, result);
    }

    /// <summary>
    /// A default covers a value that was not sent, not one that was sent and made no sense. The
    /// second is a mistake the caller can fix, and quietly substituting a number they did not choose
    /// hides it.
    /// </summary>
    [VerifyTest]
    public void ParseWithDefault_Throws_ForMalformedValue()
    {
        var ex = Assert.Throws<ValidationException>(() =>
            _service.ParseWithDefault("not-a-number", "testValue", 99)
        );

        Assert.Equal("invalid", Assert.Single(ex.ValidationResult.Errors).Code);
    }

    [VerifyTest]
    public void ParseWithDefault_ReturnsParsedValue_WhenValid()
    {
        var result = _service.ParseWithDefault("42", "testValue", 99);
        Assert.Equal(42, result);
    }

    [VerifyTest]
    public void ParseOptional_ReturnsNull_ForEmptyString()
    {
        var result = _service.ParseOptional<int>("", "testValue");
        Assert.Equal(default, result);
    }

    /// <summary>
    /// Optional means the caller may omit it, not that anything they send is acceptable. Returning
    /// null here made ?limit=abc and no limit at all indistinguishable, so the request went through
    /// with the parameter unset and every constraint on it silently unevaluated.
    /// </summary>
    [VerifyTest]
    public void ParseOptional_Throws_ForMalformedValue()
    {
        var ex = Assert.Throws<ValidationException>(() =>
            _service.ParseOptional<int>("not-a-number", "testValue")
        );

        Assert.Equal("invalid", Assert.Single(ex.ValidationResult.Errors).Code);
    }

    /// <summary>A 400 rather than a 500: the exception still carries its client-error lineage.</summary>
    [VerifyTest]
    public void AParseFailureIsAClientError()
    {
        Assert.IsAssignableFrom<BadRequestException>(
            Assert.ThrowsAny<Exception>(() => _service.ParseOptional<int>("nope", "testValue"))
        );
    }

    [VerifyTest]
    public void ParseOptional_ReturnsParsedValue_WhenValid()
    {
        var result = _service.ParseOptional<int>("42", "testValue");
        Assert.Equal(42, result);
    }

    #region collections

    /// <summary>
    /// One entry per repeat, which is how OpenAPI's default array style and a repeated header line
    /// both arrive.
    /// </summary>
    [VerifyTest]
    public void ParseOptionalMany_ReadsOneItemPerValue()
    {
        Assert.Equal(
            ["EUR", "GBP"],
            _service.ParseOptionalMany<string>(new StringValues(["EUR", "GBP"]), "symbols")
        );
    }

    /// <summary>
    /// And the joined spelling, which is <c>explode: false</c> and what RFC 9110 lets a recipient
    /// make of repeated header lines. Nothing in the model says which one a contract asked for, so
    /// both are read.
    /// </summary>
    [VerifyTest]
    public void ParseOptionalMany_SplitsAJoinedValue()
    {
        Assert.Equal(["EUR", "GBP"], _service.ParseOptionalMany<string>("EUR,GBP", "symbols"));
    }

    [VerifyTest]
    public void ParseOptionalMany_TrimsAroundTheSeparator()
    {
        Assert.Equal(["EUR", "GBP"], _service.ParseOptionalMany<string>("EUR, GBP", "symbols"));
    }

    [VerifyTest]
    public void ParseOptionalMany_TrimsTabs()
    {
        Assert.Equal(
            ["EUR", "GBP"],
            _service.ParseOptionalMany<string>("\tEUR,\tGBP\t", "symbols")
        );
    }

    /// <summary>
    /// RFC 9110 optional white space is a space or a tab. U+00A0, U+2029 and U+3000 are part of
    /// the item.
    /// </summary>
    [VerifyTest]
    public void ParseOptionalMany_KeepsOtherWhiteSpace()
    {
        Assert.Equal(
            ["\u00A0abc", "def\u2029", "\u3000"],
            _service.ParseOptionalMany<string>(
                new StringValues(["\u00A0abc", " def\u2029 ,\u3000"]),
                "symbols"
            )
        );
    }

    [VerifyTest]
    public void ParseOptionalMany_CombinesBothSpellings()
    {
        Assert.Equal(
            [1, 2, 3],
            _service.ParseOptionalMany<int>(new StringValues(["1", "2,3"]), "ids")
        );
    }

    [VerifyTest]
    public void ParseOptionalMany_ConvertsEachItem()
    {
        Assert.Equal([1, 2], _service.ParseOptionalMany<int>("1,2", "ids"));
    }

    /// <summary>
    /// Absent is null rather than an empty list, so a handler can tell "sent nothing" from "sent an
    /// empty list" - the distinction ParseOptional draws for every other type.
    /// </summary>
    [VerifyTest]
    public void ParseOptionalMany_ReturnsNull_WhenNothingWasSent()
    {
        Assert.Null(_service.ParseOptionalMany<string>(StringValues.Empty, "symbols"));
    }

    /// <summary>
    /// A hole is not an item. <c>?ids=1&amp;ids=&amp;ids=3</c> is two ids, and a lone <c>?ids=</c>
    /// is the empty list rather than a list containing one unparseable thing.
    /// </summary>
    [VerifyTest]
    public void ParseOptionalMany_DropsEmptyEntries()
    {
        Assert.Equal(
            [1, 3],
            _service.ParseOptionalMany<int>(new StringValues(["1", "", "3"]), "ids")
        );
    }

    [VerifyTest]
    public void ParseOptionalMany_ReturnsTheEmptyList_ForAnEmptyValue()
    {
        Assert.Empty(_service.ParseOptionalMany<int>(new StringValues(""), "ids")!);
    }

    /// <summary>An item that will not convert fails the request, as a scalar one does.</summary>
    [VerifyTest]
    public void ParseOptionalMany_Throws_ForAMalformedItem()
    {
        var exception = Assert.Throws<ValidationException>(() =>
            _service.ParseOptionalMany<int>("1,abc", "ids")
        );

        Assert.Equal("invalid", Assert.Single(exception.ValidationResult.Errors).Code);
    }

    /// <summary>Named by the parameter, not by the item, so the error points at what the caller sent.</summary>
    [VerifyTest]
    public void AMalformedItemIsReportedAgainstTheParameter()
    {
        var exception = Assert.Throws<ValidationException>(() =>
            _service.ParseOptionalMany<int>("1,abc", "ids")
        );

        Assert.Equal("ids", Assert.Single(exception.ValidationResult.Errors).Field);
    }

    [VerifyTest]
    public void ParseRequiredMany_ReadsTheItems()
    {
        Assert.Equal(["EUR", "GBP"], _service.ParseRequiredMany<string>("EUR,GBP", "symbols"));
    }

    [VerifyTest]
    public void ParseRequiredMany_Throws_WhenNothingWasSent()
    {
        var exception = Assert.Throws<ValidationException>(() =>
            _service.ParseRequiredMany<string>(StringValues.Empty, "symbols")
        );

        Assert.Equal("required", Assert.Single(exception.ValidationResult.Errors).Code);
    }

    /// <summary>
    /// A parameter that arrived with nothing in it is as absent as one that did not arrive.
    /// </summary>
    [VerifyTest]
    public void ParseRequiredMany_Throws_WhenEveryEntryIsEmpty()
    {
        Assert.Throws<ValidationException>(() =>
            _service.ParseRequiredMany<string>(new StringValues(["", ""]), "symbols")
        );
    }

    #endregion

    [VerifyTest]
    public void CustomStringConverter_IsUsedWhenRegistered()
    {
        var converter = Substitute.For<IStringConverter>();
        converter.ConvertType.Returns(typeof(int));
        converter.Convert<int>("custom-42").Returns(42);

        var service = new StringConverterService(new[] { converter });

        var result = service.ParseRequired<int>("custom-42", "testValue");

        Assert.Equal(42, result);
        converter.Received(1).Convert<int>("custom-42");
    }

    /// <summary>
    /// The types a generated binder can ask for, in one place.
    /// </summary>
    /// <remarks>
    /// Every one of these used to throw, and optional parsing swallowed the throw - so a spec
    /// declaring <c>format: date</c> produced a parameter that bound as null however the caller
    /// filled it in. Enumerated rather than sampled because the failure mode is a gap in a table,
    /// and a sample cannot show a gap.
    /// </remarks>
    [VerifyTest]
    [Row(typeof(bool), "true")]
    [Row(typeof(byte), "7")]
    [Row(typeof(sbyte), "-7")]
    [Row(typeof(short), "-300")]
    [Row(typeof(ushort), "300")]
    [Row(typeof(int), "42")]
    [Row(typeof(uint), "42")]
    [Row(typeof(long), "9999999999")]
    [Row(typeof(ulong), "9999999999")]
    [Row(typeof(float), "1.5")]
    [Row(typeof(double), "1.5")]
    [Row(typeof(decimal), "1.5")]
    [Row(typeof(char), "x")]
    [Row(typeof(string), "hello")]
    [Row(typeof(DateTime), "2024-01-15")]
    [Row(typeof(DateTimeOffset), "2024-01-15T10:30:00Z")]
    [Row(typeof(DateOnly), "2024-01-15")]
    [Row(typeof(TimeOnly), "10:30:00")]
    [Row(typeof(TimeSpan), "01:30:00")]
    [Row(typeof(Guid), "8a1b0c9d-0000-0000-0000-000000000000")]
    [Row(typeof(Uri), "https://example.com/pets")]
    public void EveryDeclarableTypeConverts(Type type, string value)
    {
        Assert.NotNull(Invoke(nameof(IStringConverterService.ParseRequired), type, value));
    }

    /// <summary>
    /// The same table serves the nullable form. Two lists would drift, and the one that drifted last
    /// time was this one - <c>Nullable&lt;int&gt;</c> matched nothing, so every optional value-type
    /// parameter bound as null whatever the caller sent.
    /// </summary>
    [VerifyTest]
    [Row(typeof(int?), "42")]
    [Row(typeof(bool?), "true")]
    [Row(typeof(double?), "1.5")]
    [Row(typeof(DateOnly?), "2024-01-15")]
    [Row(typeof(Guid?), "8a1b0c9d-0000-0000-0000-000000000000")]
    public void NullableFormsConvertToo(Type type, string value)
    {
        Assert.NotNull(Invoke(nameof(IStringConverterService.ParseOptional), type, value));
    }

    [VerifyTest]
    public void EnumsParseByNameAndIgnoreCase()
    {
        Assert.Equal(PetStatus.Available, _service.ParseRequired<PetStatus>("AVAILABLE", "status"));
    }

    /// <summary>
    /// Base64, because that is how a specification carries <c>format: byte</c> through a string
    /// position.
    /// </summary>
    [VerifyTest]
    public void ByteArraysArriveAsBase64()
    {
        Assert.Equal(
            new byte[] { 1, 2, 3 },
            _service.ParseRequired<byte[]>(Convert.ToBase64String(new byte[] { 1, 2, 3 }), "data")
        );
    }

    /// <summary>
    /// Wire values are not user input. <c>1.5</c> is one and a half wherever the server runs, and
    /// under a comma-decimal culture the machine default would have read it as fifteen.
    /// </summary>
    [VerifyTest]
    public void ParsingDoesNotFollowTheAmbientCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");

        try
        {
            Assert.Equal(1.5m, _service.ParseRequired<decimal>("1.5", "price"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>A type nothing can parse still reports as a client error rather than escaping as a 500.</summary>
    [VerifyTest]
    public void AnUnsupportedTypeReportsAsInvalid()
    {
        var ex = Assert.Throws<ValidationException>(() =>
            _service.ParseRequired<StringConverterServiceTests>("anything", "testValue")
        );

        Assert.Equal(
            ValidationModules.ValidationCodes.Invalid,
            Assert.Single(ex.ValidationResult.Errors).Code
        );
    }

    /// <summary>
    /// The reason the value would not convert survives on the exception. The caller is told the
    /// field is invalid and needs nothing more; a log with "abc is not in a correct format" beats one
    /// asserting only that something was wrong.
    /// </summary>
    [VerifyTest]
    public void TheUnderlyingParseFailureIsKept()
    {
        var ex = Assert.Throws<ValidationException>(() =>
            _service.ParseRequired<int>("not-a-number", "testValue")
        );

        Assert.IsType<FormatException>(ex.InnerException);
    }

    public enum PetStatus
    {
        Available,
        Pending,
        Sold,
    }

    private object? Invoke(string method, Type type, string value) =>
        typeof(StringConverterService)
            .GetMethod(method)!
            .MakeGenericMethod(type)
            .Invoke(_service, new object?[] { value, "testValue" });
}
