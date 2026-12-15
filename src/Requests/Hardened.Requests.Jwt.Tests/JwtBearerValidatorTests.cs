using System.Security.Cryptography;
using System.Text;
using Hardened.Requests.Abstract.Authorization;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Jwt.Testing;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using Xunit;

namespace Hardened.Requests.Jwt.Tests;

/// <summary>
/// Which tokens the validator accepts, what caller an accepted one becomes, and what a refused one
/// is told.
/// </summary>
public class JwtBearerValidatorTests
{
    private static IOptions<IJwtBearerConfiguration> Configuration(
        string grantClaim = "scope",
        bool requireSubject = true
    ) =>
        Options.Create<IJwtBearerConfiguration>(
            new JwtBearerConfiguration
            {
                Issuer = TestJwtIssuer.DefaultIssuer,
                Audience = TestJwtIssuer.DefaultAudience,
                GrantClaim = grantClaim,
                ClockSkewSeconds = 60,
                RequireSubject = requireSubject,
            }
        );

    private static (JwtBearerValidator Validator, TestJwtIssuer Issuer) Build(
        string grantClaim = "scope",
        bool requireSubject = true
    )
    {
        var configuration = Configuration(grantClaim, requireSubject);
        var issuer = new TestJwtIssuer(configuration);

        return (new JwtBearerValidator(configuration, issuer), issuer);
    }

    private static IExecutionContext Context() => Substitute.For<IExecutionContext>();

    private static async Task<AnonymousCallerPrincipal> Rejected(
        JwtBearerValidator validator,
        string token
    )
    {
        var answer = await validator.Validate(token, Context());

        var rejected = Assert.IsType<AnonymousCallerPrincipal>(answer);

        Assert.True(rejected.CredentialRejected);

        return rejected;
    }

    [VerifyTest]
    public async Task AnAcceptedTokenIsItsCaller()
    {
        var (validator, issuer) = Build();

        var token = issuer.Token(jwt =>
        {
            jwt.Subject = "ada";
            jwt.Grants = ["notes:read", "notes:write"];
            jwt.Claims["tenant"] = "acme";
        });

        var caller = await validator.Validate(token, Context());

        Assert.NotNull(caller);
        Assert.True(caller.IsAuthenticated);
        Assert.Equal(JwtBearerValidator.SchemeName, caller.AuthenticationScheme);
        Assert.Equal("ada", caller.Subject);
        Assert.Equal(TestJwtIssuer.DefaultIssuer, caller.Issuer);
        Assert.Equal(["notes:read", "notes:write"], caller.Grants.Order(StringComparer.Ordinal));
        Assert.True(caller.TryGetClaim("tenant", out var tenant));
        Assert.Equal("acme", tenant);
    }

    /// <summary>
    /// An array claim, as <c>roles</c> usually is, gives one grant per element.
    /// </summary>
    [VerifyTest]
    public async Task AnArrayGrantClaimGivesAGrantPerElement()
    {
        var (validator, issuer) = Build(grantClaim: "roles");

        var token = issuer.Token(jwt => jwt.Claims["roles"] = new[] { "admin", "editor" });

        var caller = await validator.Validate(token, Context());

        Assert.Equal(["admin", "editor"], caller!.Grants.Order(StringComparer.Ordinal));
    }

    [VerifyTest]
    public void TheDefaultRequiresASubject()
    {
        Assert.True(new JwtBearerConfiguration().RequireSubject);
    }

    [VerifyTest]
    [Row(null)]
    [Row("")]
    public async Task ATokenWithNoSubjectIsRefused(string? subject)
    {
        var (validator, issuer) = Build();

        var rejected = await Rejected(validator, issuer.Token(jwt => jwt.Subject = subject));

        Assert.Equal("The token has no subject.", rejected.RejectionDescription);
    }

    /// <summary>
    /// The subject is checked after the signature, so a forged token is told what is wrong with its
    /// signature rather than that it has no subject.
    /// </summary>
    [VerifyTest]
    public async Task AnUntrustedTokenWithNoSubjectIsToldAboutItsSignature()
    {
        var (validator, issuer) = Build();

        var rejected = await Rejected(
            validator,
            issuer.Token(jwt =>
            {
                jwt.Subject = null;
                jwt.SignedByUntrustedKey = true;
            })
        );

        Assert.Equal("No known key signed the token.", rejected.RejectionDescription);
    }

    [VerifyTest]
    [Row(null)]
    [Row("")]
    public async Task ATokenWithNoSubjectHasNoSubjectWhenNoneIsRequired(string? subject)
    {
        var (validator, issuer) = Build(requireSubject: false);

        var caller = await validator.Validate(
            issuer.Token(jwt => jwt.Subject = subject),
            Context()
        );

        Assert.True(caller!.IsAuthenticated);
        Assert.Null(caller.Subject);
    }

    [VerifyTest]
    public async Task AnExpiredTokenIsToldWhenItExpired()
    {
        var (validator, issuer) = Build();

        var rejected = await Rejected(
            validator,
            issuer.Token(jwt => jwt.Expires = DateTime.UtcNow.AddMinutes(-10))
        );

        Assert.StartsWith("The token expired at ", rejected.RejectionDescription);
    }

    /// <summary>
    /// The configured skew covers clocks that disagree a little.
    /// </summary>
    [VerifyTest]
    public async Task ATokenExpiredWithinTheSkewIsAccepted()
    {
        var (validator, issuer) = Build();

        var caller = await validator.Validate(
            issuer.Token(jwt => jwt.Expires = DateTime.UtcNow.AddSeconds(-20)),
            Context()
        );

        Assert.True(caller!.IsAuthenticated);
    }

    [VerifyTest]
    public async Task ATokenNotYetValidIsToldWhenItWillBe()
    {
        var (validator, issuer) = Build();

        var rejected = await Rejected(
            validator,
            issuer.Token(jwt => jwt.NotBefore = DateTime.UtcNow.AddMinutes(10))
        );

        Assert.StartsWith("The token is not valid until ", rejected.RejectionDescription);
    }

    [VerifyTest]
    public async Task ATokenValidFromAfterItExpiresIsInvalid()
    {
        var (validator, issuer) = Build();

        var rejected = await Rejected(
            validator,
            issuer.Token(jwt =>
            {
                jwt.Expires = DateTime.UtcNow.AddHours(1);
                jwt.NotBefore = DateTime.UtcNow.AddHours(2);
            })
        );

        Assert.Equal("The token is invalid.", rejected.RejectionDescription);
    }

    [VerifyTest]
    public async Task AnotherIssuersTokenIsRefused()
    {
        var (validator, issuer) = Build();

        var rejected = await Rejected(
            validator,
            issuer.Token(jwt => jwt.Issuer = "https://someone-else.test")
        );

        Assert.Equal("The token's issuer is not accepted.", rejected.RejectionDescription);
    }

    [VerifyTest]
    public async Task ATokenForAnotherAudienceIsRefused()
    {
        var (validator, issuer) = Build();

        var rejected = await Rejected(
            validator,
            issuer.Token(jwt => jwt.Audience = "someone-else")
        );

        Assert.Equal("The token is not for this audience.", rejected.RejectionDescription);
    }

    [VerifyTest]
    public async Task ATokenSignedByAKeyNotTrustedIsRefused()
    {
        var (validator, issuer) = Build();

        var rejected = await Rejected(
            validator,
            issuer.Token(jwt => jwt.SignedByUntrustedKey = true)
        );

        Assert.Equal("No known key signed the token.", rejected.RejectionDescription);
    }

    /// <summary>
    /// A shared secret cannot say who signed, so an HMAC token is refused whatever it claims. One
    /// whose <c>kid</c> names the trusted RSA key is the algorithm confusion attack. That key does
    /// not verify it, so it is told its signature is invalid.
    /// </summary>
    [VerifyTest]
    [Row(null, "No known key signed the token.")]
    [Row("hardened-test", "The token's signature is invalid.")]
    public async Task AnHmacSignedTokenIsRefused(string? keyId, string description)
    {
        var (validator, _) = Build();

        var token = new JsonWebTokenHandler().CreateToken(
            new SecurityTokenDescriptor
            {
                Issuer = TestJwtIssuer.DefaultIssuer,
                Audience = TestJwtIssuer.DefaultAudience,
                Expires = DateTime.UtcNow.AddHours(1),
                SigningCredentials = new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('k', 64)))
                    {
                        KeyId = keyId,
                    },
                    SecurityAlgorithms.HmacSha256
                ),
            }
        );

        var rejected = await Rejected(validator, token);

        Assert.Equal(description, rejected.RejectionDescription);
    }

    /// <summary>
    /// A token that names the trusted key but was signed by another is told its signature is
    /// invalid, rather than that no known key signed it.
    /// </summary>
    [VerifyTest]
    public async Task ATokenNamingATrustedKeyItWasNotSignedWithIsRefused()
    {
        var (validator, _) = Build();
        using var impostor = RSA.Create(2048);

        var token = new JsonWebTokenHandler().CreateToken(
            new SecurityTokenDescriptor
            {
                Issuer = TestJwtIssuer.DefaultIssuer,
                Audience = TestJwtIssuer.DefaultAudience,
                Expires = DateTime.UtcNow.AddHours(1),
                SigningCredentials = new SigningCredentials(
                    new RsaSecurityKey(impostor) { KeyId = "hardened-test" },
                    SecurityAlgorithms.RsaSha256
                ),
            }
        );

        var rejected = await Rejected(validator, token);

        Assert.Equal("The token's signature is invalid.", rejected.RejectionDescription);
    }

    [VerifyTest]
    public async Task AnUnsignedTokenIsRefused()
    {
        var (validator, _) = Build();

        var token = new JsonWebTokenHandler().CreateToken(
            new SecurityTokenDescriptor
            {
                Issuer = TestJwtIssuer.DefaultIssuer,
                Audience = TestJwtIssuer.DefaultAudience,
                Expires = DateTime.UtcNow.AddHours(1),
            }
        );

        var rejected = await Rejected(validator, token);

        Assert.Equal("The token's signature is invalid.", rejected.RejectionDescription);
    }

    [VerifyTest]
    public async Task ATokenWithNoExpiryIsRefused(CancellationToken cancellationToken)
    {
        var (validator, _) = Build();

        var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(
            new SecurityTokenDescriptor
            {
                Issuer = TestJwtIssuer.DefaultIssuer,
                Audience = TestJwtIssuer.DefaultAudience,
                SigningCredentials = new SigningCredentials(
                    (await new TestJwtIssuer(Configuration()).GetKeys(null, cancellationToken))[0],
                    SecurityAlgorithms.RsaSha256
                ),
            }
        );

        var rejected = await Rejected(validator, token);

        Assert.Equal("The token has no expiry.", rejected.RejectionDescription);
    }

    [VerifyTest]
    [Row("not-a-token")]
    [Row("a.b")]
    public async Task SomethingThatIsNotAJwtIsRefused(string token)
    {
        var (validator, _) = Build();

        var rejected = await Rejected(validator, token);

        Assert.Equal("The token is not a JWT.", rejected.RejectionDescription);
    }

    /// <summary>
    /// Shaped like a JWT, three segments of URL-safe characters, but its header does not decode.
    /// </summary>
    [VerifyTest]
    public async Task ATokenThatDoesNotDecodeIsMalformed()
    {
        var (validator, _) = Build();

        var rejected = await Rejected(validator, "a.b.c");

        Assert.Equal("The token is malformed.", rejected.RejectionDescription);
    }

    [VerifyTest]
    public async Task TheKeySourceIsAskedForTheTokensKey(CancellationToken cancellationToken)
    {
        var configuration = Configuration();
        var issuer = new TestJwtIssuer(configuration);
        var keys = Substitute.For<IJwtSigningKeySource>();

        keys.GetKeys(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => issuer.GetKeys(null, cancellationToken));

        await new JwtBearerValidator(configuration, keys).Validate(issuer.Token(), Context());

        await keys.Received(1).GetKeys("hardened-test", Arg.Any<CancellationToken>());
    }
}
