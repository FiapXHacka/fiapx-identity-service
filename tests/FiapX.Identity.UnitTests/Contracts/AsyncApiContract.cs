using System.Text.Json.Nodes;
using NJsonSchema;
using YamlDotNet.Serialization;

namespace FiapX.Identity.UnitTests.Contracts;

public static class AsyncApiContract
{
    private const string LocalReferencePrefix = "#/";

    private static readonly Lazy<JsonObject> Document = new(Load);

    public static string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "Contracts", "asyncapi.yaml");

    public static async Task<JsonSchema> MessageSchemaAsync(string messageName)
    {
        var payload = Document.Value["components"]?["messages"]?[messageName]?["payload"]
            ?? throw new InvalidOperationException($"Message '{messageName}' is not in {Path}.");

        return await JsonSchema.FromJsonAsync(Resolve(payload).ToJsonString()).ConfigureAwait(false);
    }

    private static JsonObject Load()
    {
        var yaml = new DeserializerBuilder().Build().Deserialize<object>(File.ReadAllText(Path));
        return ToNode(yaml) as JsonObject ?? throw new InvalidOperationException($"{Path} is not a YAML mapping.");
    }

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        IDictionary<object, object> map => new JsonObject(map.Select(pair =>
            KeyValuePair.Create(Convert.ToString(pair.Key, System.Globalization.CultureInfo.InvariantCulture)!, ToNode(pair.Value)))),
        IList<object> list => new JsonArray(list.Select(ToNode).ToArray()),
        _ => JsonValue.Create(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)),
    };

    private static JsonNode Resolve(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj when obj["$ref"]?.GetValue<string>() is { } reference:
                return Resolve(Follow(reference));
            case JsonObject obj:
                return new JsonObject(obj.Select(pair => pair.Key == "const"
                    ? KeyValuePair.Create<string, JsonNode?>("enum", new JsonArray(pair.Value?.DeepClone()))
                    : KeyValuePair.Create(pair.Key, pair.Value is null ? null : Resolve(pair.Value))));
            case JsonArray array:
                return new JsonArray(array.Select(item => item is null ? null : Resolve(item)).ToArray());
            default:
                return node.DeepClone();
        }
    }

    private static JsonNode Follow(string reference)
    {
        if (!reference.StartsWith(LocalReferencePrefix, StringComparison.Ordinal))
        {
            throw new NotSupportedException($"Only local references are supported: {reference}");
        }

        JsonNode? current = Document.Value;
        foreach (var segment in reference[LocalReferencePrefix.Length..].Split('/'))
        {
            current = current?[segment];
        }

        return current ?? throw new InvalidOperationException($"Reference not found: {reference}");
    }
}
