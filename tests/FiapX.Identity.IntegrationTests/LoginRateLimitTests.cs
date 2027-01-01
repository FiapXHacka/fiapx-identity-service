using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FiapX.Identity.Api.Auth;
using FiapX.Identity.Infrastructure.Persistence;
using FiapX.Identity.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using StackExchange.Redis;

namespace FiapX.Identity.IntegrationTests;

/// <summary><c>POST /auth/login</c> limited to 5 attempts per minute per client IP and e-mail, in a real Redis (ADR-0010).</summary>
[Collection(SharedDatabase.Name)]
public sealed class LoginRateLimitTests(PlatformFixture platform) : IAsyncDisposable
{
    private const string Password = "Sup3r-Secret-Value-123";
    private static readonly Uri RegisterUri = new("/auth/register", UriKind.Relative);
    private static readonly Uri LoginUri = new("/auth/login", UriKind.Relative);

    // Frozen clock: every attempt of a test falls in the same window, even when the test crosses a minute boundary.
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly List<WebApplicationFactory<Program>> _factories = [];
    private WebApplicationFactory<Program>? _started;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewEmail() => $"rl-{Guid.NewGuid():N}@example.com";

    public async ValueTask DisposeAsync()
    {
        // Registering leaves a pending user.registered in the shared outbox; a relay started by a later test would
        // publish it. Clean up like the other test classes do.
        if (_started is not null)
        {
            await using var scope = _started.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.OutboxMessages.ExecuteDeleteAsync(CancellationToken.None);
            await db.Users.ExecuteDeleteAsync(CancellationToken.None);
        }

        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }
    }

    private HttpClient Client(string? redis = null, Action<IWebHostBuilder>? configure = null)
    {
        var factory = new IdentityApiFactory(platform).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Redis", redis ?? platform.RedisConnectionString);
            // What the gateway-facing deployments set: the client IP is the last X-Forwarded-For entry.
            builder.UseSetting("FORWARDEDHEADERS_ENABLED", "true");
            builder.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton<TimeProvider>(_clock)));
            configure?.Invoke(builder);
        });
        _factories.Add(factory);
        var client = factory.CreateClient();
        _started ??= factory;
        return client;
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password, string? forwardedFor = "203.0.113.7")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, LoginUri) { Content = JsonContent.Create(new { email, password }) };
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task RegisterAsync(HttpClient client, string email)
    {
        using var response = await client.PostAsJsonAsync(RegisterUri, new { name = "Ana Souza", email, password = Password }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task The_sixth_attempt_in_the_window_is_429_with_retry_after_even_with_the_right_password()
    {
        using var client = Client();
        var email = NewEmail();
        await RegisterAsync(client, email);

        using (var ok = await LoginAsync(client, email, Password))
        {
            ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        for (var i = 0; i < 4; i++)
        {
            using var wrong = await LoginAsync(client, email, "Wrong-Password-123");
            wrong.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using var refused = await LoginAsync(client, email, Password);
        var body = await refused.Content.ReadAsStringAsync(Ct);
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, body);
        refused.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        refused.Headers.RetryAfter!.Delta!.Value.ShouldBeInRange(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60));
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("status").GetInt32().ShouldBe(429);
        body.ShouldNotContain("accessToken");

        // The next window starts over.
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var nextWindow = await LoginAsync(client, email, Password);
        nextWindow.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_limit_is_per_ip_and_email_and_the_email_is_compared_like_the_login()
    {
        using var client = Client();
        var email = NewEmail();
        for (var i = 0; i < 5; i++)
        {
            // Same e-mail written differently counts as the same e-mail.
            using var attempt = await LoginAsync(client, i % 2 == 0 ? email : $"  {email.ToUpperInvariant()} ", "Wrong-Password-123");
            attempt.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using var sameKey = await LoginAsync(client, email, "Wrong-Password-123");
        using var otherEmail = await LoginAsync(client, NewEmail(), "Wrong-Password-123");
        using var otherIp = await LoginAsync(client, email, "Wrong-Password-123", forwardedFor: "198.51.100.20");

        sameKey.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        otherEmail.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        otherIp.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Rotating_a_spoofed_x_forwarded_for_does_not_reset_the_limit()
    {
        using var client = Client();
        var email = NewEmail();

        // Only the last entry (the one the gateway appended) is trusted; the attacker controls the ones before it.
        for (var i = 0; i < 5; i++)
        {
            using var attempt = await LoginAsync(client, email, "Wrong-Password-123", forwardedFor: $"10.0.0.{i}, 203.0.113.7");
            attempt.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using var refused = await LoginAsync(client, email, "Wrong-Password-123", forwardedFor: "10.9.9.9, 203.0.113.7");
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Redis_keys_carry_no_email_address()
    {
        using var client = Client();
        var email = NewEmail();

        using var attempt = await LoginAsync(client, email, "Wrong-Password-123");
        attempt.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        await using var redis = await ConnectionMultiplexer.ConnectAsync(platform.RedisConnectionString);
        var keys = redis.GetServers()[0].Keys(pattern: "ratelimit:login:*").Select(k => k.ToString()).ToList();
        var partition = LoginRateLimit.Partition(IPAddress.Parse("203.0.113.7"), email);
        keys.ShouldContain(k => k.StartsWith($"ratelimit:login:{partition}:", StringComparison.Ordinal));
        keys.ShouldAllBe(k => !k.Contains('@'));
    }

    [Fact]
    public async Task Fails_open_when_redis_is_down()
    {
        // Nothing listens on port 1: every call to Redis fails, and the limit must not block the logins.
        using var client = Client(
            redis: "127.0.0.1:1,connectTimeout=200",
            configure: builder => builder.UseSetting("RateLimiting:Login:PermitLimit", "1"));
        var email = NewEmail();

        for (var i = 0; i < 3; i++)
        {
            using var attempt = await LoginAsync(client, email, "Wrong-Password-123");
            attempt.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public void Startup_fails_with_an_invalid_limit()
    {
        var factory = new IdentityApiFactory(platform).WithWebHostBuilder(builder =>
            builder.UseSetting("RateLimiting:Login:PermitLimit", "0"));
        _factories.Add(factory);

        var ex = Should.Throw<Exception>(() => factory.CreateClient());

        ex.ToString().ShouldContain("RateLimiting:Login");
    }

    [Theory]
    [InlineData("203.0.113.7", "ana@example.com", "203.0.113.7", "  ANA@Example.com ", true)]
    [InlineData("::ffff:203.0.113.7", "ana@example.com", "203.0.113.7", "ana@example.com", true)]
    [InlineData("203.0.113.7", "ana@example.com", "203.0.113.8", "ana@example.com", false)]
    [InlineData("203.0.113.7", "ana@example.com", "203.0.113.7", "bia@example.com", false)]
    public void Partition_normalizes_the_ip_and_the_email(string ipA, string emailA, string ipB, string emailB, bool same)
    {
        var a = LoginRateLimit.Partition(IPAddress.Parse(ipA), emailA);
        var b = LoginRateLimit.Partition(IPAddress.Parse(ipB), emailB);

        (a == b).ShouldBe(same);
        a.Length.ShouldBe(64);
        LoginRateLimit.Partition(null, null).ShouldNotBe(a);
    }
}
