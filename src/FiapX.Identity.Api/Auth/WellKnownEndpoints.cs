using System.Text.Json.Serialization;
using FiapX.Identity.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace FiapX.Identity.Api.Auth;

public sealed record OpenIdConfiguration(
    [property: JsonPropertyName("issuer")] string Issuer,
    [property: JsonPropertyName("jwks_uri")] string JwksUri,
    [property: JsonPropertyName("id_token_signing_alg_values_supported")] IReadOnlyList<string> SigningAlgorithms);

public sealed record JsonWebKeySet(
    [property: JsonPropertyName("keys")] IReadOnlyList<PublicSigningKey> Keys);

public static class WellKnownEndpoints
{
    public const string DiscoveryPath = "/.well-known/openid-configuration";
    public const string JwksPath = "/.well-known/jwks.json";

    public static IEndpointRouteBuilder MapWellKnownEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(DiscoveryPath, Discovery).WithName("OpenIdConfiguration");
        endpoints.MapGet(JwksPath, Jwks).WithName("JsonWebKeySet");
        return endpoints;
    }

    internal static OpenIdConfiguration Discovery(HttpRequest request, IOptions<AuthOptions> options)
    {
        var jwksUri = $"{request.Scheme}://{request.Host}{request.PathBase}{JwksPath}";
        return new OpenIdConfiguration(options.Value.IssuerValue, jwksUri, ["RS256"]);
    }

    internal static JsonWebKeySet Jwks(SigningKeyProvider keys) => new([keys.PublicJwk]);
}
