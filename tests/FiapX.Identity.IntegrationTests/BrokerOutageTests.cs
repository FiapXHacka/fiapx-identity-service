using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FiapX.Identity.Infrastructure.Messaging;
using FiapX.Identity.Infrastructure.Persistence;
using FiapX.Identity.IntegrationTests.Infrastructure;
using FiapX.Identity.UnitTests.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace FiapX.Identity.IntegrationTests;

[Collection(SharedDatabase.Name)]
public sealed class BrokerOutageTests(PlatformFixture platform) : IAsyncLifetime
{
    private const string Queue = "it.broker-outage.user-registered";
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string RequestSpanId = "00f067aa0ba902b7";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly int _port = FreePort();
    private readonly ConcurrentQueue<Activity> _publishSpans = new();
    private RabbitMqContainer _broker = null!;
    private ActivityListener _listener = null!;
    private WebApplicationFactory<Program> _factory = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Uri BrokerUri => new($"amqp://rabbitmq:rabbitmq@localhost:{_port}/");

    public async ValueTask InitializeAsync()
    {
        _broker = new RabbitMqBuilder("rabbitmq:4.2.9-management")
            .WithUsername("rabbitmq")
            .WithPassword("rabbitmq")
            .WithPortBinding(_port, RabbitMqBuilder.RabbitMqPort)
            .Build();
        await _broker.StartAsync(Ct);
        await DeclareDurableQueueAsync();

        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MessagingTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => _publishSpans.Enqueue(activity),
        };
        ActivitySource.AddActivityListener(_listener);

        _factory = new IdentityApiFactory(platform).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RabbitMq:Uri", BrokerUri.ToString());
            builder.UseSetting("Outbox:Enabled", "true");
            builder.UseSetting("Outbox:PollInterval", "00:00:00.200");
            builder.UseSetting("Outbox:MaxBackoff", "00:00:01");
        });
        _ = _factory.Server;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.OutboxMessages.ExecuteDeleteAsync(Ct);
        await db.Users.ExecuteDeleteAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        _listener.Dispose();
        await _broker.DisposeAsync();
    }

    private static int FreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    private async Task DeclareDurableQueueAsync()
    {
        await using var connection = await new ConnectionFactory { Uri = BrokerUri }.CreateConnectionAsync(Ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
        await channel.ExchangeDeclareAsync("fiapx.events", ExchangeType.Topic, durable: true, cancellationToken: Ct);
        await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: Ct);
        await channel.QueueBindAsync(Queue, "fiapx.events", "user.registered", cancellationToken: Ct);
    }

    private async Task<OutboxMessage> SingleOutboxMessageAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().OutboxMessages.AsNoTracking().SingleAsync(Ct);
    }

    private static async Task<T> EventuallyAsync<T>(Func<Task<T?>> probe, string what)
        where T : class
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < Patience)
        {
            if (await probe() is { } value)
            {
                return value;
            }

            await Task.Delay(200, Ct);
        }

        throw new TimeoutException($"Timed out waiting for {what}.");
    }

    private async Task<BasicGetResult> ReceiveAsync()
    {
        await using var connection = await new ConnectionFactory { Uri = BrokerUri }.CreateConnectionAsync(Ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
        return await EventuallyAsync(() => channel.BasicGetAsync(Queue, autoAck: true, Ct), "the event on the queue");
    }

    [Fact]
    public async Task Registration_works_with_the_broker_down_and_the_event_is_published_when_it_returns()
    {
        using var client = _factory.CreateClient();
        await _broker.StopAsync(Ct);

        using var register = new HttpRequestMessage(HttpMethod.Post, new Uri("/auth/register", UriKind.Relative))
        {
            Content = JsonContent.Create(new { name = "Ana Souza", email = "ana@example.com", password = "Sup3r-Secret-Value-123" }),
        };
        register.Headers.Add("traceparent", $"00-{TraceId}-{RequestSpanId}-01");
        using var created = await client.SendAsync(register, Ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct));
        var userId = body.RootElement.GetProperty("id").GetGuid();

        var failed = await EventuallyAsync(async () =>
        {
            var message = await SingleOutboxMessageAsync();
            return message.Attempts > 0 ? message : null;
        }, "a failed publish attempt");
        failed.PublishedAt.ShouldBeNull();
        using (var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct))
        {
            ready.StatusCode.ShouldBe(HttpStatusCode.OK);
            using var health = JsonDocument.Parse(await ready.Content.ReadAsStringAsync(Ct));
            health.RootElement.GetProperty("status").GetString().ShouldBe("Degraded");
        }

        await _broker.StartAsync(Ct);
        var delivered = await ReceiveAsync();

        var json = Encoding.UTF8.GetString(delivered.Body.Span);
        (await AsyncApiContract.MessageSchemaAsync("UserRegistered")).Validate(json).ShouldBeEmpty();
        using var envelope = JsonDocument.Parse(json);
        envelope.RootElement.GetProperty("data").GetProperty("userId").GetGuid().ShouldBe(userId);
        var traceParent = ActivityContext.Parse(envelope.RootElement.GetProperty("traceparent").GetString()!, null);
        traceParent.TraceId.ToHexString().ShouldBe(TraceId);
        delivered.BasicProperties.MessageId.ShouldBe(envelope.RootElement.GetProperty("id").GetString());

        var published = await EventuallyAsync(async () =>
        {
            var message = await SingleOutboxMessageAsync();
            return message.PublishedAt is null ? null : message;
        }, "the outbox row to be marked");
        published.Attempts.ShouldBeGreaterThanOrEqualTo(1);

        var span = _publishSpans.Last(a => a.GetTagItem("messaging.message.id") as string == delivered.BasicProperties.MessageId);
        span.DisplayName.ShouldBe("user.registered publish");
        span.Kind.ShouldBe(ActivityKind.Producer);
        span.TraceId.ShouldBe(traceParent.TraceId);
        span.ParentSpanId.ShouldBe(traceParent.SpanId);
    }
}
