using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Application.IntegrationEvents;
using FiapX.Identity.Domain.Users;
using FiapX.Identity.Infrastructure.Messaging;
using FiapX.Identity.Infrastructure.Persistence;
using FiapX.Identity.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using RabbitMQ.Client;

namespace FiapX.Identity.IntegrationTests;

[Collection(SharedDatabase.Name)]
public sealed class OutboxRelayTests(PlatformFixture platform) : IAsyncLifetime
{
    private IdentityApiFactory _factory = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _factory = new IdentityApiFactory(platform);
        _ = _factory.Server; // boots the host and applies the migrations
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.OutboxMessages.ExecuteDeleteAsync(Ct);
        await db.Users.ExecuteDeleteAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<Guid> RegisterUserWithEventAsync(string email)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var outbox = scope.ServiceProvider.GetRequiredService<IEventOutbox>();
        var user = User.Register(Guid.CreateVersion7(), email, "Ana", "hash", DateTimeOffset.UtcNow);

        db.Users.Add(user);
        outbox.Enqueue(UserRegistered.EventType, user.Id.ToString(), new UserRegistered(user.Id, user.Email, user.Name));
        await db.SaveChangesAsync(Ct); // business change and event commit together

        return user.Id;
    }

    private async Task<(IConnection Connection, IChannel Channel, string Queue)> BindTestQueueAsync()
    {
        var connection = await new ConnectionFactory { Uri = platform.RabbitMqUri }.CreateConnectionAsync(Ct);
        var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
        await channel.ExchangeDeclareAsync("fiapx.events", ExchangeType.Topic, durable: true, cancellationToken: Ct);
        var queue = (await channel.QueueDeclareAsync(cancellationToken: Ct)).QueueName;
        await channel.QueueBindAsync(queue, "fiapx.events", "user.registered", cancellationToken: Ct);
        return (connection, channel, queue);
    }

    private static async Task<BasicGetResult> WaitForMessageAsync(IChannel channel, string queue, CancellationToken ct)
    {
        for (var i = 0; i < 50; i++)
        {
            var result = await channel.BasicGetAsync(queue, autoAck: true, ct);
            if (result is not null)
            {
                return result;
            }

            await Task.Delay(100, ct);
        }

        throw new TimeoutException("No message arrived on the test queue.");
    }

    [Fact]
    public async Task Publishes_pending_events_with_confirms_and_marks_them_published()
    {
        var (connection, channel, queue) = await BindTestQueueAsync();
        await using var _ = connection;
        await using var __ = channel;
        var userId = await RegisterUserWithEventAsync("ana@example.com");
        var relay = _factory.Services.GetRequiredService<OutboxRelay>();

        var result = await relay.PublishPendingAsync(Ct);

        result.ShouldBe(new OutboxBatchResult(Published: 1, Failed: false));
        var delivered = await WaitForMessageAsync(channel, queue, Ct);
        delivered.BasicProperties.ContentType.ShouldBe(CloudEventJson.ContentType);
        delivered.BasicProperties.Persistent.ShouldBeTrue();
        delivered.BasicProperties.Type.ShouldBe("user.registered");
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(delivered.Body.Span));
        json.RootElement.GetProperty("data").GetProperty("userId").GetGuid().ShouldBe(userId);
        json.RootElement.GetProperty("id").GetString().ShouldBe(delivered.BasicProperties.MessageId);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        (await db.OutboxMessages.SingleAsync(Ct)).PublishedAt.ShouldNotBeNull();
        (await relay.PublishPendingAsync(Ct)).Published.ShouldBe(0, "already published messages are not sent again");
    }

    [Fact]
    public async Task Broker_failure_keeps_the_message_pending_and_counts_the_attempt()
    {
        await RegisterUserWithEventAsync("bruno@example.com");
        var failingPublisher = Substitute.For<IMessagePublisher>();
        failingPublisher.PublishAsync(Arg.Any<OutgoingMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("broker down"));
        var relay = CreateRelay(failingPublisher);

        var result = await relay.PublishPendingAsync(Ct);

        result.ShouldBe(new OutboxBatchResult(Published: 0, Failed: true));
        await using var scope = _factory.Services.CreateAsyncScope();
        var message = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().OutboxMessages.SingleAsync(Ct);
        message.PublishedAt.ShouldBeNull();
        message.Attempts.ShouldBe(1);
    }

    private OutboxRelay CreateRelay(IMessagePublisher publisher, int batchSize = 50) => new(
        _factory.Services.GetRequiredService<IServiceScopeFactory>(),
        publisher,
        TimeProvider.System,
        Options.Create(new OutboxRelayOptions { BatchSize = batchSize }),
        _factory.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<OutboxRelay>>());

    /// <summary>Two replicas: the first holds its rows locked (blocked in the broker) while the second runs.</summary>
    [Fact]
    public async Task Concurrent_relays_never_publish_the_same_message()
    {
        for (var i = 0; i < 4; i++)
        {
            await RegisterUserWithEventAsync($"user{i}@example.com");
        }

        var sent = new ConcurrentQueue<string>();
        var firstIsPublishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = Substitute.For<IMessagePublisher>();
        blocked.PublishAsync(Arg.Any<OutgoingMessage>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            firstIsPublishing.TrySetResult();
            await releaseFirst.Task;
            sent.Enqueue(call.Arg<OutgoingMessage>().MessageId);
        });
        var free = Substitute.For<IMessagePublisher>();
        free.PublishAsync(Arg.Any<OutgoingMessage>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            sent.Enqueue(call.Arg<OutgoingMessage>().MessageId);
            return Task.CompletedTask;
        });

        var first = CreateRelay(blocked, batchSize: 2).PublishPendingAsync(Ct);
        await firstIsPublishing.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        OutboxBatchResult second;
        try
        {
            second = await CreateRelay(free).PublishPendingAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
        finally
        {
            releaseFirst.SetResult();
        }

        (await first).Published.ShouldBe(2);
        second.Published.ShouldBe(2, "the rows locked by the first relay are skipped, not waited for");
        sent.Count.ShouldBe(4);
        sent.Distinct().Count().ShouldBe(4);
    }

    [Fact]
    public async Task Shutdown_in_the_middle_of_a_batch_keeps_the_confirmed_messages_marked()
    {
        await RegisterUserWithEventAsync("first@example.com");
        await RegisterUserWithEventAsync("second@example.com");
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var calls = 0;
        var publisher = Substitute.For<IMessagePublisher>();
        publisher.PublishAsync(Arg.Any<OutgoingMessage>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (++calls == 2)
            {
                await stopping.CancelAsync();
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            }
        });

        var result = await CreateRelay(publisher).PublishPendingAsync(stopping.Token);

        result.ShouldBe(new OutboxBatchResult(Published: 1, Failed: false));
        await using var scope = _factory.Services.CreateAsyncScope();
        var messages = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().OutboxMessages.ToListAsync(Ct);
        messages.Count(m => m.PublishedAt is not null).ShouldBe(1);
        messages.Single(m => m.PublishedAt is null).Attempts.ShouldBe(0, "a shutdown is not a failed attempt");
    }

    [Fact]
    public async Task Event_without_a_bound_queue_stays_in_the_outbox()
    {
        // Own exchange: no other test can have a queue bound to it.
        await using var factory = new IdentityApiFactory(platform).WithWebHostBuilder(builder =>
            builder.UseSetting("RabbitMq:Exchange", "fiapx.unrouted"));
        await RegisterUserWithEventAsync("eva@example.com");

        var result = await factory.Services.GetRequiredService<OutboxRelay>().PublishPendingAsync(Ct);

        result.ShouldBe(new OutboxBatchResult(Published: 0, Failed: true));
        await using var scope = _factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().OutboxMessages.SingleAsync(Ct)).PublishedAt.ShouldBeNull();
    }

    [Fact]
    public async Task Background_relay_publishes_on_its_own()
    {
        var (connection, channel, queue) = await BindTestQueueAsync();
        await using var _ = connection;
        await using var __ = channel;
        await RegisterUserWithEventAsync("carla@example.com");
        var relay = _factory.Services.GetRequiredService<OutboxRelay>();

        await relay.StartAsync(Ct);
        try
        {
            var delivered = await WaitForMessageAsync(channel, queue, Ct);
            delivered.BasicProperties.Type.ShouldBe("user.registered");
        }
        finally
        {
            await relay.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task Email_is_unique_regardless_of_case()
    {
        await RegisterUserWithEventAsync("dani@example.com");

        await Should.ThrowAsync<DbUpdateException>(() => RegisterUserWithEventAsync("DANI@example.com"));
    }

    [Fact]
    public async Task Database_rejects_emails_without_at_sign()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        var insert = () => db.Database.ExecuteSqlAsync(
            $"INSERT INTO users (id, email, name, password_hash) VALUES ({Guid.CreateVersion7()}, 'no-at-sign', 'x', 'h')", Ct);

        await Should.ThrowAsync<Npgsql.PostgresException>(insert);
    }
}
