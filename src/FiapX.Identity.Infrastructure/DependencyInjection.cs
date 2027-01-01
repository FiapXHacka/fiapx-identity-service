using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Infrastructure.Messaging;
using FiapX.Identity.Infrastructure.Persistence;
using FiapX.Identity.Infrastructure.RateLimiting;
using FiapX.Identity.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace FiapX.Identity.Infrastructure;

public static class DependencyInjection
{
    public const string ReadyTag = "ready";
    private const string EventSource = "fiapx/identity-service";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(TimeProvider.System);

        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");
        services.AddDbContext<IdentityDbContext>(options => IdentityDbContext.Configure(options, connectionString));

        services.AddOptions<RabbitMqOptions>()
            .Bind(configuration.GetSection(RabbitMqOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<AuthOptions>()
            .Bind(configuration.GetSection(AuthOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<OutboxRelayOptions>()
            .Bind(configuration.GetSection(OutboxRelayOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(sp => new CloudEventFactory(sp.GetRequiredService<TimeProvider>(), EventSource));
        services.AddScoped<IEventOutbox, EventOutbox>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<SigningKeyProvider>();
        services.AddSingleton<ITokenIssuer, JwtTokenIssuer>();

        services.AddSingleton<RabbitMqConnection>();
        services.AddSingleton<IMessagePublisher, RabbitMqPublisher>();
        services.AddSingleton<OutboxRelay>();
        services.AddHostedService<OutboxRelayHost>();

        AddRateLimiting(services, configuration);

        // Redis stays out of /health/ready on purpose: it is disposable and the login limit fails open (ADR-0010).
        services.AddHealthChecks()
            .AddDbContextCheck<IdentityDbContext>("postgres", tags: [ReadyTag])
            // Degraded answers 200: a broker outage must not take every pod out of the load balancer, because the
            // service keeps working without it (system design 2.7). The timeout keeps the probe fast meanwhile.
            .AddCheck<RabbitMqHealthCheck>("rabbitmq", HealthStatus.Degraded, [ReadyTag], TimeSpan.FromSeconds(2));

        return services;
    }

    private static void AddRateLimiting(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<RateLimitMetrics>();
        services.AddSingleton<IRateLimiter>(sp => new RedisFixedWindowRateLimiter(
            sp.GetService<IConnectionMultiplexer>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<RateLimitMetrics>(),
            sp.GetRequiredService<ILogger<RedisFixedWindowRateLimiter>>()));

        var redis = configuration.GetConnectionString("Redis");
        if (string.IsNullOrWhiteSpace(redis))
        {
            return; // no Redis: every limit fails open (and is counted as such)
        }

        var options = ConfigurationOptions.Parse(redis);
        options.AbortOnConnectFail = false; // start (and keep serving) while Redis is down; it reconnects in the background
        options.ConnectTimeout = 2000;
        options.SyncTimeout = 500; // a slow Redis must not slow down the login: fail open quickly
        options.AsyncTimeout = 500;
        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(options));
    }

    /// <summary>Starts the relay only when <c>Outbox:Enabled</c> is true.</summary>
    private sealed class OutboxRelayHost(OutboxRelay relay, IOptions<OutboxRelayOptions> options) : Microsoft.Extensions.Hosting.IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) =>
            options.Value.Enabled ? relay.StartAsync(cancellationToken) : Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) =>
            options.Value.Enabled ? relay.StopAsync(cancellationToken) : Task.CompletedTask;
    }

    /// <summary>Applies pending EF Core migrations (local/compose and tests; production runs them in the pipeline).</summary>
    public static async Task MigrateDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var scope = services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.MigrateWithLockAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
