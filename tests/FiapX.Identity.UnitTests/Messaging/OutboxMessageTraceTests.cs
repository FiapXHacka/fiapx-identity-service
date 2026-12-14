using System.Diagnostics;
using FiapX.Identity.Application.IntegrationEvents;
using FiapX.Identity.Infrastructure.Messaging;
using Microsoft.Extensions.Time.Testing;

namespace FiapX.Identity.UnitTests.Messaging;

public sealed class OutboxMessageTraceTests
{
    private static readonly Guid UserId = Guid.Parse("01936f50-0000-7000-8000-000000000042");

    private readonly CloudEventFactory _factory = new(new FakeTimeProvider(DateTimeOffset.UnixEpoch), "fiapx/identity-service");

    private OutboxMessage Message() => OutboxMessage.From(
        _factory.Create(UserRegistered.EventType, UserId.ToString(), new UserRegistered(UserId, "ana@example.com", "Ana")));

    private static OutboxMessage WithPayload(OutboxMessage message, string payload)
    {
        typeof(OutboxMessage).GetProperty(nameof(OutboxMessage.Payload))!.SetValue(message, payload);
        return message;
    }

    [Fact]
    public void Reads_the_trace_of_the_request_that_produced_the_event()
    {
        using var activity = new Activity("register").SetIdFormat(ActivityIdFormat.W3C).Start();

        var message = Message();

        message.ReadTraceParent().ShouldBe(activity.Id);
    }

    [Fact]
    public void Event_without_a_trace_has_none()
    {
        Activity.Current = null;

        Message().ReadTraceParent().ShouldBeNull();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{ "traceparent": 42 }""")]
    public void Unreadable_payload_has_no_trace_instead_of_blocking_the_relay(string payload)
    {
        Activity.Current = null;

        WithPayload(Message(), payload).ReadTraceParent().ShouldBeNull();
    }
}
