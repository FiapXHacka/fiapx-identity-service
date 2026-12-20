using FiapX.Identity.Domain.Users;
using FiapX.Identity.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;

namespace FiapX.Identity.UnitTests.Security;

public sealed class JwtTokenIssuerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private static readonly User Ana = User.Register(
        Guid.NewGuid(), "Ana@Example.com", "Ana Souza", "hash", DateTimeOffset.UnixEpoch);

    private readonly AuthOptions _options = new() { Issuer = new Uri("http://localhost:8080"), GenerateSigningKey = true };
    private readonly SigningKeyProvider _keys;
    private readonly JwtTokenIssuer _issuer;

    public JwtTokenIssuerTests()
    {
        _keys = new SigningKeyProvider(Options.Create(_options));
        _issuer = new JwtTokenIssuer(_keys, Options.Create(_options), new FakeTimeProvider(Now));
    }

    public void Dispose() => _keys.Dispose();

    [Fact]
    public void Token_carries_the_user_claims_and_the_platform_audience()
    {
        var token = new JsonWebToken(_issuer.Issue(Ana).AccessToken);

        token.Subject.ShouldBe(Ana.Id.ToString());
        token.GetClaim("email").Value.ShouldBe("Ana@Example.com");
        token.GetClaim("name").Value.ShouldBe("Ana Souza");
        token.Audiences.ShouldBe(["fiapx-api"]);
    }

    [Fact]
    public void Issuer_is_exactly_the_configured_string_without_a_trailing_slash() =>
        new JsonWebToken(_issuer.Issue(Ana).AccessToken).Issuer.ShouldBe("http://localhost:8080");

    [Fact]
    public void Header_names_rs256_and_the_current_kid()
    {
        var token = new JsonWebToken(_issuer.Issue(Ana).AccessToken);

        token.Alg.ShouldBe("RS256");
        token.Kid.ShouldBe(_keys.KeyId);
        token.Typ.ShouldBe("JWT");
    }

    [Fact]
    public void Lives_sixty_minutes_from_the_clock()
    {
        var issued = _issuer.Issue(Ana);
        var token = new JsonWebToken(issued.AccessToken);

        issued.ExpiresIn.ShouldBe(3600);
        token.IssuedAt.ShouldBe(Now.UtcDateTime);
        token.ValidFrom.ShouldBe(Now.UtcDateTime);
        token.ValidTo.ShouldBe(Now.UtcDateTime.AddHours(1));
    }

    [Fact]
    public void Never_carries_the_password_hash() =>
        _issuer.Issue(Ana).AccessToken.ShouldNotContain("hash");

    [Fact]
    public void Rejects_a_null_user() =>
        Should.Throw<ArgumentNullException>(() => _issuer.Issue(null!));
}
