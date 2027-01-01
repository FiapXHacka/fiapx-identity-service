using FiapX.Identity.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

[assembly: AssemblyFixture(typeof(PlatformFixture))]

namespace FiapX.Identity.IntegrationTests.Infrastructure;

/// <summary>Real Postgres, RabbitMQ and Redis, started once for the whole test assembly.</summary>
public sealed class PlatformFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17.12-alpine")
        .WithDatabase("identity_db")
        .Build();

    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:4.2.9-management")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder("redis:7.4.12-alpine")
        .Build();

    /// <summary>Not wired by default: only the tests of the login limit turn it on (the other tests log in freely).</summary>
    public string RedisConnectionString => _redis.GetConnectionString();

    public string PostgresConnectionString => _postgres.GetConnectionString();

    public Uri RabbitMqUri => new(_rabbitMq.GetConnectionString());

    public async ValueTask InitializeAsync() =>
        await Task.WhenAll(_postgres.StartAsync(), _rabbitMq.StartAsync(), _redis.StartAsync());

    public async ValueTask DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await _rabbitMq.DisposeAsync();
        await _redis.DisposeAsync();
    }
}
