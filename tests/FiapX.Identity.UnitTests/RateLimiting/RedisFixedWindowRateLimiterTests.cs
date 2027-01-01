using System.Diagnostics.Metrics;
using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Infrastructure.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using StackExchange.Redis;

namespace FiapX.Identity.UnitTests.RateLimiting;

public sealed class RedisFixedWindowRateLimiterTests : IDisposable
{
    private static readonly FixedWindowPolicy Login = new("login", 5, TimeSpan.FromMinutes(1));
    private static readonly DateTimeOffset Start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly MeterListener _listener = new();
    private readonly List<(string Instrument, string? Policy)> _measurements = [];
    private readonly FakeTimeProvider _clock = new(Start.AddSeconds(15));

    public RedisFixedWindowRateLimiterTests()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == RateLimitMetrics.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            string? policy = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "policy")
                {
                    policy = tag.Value as string;
                }
            }

            _measurements.Add((instrument.Name, policy));
        });
        _listener.Start();
    }

    public void Dispose()
    {
        _listener.Dispose();
        _services.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private RedisFixedWindowRateLimiter Limiter(IConnectionMultiplexer? redis) => new(
        redis,
        _clock,
        new RateLimitMetrics(_services.GetRequiredService<IMeterFactory>()),
        NullLogger<RedisFixedWindowRateLimiter>.Instance);

    private static (IConnectionMultiplexer Redis, IDatabase Database) RedisReturning(long count)
    {
        var database = Substitute.For<IDatabase>();
        database.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]?>(), Arg.Any<RedisValue[]?>(), Arg.Any<CommandFlags>())
            .Returns(RedisResult.Create((RedisValue)count));
        var redis = Substitute.For<IConnectionMultiplexer>();
        redis.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(database);
        return (redis, database);
    }

    [Fact]
    public void Requests_in_the_same_minute_share_the_window_and_retry_after_counts_to_its_end()
    {
        var first = RedisFixedWindowRateLimiter.Window(Login, Start);
        var last = RedisFixedWindowRateLimiter.Window(Login, Start.AddSeconds(59.5));
        var next = RedisFixedWindowRateLimiter.Window(Login, Start.AddMinutes(1));

        last.Index.ShouldBe(first.Index);
        next.Index.ShouldBe(first.Index + 1);
        first.Remaining.ShouldBe(TimeSpan.FromMinutes(1));
        last.Remaining.ShouldBe(TimeSpan.FromSeconds(0.5));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task Up_to_the_limit_is_allowed(long count)
    {
        var (redis, database) = RedisReturning(count);

        var decision = await Limiter(redis).AcquireAsync(Login, "abc", Ct);

        decision.Allowed.ShouldBeTrue();
        _measurements.ShouldBeEmpty();
        var window = RedisFixedWindowRateLimiter.Window(Login, _clock.GetUtcNow()).Index;
        await database.Received(1).ScriptEvaluateAsync(
            Arg.Any<string>(),
            Arg.Is<RedisKey[]?>(keys => keys != null && keys.Length == 1 && keys[0] == $"ratelimit:login:abc:{window}"),
            Arg.Is<RedisValue[]?>(values => values != null && values.Length == 1 && (long)values[0] == 61_000),
            Arg.Any<CommandFlags>());
    }

    [Fact]
    public async Task Over_the_limit_is_refused_until_the_window_ends_and_counted()
    {
        var (redis, _) = RedisReturning(6);

        var decision = await Limiter(redis).AcquireAsync(Login, "abc", Ct);

        decision.Allowed.ShouldBeFalse();
        decision.RetryAfter.ShouldBe(TimeSpan.FromSeconds(45));
        _measurements.ShouldBe(new[] { ("fiapx.rate_limit.rejected", (string?)"login") });
    }

    [Fact]
    public async Task Without_redis_configured_it_fails_open_and_counts_it()
    {
        var decision = await Limiter(redis: null).AcquireAsync(Login, "abc", Ct);

        decision.ShouldBe(RateLimitDecision.Allow);
        _measurements.ShouldBe(new[] { ("fiapx.rate_limit.fail_open", (string?)"login") });
    }

    [Fact]
    public async Task Redis_errors_and_timeouts_fail_open()
    {
        var database = Substitute.For<IDatabase>();
        database.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]?>(), Arg.Any<RedisValue[]?>(), Arg.Any<CommandFlags>())
            .Returns(
                Task.FromException<RedisResult>(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down")),
                Task.FromException<RedisResult>(new TimeoutException("slow")));
        var redis = Substitute.For<IConnectionMultiplexer>();
        redis.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(database);
        var limiter = Limiter(redis);

        (await limiter.AcquireAsync(Login, "abc", Ct)).Allowed.ShouldBeTrue();
        (await limiter.AcquireAsync(Login, "abc", Ct)).Allowed.ShouldBeTrue();

        _measurements.ShouldBe(new[] { ("fiapx.rate_limit.fail_open", (string?)"login"), ("fiapx.rate_limit.fail_open", (string?)"login") });
    }
}
