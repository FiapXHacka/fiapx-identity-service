using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FiapX.Identity.IntegrationTests.Infrastructure;
using FiapX.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace FiapX.Identity.IntegrationTests;

[Collection(SharedDatabase.Name)]
public sealed class LoginTests(PlatformFixture platform) : IAsyncLifetime
{
    private const string Issuer = "http://localhost:8080";
    private const string Password = "Sup3r-Secret-Value-123";
    private static readonly Uri RegisterUri = new("/auth/register", UriKind.Relative);
    private static readonly Uri LoginUri = new("/auth/login", UriKind.Relative);
    private static readonly string[] PrivateKeyMembers = ["d", "p", "q", "dp", "dq", "qi"];

    private readonly CapturingLoggerProvider _logs = new();
    private readonly List<WebApplicationFactory<Program>> _factories = [];
    private readonly string _keyDirectory = Directory.CreateTempSubdirectory("fiapx-identity-it-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using var scope = Start().Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.OutboxMessages.ExecuteDeleteAsync(Ct);
        await db.Users.ExecuteDeleteAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }

        Directory.Delete(_keyDirectory, recursive: true);
    }

    private WebApplicationFactory<Program> Start(Action<IWebHostBuilder>? configure = null)
    {
        var factory = new IdentityApiFactory(platform).WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging =>
            {
                logging.AddProvider(_logs);
                logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace);
            });
            configure?.Invoke(builder);
        });
        _factories.Add(factory);
        return factory;
    }

    private static async Task<Guid> RegisterAsync(HttpClient client, string email)
    {
        using var response = await client.PostAsJsonAsync(RegisterUri, new { name = "Ana Souza", email, password = Password }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync(LoginUri, new { email, password }, Ct);

    private static async Task<(string Token, int ExpiresIn)> LoginTokenAsync(HttpClient client, string email)
    {
        using var response = await LoginAsync(client, email, Password);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        return (json.RootElement.GetProperty("accessToken").GetString()!, json.RootElement.GetProperty("expiresIn").GetInt32());
    }

    private static async Task<TokenValidationResult> ValidateLikeTheVideoApiAsync(
        HttpClient client, string token, string validIssuer = Issuer)
    {
        var configuration = await new ConfigurationManager<OpenIdConnectConfiguration>(
                $"{client.BaseAddress}.well-known/openid-configuration",
                new OpenIdConnectConfigurationRetriever(),
                new HttpDocumentRetriever(client) { RequireHttps = false })
            .GetConfigurationAsync(Ct);

        return await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = validIssuer,
            ValidateAudience = true,
            ValidAudience = "fiapx-api",
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = configuration.SigningKeys,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "sub",
        });
    }

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(expected, body);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private static string Segment(object value) =>
        Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)));

    [Fact]
    public async Task Token_from_login_is_accepted_by_the_video_api_validation_using_only_the_jwks()
    {
        using var client = Start().CreateClient();
        var id = await RegisterAsync(client, "Ana@Example.com");

        var (token, expiresIn) = await LoginTokenAsync(client, " ana@EXAMPLE.com ");
        var result = await ValidateLikeTheVideoApiAsync(client, token);

        result.IsValid.ShouldBeTrue(result.Exception?.Message);
        expiresIn.ShouldBe(3600);
        result.ClaimsIdentity.Name.ShouldBe(id.ToString());
        result.Claims["email"].ShouldBe("Ana@Example.com");
        result.Claims["name"].ShouldBe("Ana Souza");
        result.Claims["aud"].ShouldBe("fiapx-api");
        var jwt = (JsonWebToken)result.SecurityToken;
        (jwt.ValidTo - jwt.IssuedAt).ShouldBe(TimeSpan.FromHours(1));
    }

    [Theory]
    [InlineData("http://localhost:8080/")]
    [InlineData("http://identity-service:8080")]
    public async Task Token_is_rejected_by_a_consumer_expecting_another_issuer(string otherIssuer)
    {
        using var client = Start().CreateClient();
        await RegisterAsync(client, "ana@example.com");
        var (token, _) = await LoginTokenAsync(client, "ana@example.com");

        var result = await ValidateLikeTheVideoApiAsync(client, token, otherIssuer);

        result.IsValid.ShouldBeFalse();
        result.Exception.ShouldBeOfType<SecurityTokenInvalidIssuerException>();
    }

    [Fact]
    public async Task Unknown_email_and_wrong_password_get_the_same_generic_401()
    {
        using var client = Start().CreateClient();
        await RegisterAsync(client, "ana@example.com");

        using var wrongPassword = await LoginAsync(client, "ana@example.com", "Wrong-Password-123");
        using var unknownEmail = await LoginAsync(client, "nobody@example.com", Password);
        using var tooLong = await LoginAsync(client, "ana@example.com", new string('x', 129));

        var first = await ReadProblemAsync(wrongPassword, HttpStatusCode.Unauthorized);
        var second = await ReadProblemAsync(unknownEmail, HttpStatusCode.Unauthorized);
        var third = await ReadProblemAsync(tooLong, HttpStatusCode.Unauthorized);
        first.GetProperty("title").GetString().ShouldBe("Invalid credentials");
        foreach (var other in new[] { second, third })
        {
            other.GetProperty("title").GetString().ShouldBe(first.GetProperty("title").GetString());
            other.GetProperty("detail").GetString().ShouldBe(first.GetProperty("detail").GetString());
        }
    }

    [Theory]
    [InlineData("""{ "password": "Sup3r-Secret-Value-123" }""")]
    [InlineData("""{ "email": "ana@example.com" }""")]
    [InlineData("""{ "email": " ", "password": "Sup3r-Secret-Value-123" }""")]
    [InlineData("""{ "email": "ana@example.com", "password": "" }""")]
    public async Task Missing_fields_are_400(string json)
    {
        using var client = Start().CreateClient();

        using var response = await client.PostAsync(LoginUri, new StringContent(json, Encoding.UTF8, "application/json"), Ct);

        (await ReadProblemAsync(response, HttpStatusCode.BadRequest)).GetProperty("title").GetString().ShouldBe("Invalid login");
    }

    [Fact]
    public async Task Malformed_json_is_400_and_the_password_never_reaches_responses_or_logs()
    {
        using var client = Start().CreateClient();
        await RegisterAsync(client, "ana@example.com");

        using var malformed = await client.PostAsync(
            LoginUri,
            new StringContent($$"""{ "email": "ana@example.com", "password": "{{Password}}", """, Encoding.UTF8, "application/json"),
            Ct);
        using var ok = await LoginAsync(client, "ana@example.com", Password);
        using var unauthorized = await LoginAsync(client, "ana@example.com", Password + "x");

        malformed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        foreach (var response in new[] { malformed, ok, unauthorized })
        {
            (await response.Content.ReadAsStringAsync(Ct)).ShouldNotContain(Password);
        }

        _logs.Lines.ShouldNotBeEmpty();
        _logs.Lines.Where(line => line.Contains(Password, StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Expired_token_is_rejected()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddHours(-2));
        var factory = Start(builder => builder.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock))));
        using var client = factory.CreateClient();
        await RegisterAsync(client, "ana@example.com");

        var (token, _) = await LoginTokenAsync(client, "ana@example.com");
        var result = await ValidateLikeTheVideoApiAsync(client, token);

        result.IsValid.ShouldBeFalse();
        result.Exception.ShouldBeOfType<SecurityTokenExpiredException>();
    }

    [Fact]
    public async Task Tampered_payload_fails_the_signature_check()
    {
        using var client = Start().CreateClient();
        await RegisterAsync(client, "ana@example.com");
        var (token, _) = await LoginTokenAsync(client, "ana@example.com");
        var parts = token.Split('.');
        var original = new JsonWebToken(token);

        var forged = string.Join('.', parts[0], Segment(new
        {
            sub = Guid.NewGuid().ToString(),
            email = "mallory@example.com",
            name = "Mallory",
            iss = original.Issuer,
            aud = "fiapx-api",
            iat = EpochTime.GetIntDate(original.IssuedAt),
            nbf = EpochTime.GetIntDate(original.ValidFrom),
            exp = EpochTime.GetIntDate(original.ValidTo),
        }), parts[2]);
        var result = await ValidateLikeTheVideoApiAsync(client, forged);

        result.IsValid.ShouldBeFalse();
        result.Exception.ShouldBeAssignableTo<SecurityTokenInvalidSignatureException>();
    }

    [Fact]
    public async Task Token_signed_by_another_key_with_the_published_kid_is_rejected()
    {
        using var client = Start().CreateClient();
        var kid = (await GetJsonAsync(client, "/.well-known/jwks.json")).GetProperty("keys")[0].GetProperty("kid").GetString();
        using var attacker = RSA.Create(2048);
        var now = DateTime.UtcNow;

        var forged = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = "fiapx-api",
            Subject = new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString())]),
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(attacker) { KeyId = kid }, SecurityAlgorithms.RsaSha256),
        });
        var result = await ValidateLikeTheVideoApiAsync(client, forged);

        result.IsValid.ShouldBeFalse();
        result.Exception.ShouldBeAssignableTo<SecurityTokenInvalidSignatureException>();
    }

    [Fact]
    public async Task Discovery_and_jwks_publish_only_the_public_rs256_key()
    {
        using var client = Start().CreateClient();

        var discovery = await GetJsonAsync(client, "/.well-known/openid-configuration");
        var jwks = await GetJsonAsync(client, "/.well-known/jwks.json");

        discovery.GetProperty("issuer").GetString().ShouldBe(Issuer);
        discovery.GetProperty("jwks_uri").GetString().ShouldBe("http://localhost/.well-known/jwks.json");
        discovery.GetProperty("id_token_signing_alg_values_supported").EnumerateArray().Select(a => a.GetString()).ShouldBe(["RS256"]);
        var key = jwks.GetProperty("keys").EnumerateArray().ShouldHaveSingleItem();
        key.EnumerateObject().Select(p => p.Name).ShouldBe(["kty", "use", "alg", "kid", "n", "e"]);
        key.GetProperty("kty").GetString().ShouldBe("RSA");
        key.GetProperty("use").GetString().ShouldBe("sig");
        key.GetProperty("alg").GetString().ShouldBe("RS256");
        foreach (var member in PrivateKeyMembers)
        {
            key.TryGetProperty(member, out _).ShouldBeFalse();
        }
    }

    [Fact]
    public async Task Key_from_a_pem_file_is_published_under_its_thumbprint_and_signs_the_tokens()
    {
        using var rsa = RSA.Create(2048);
        var path = Path.Combine(_keyDirectory, "jwt-signing-key.pem");
        await File.WriteAllTextAsync(path, rsa.ExportPkcs8PrivateKeyPem(), Ct);
        var expectedKid = Base64UrlEncoder.Encode(
            JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(rsa.ExportParameters(false))).ComputeJwkThumbprint());
        var factory = Start(builder =>
        {
            builder.UseSetting("Auth:GenerateSigningKey", "false");
            builder.UseSetting("Auth:SigningKeyPath", path);
        });
        using var client = factory.CreateClient();
        await RegisterAsync(client, "ana@example.com");

        var kid = (await GetJsonAsync(client, "/.well-known/jwks.json")).GetProperty("keys")[0].GetProperty("kid").GetString();
        var (token, _) = await LoginTokenAsync(client, "ana@example.com");
        var result = await ValidateLikeTheVideoApiAsync(client, token);

        kid.ShouldBe(expectedKid);
        new JsonWebToken(token).Kid.ShouldBe(expectedKid);
        result.IsValid.ShouldBeTrue(result.Exception?.Message);
    }

    [Fact]
    public void Startup_fails_without_a_key_file_or_the_generate_flag()
    {
        var factory = Start(builder => builder.UseSetting("Auth:GenerateSigningKey", "false"));

        var ex = Should.Throw<Exception>(() => factory.CreateClient());

        ex.ToString().ShouldContain("Auth:SigningKeyPath");
    }
}
