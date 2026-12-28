using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using FiapX.Identity.Application.IntegrationEvents;
using FiapX.Identity.Infrastructure.Messaging;
using Microsoft.Extensions.Time.Testing;
using NJsonSchema;

namespace FiapX.Identity.UnitTests.Contracts;

public sealed class UserRegisteredContractTests
{
    private const string Example = """
        {
          "specversion": "1.0",
          "id": "01936f5e-8a4b-7c3d-9e2f-1a2b3c4d5e6f",
          "source": "fiapx/identity-service",
          "type": "user.registered",
          "time": "2026-11-23T18:04:05Z",
          "subject": "01936f50-0000-7000-8000-000000000042",
          "dataschema": "fiapx/user.registered/v1",
          "datacontenttype": "application/json",
          "traceparent": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
          "data": { "userId": "01936f50-0000-7000-8000-000000000042", "email": "ana@example.com", "name": "Ana" }
        }
        """;

    private static readonly Guid UserId = Guid.Parse("01936f50-0000-7000-8000-000000000042");

    private readonly CloudEventFactory _factory =
        new(new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero)), "fiapx/identity-service");

    private static Task<JsonSchema> SchemaAsync() => AsyncApiContract.MessageSchemaAsync("UserRegistered");

    private string Serialize() => JsonSerializer.Serialize(
        _factory.Create(UserRegistered.EventType, UserId.ToString(), new UserRegistered(UserId, "Ana@Example.com", "Ana Souza")),
        CloudEventJson.Options);

    private static string Mutate(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(Example)!.AsObject();
        change(json);
        return json.ToJsonString();
    }

    [Fact]
    public async Task Contract_example_is_valid()
    {
        var schema = await SchemaAsync();

        schema.Validate(Example).ShouldBeEmpty();
    }

    [Fact]
    public async Task Event_written_by_the_service_is_valid_without_a_trace()
    {
        var schema = await SchemaAsync();
        Activity.Current = null;

        schema.Validate(Serialize()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Event_written_by_the_service_is_valid_with_a_trace()
    {
        var schema = await SchemaAsync();
        using var activity = new Activity("register").SetIdFormat(ActivityIdFormat.W3C).Start();

        var json = Serialize();

        JsonNode.Parse(json)!["traceparent"]!.GetValue<string>().ShouldBe(activity.Id);
        schema.Validate(json).ShouldBeEmpty();
    }

    [Fact]
    public async Task Event_without_the_user_id_is_rejected()
    {
        var schema = await SchemaAsync();

        schema.Validate(Mutate(json => json["data"]!.AsObject().Remove("userId"))).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Event_with_an_invalid_email_is_rejected()
    {
        var schema = await SchemaAsync();

        schema.Validate(Mutate(json => json["data"]!["email"] = "not-an-email")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Event_with_another_dataschema_is_rejected()
    {
        var schema = await SchemaAsync();

        schema.Validate(Mutate(json => json["dataschema"] = "fiapx/user.registered/v2")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Event_without_a_required_envelope_attribute_is_rejected()
    {
        var schema = await SchemaAsync();

        schema.Validate(Mutate(json => json.Remove("source"))).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Event_with_a_non_uuid_id_is_rejected()
    {
        var schema = await SchemaAsync();

        schema.Validate(Mutate(json => json["id"] = "42")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Unknown_message_is_reported() =>
        await Should.ThrowAsync<InvalidOperationException>(() => AsyncApiContract.MessageSchemaAsync("Nope"));
}
