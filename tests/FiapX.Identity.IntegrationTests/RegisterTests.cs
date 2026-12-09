using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Application.IntegrationEvents;
using FiapX.Identity.IntegrationTests.Infrastructure;
using FiapX.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FiapX.Identity.IntegrationTests;

[Collection(SharedDatabase.Name)]
public sealed class RegisterTests(PlatformFixture platform) : IAsyncLifetime
{
    private const string Password = "Sup3r-Secret-Value-123";
    private static readonly Uri RegisterUri = new("/auth/register", UriKind.Relative);

    private readonly CapturingLoggerProvider _logs = new();
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _factory = new IdentityApiFactory(platform).WithWebHostBuilder(builder => builder.ConfigureLogging(logging =>
        {
            logging.AddProvider(_logs);
            logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace);
        }));
        _client = _factory.CreateClient();

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.OutboxMessages.ExecuteDeleteAsync(Ct);
        await db.Users.ExecuteDeleteAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private Task<HttpResponseMessage> RegisterAsync(string name, string email, string password) =>
        _client.PostAsJsonAsync(RegisterUri, new { name, email, password }, Ct);

    private Task<HttpResponseMessage> RegisterRawAsync(string json) =>
        _client.PostAsync(RegisterUri, new StringContent(json, Encoding.UTF8, "application/json"), Ct);

    private async Task<(int Users, int Events)> CountRowsAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        return (await db.Users.CountAsync(Ct), await db.OutboxMessages.CountAsync(Ct));
    }

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(expected, body);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("status").GetInt32().ShouldBe((int)expected);
        return json.RootElement.Clone();
    }

    [Fact]
    public async Task Valid_registration_returns_201_and_stores_the_user_and_the_event_together()
    {
        using var response = await RegisterAsync(" Ana Souza ", " Ana@Example.com ", Password);

        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);
        response.Headers.Location.ShouldBeNull();
        using var json = JsonDocument.Parse(body);
        var id = json.RootElement.GetProperty("id").GetGuid();
        json.RootElement.GetProperty("name").GetString().ShouldBe("Ana Souza");
        json.RootElement.GetProperty("email").GetString().ShouldBe("Ana@Example.com");
        json.RootElement.EnumerateObject().Select(p => p.Name).ShouldBe(["id", "name", "email"], ignoreOrder: true);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var user = await db.Users.SingleAsync(Ct);
        user.Id.ShouldBe(id);
        user.Email.ShouldBe("Ana@Example.com");
        user.PasswordHash.ShouldNotContain(Password);
        scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Verify(user.PasswordHash, Password).ShouldBeTrue();

        var message = await db.OutboxMessages.SingleAsync(Ct);
        message.Type.ShouldBe(UserRegistered.EventType);
        message.PublishedAt.ShouldBeNull();
        using var payload = JsonDocument.Parse(message.Payload);
        payload.RootElement.GetProperty("subject").GetString().ShouldBe(id.ToString());
        payload.RootElement.GetProperty("dataschema").GetString().ShouldBe("fiapx/user.registered/v1");
        var data = payload.RootElement.GetProperty("data");
        data.GetProperty("userId").GetGuid().ShouldBe(id);
        data.GetProperty("email").GetString().ShouldBe("Ana@Example.com");
        data.GetProperty("name").GetString().ShouldBe("Ana Souza");
    }

    [Fact]
    public async Task Same_email_in_another_case_returns_409_and_changes_nothing()
    {
        using var first = await RegisterAsync("Ana", "Ana@Example.com", Password);
        first.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var second = await RegisterAsync("Other Ana", "ANA@example.COM", "another-password");

        var problem = await ReadProblemAsync(second, HttpStatusCode.Conflict);
        problem.GetProperty("detail").GetString().ShouldBe("E-mail is already registered.");
        (await CountRowsAsync()).ShouldBe((1, 1));
    }

    [Theory]
    [InlineData("""{ "name": "Ana", "email": "no-at-sign", "password": "long-enough-1" }""")]
    [InlineData("""{ "name": "Ana", "email": "ana@example.com", "password": "seven77" }""")]
    [InlineData("""{ "name": "", "email": "ana@example.com", "password": "long-enough-1" }""")]
    [InlineData("""{ "name": "Ana", "email": "ana@example.com" }""")]
    [InlineData("""{ "email": "ana@example.com", "password": "long-enough-1" }""")]
    [InlineData("""{ "name": "Ana", "email": "ana@example.com", "password": """)]
    [InlineData("")]
    public async Task Invalid_input_returns_400_problem_details_and_stores_nothing(string json)
    {
        using var response = await RegisterRawAsync(json);

        await ReadProblemAsync(response, HttpStatusCode.BadRequest);
        (await CountRowsAsync()).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Password_above_the_maximum_returns_400()
    {
        using var response = await RegisterAsync("Ana", "ana@example.com", new string('a', 129));

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest);
        problem.GetProperty("detail").GetString()!.ShouldContain("Password");
    }

    [Fact]
    public async Task Password_never_appears_in_responses_or_logs()
    {
        using var created = await RegisterAsync("Ana", "ana@example.com", Password);
        using var conflict = await RegisterAsync("Ana", "ANA@example.com", Password);
        using var invalid = await RegisterAsync("Ana", "no-at-sign", Password);
        using var malformed = await RegisterRawAsync($$"""{ "name": "Ana", "password": "{{Password}}", "email": """);

        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        malformed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        foreach (var response in new[] { created, conflict, invalid, malformed })
        {
            (await response.Content.ReadAsStringAsync(Ct)).ShouldNotContain(Password);
        }

        _logs.Lines.ShouldNotBeEmpty();
        _logs.Lines.Where(line => line.Contains(Password, StringComparison.Ordinal)).ShouldBeEmpty();
    }
}
