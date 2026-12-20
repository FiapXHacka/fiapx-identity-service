using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace FiapX.Identity.Infrastructure.Security;

public sealed class SigningKeyProvider : IDisposable
{
    public const int MinimumKeySize = 2048;

    private readonly RSA _rsa;

    public SigningKeyProvider(IOptions<AuthOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var auth = options.Value;

        _rsa = string.IsNullOrWhiteSpace(auth.SigningKeyPath)
            ? RSA.Create(MinimumKeySize)
            : Load(auth.SigningKeyPath);

        var publicKey = new RsaSecurityKey(_rsa.ExportParameters(includePrivateParameters: false));
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(publicKey);
        KeyId = Base64UrlEncoder.Encode(jwk.ComputeJwkThumbprint());

        Credentials = new SigningCredentials(new RsaSecurityKey(_rsa) { KeyId = KeyId }, SecurityAlgorithms.RsaSha256);
        PublicJwk = new PublicSigningKey(JsonWebAlgorithmsKeyTypes.RSA, "sig", SecurityAlgorithms.RsaSha256, KeyId, jwk.N, jwk.E);
    }

    public string KeyId { get; }

    public SigningCredentials Credentials { get; }

    public PublicSigningKey PublicJwk { get; }

    public void Dispose() => _rsa.Dispose();

    private static RSA Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Auth:SigningKeyPath points to a missing file: {path}");
        }

        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(File.ReadAllText(path));
            if (rsa.KeySize < MinimumKeySize)
            {
                throw new InvalidOperationException($"The signing key must have at least {MinimumKeySize} bits.");
            }

            _ = rsa.ExportParameters(includePrivateParameters: true);
            return rsa;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            rsa.Dispose();
            throw new InvalidOperationException("Auth:SigningKeyPath must contain an RSA private key in PEM format.", ex);
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }
}

public sealed record PublicSigningKey(string Kty, string Use, string Alg, string Kid, string N, string E);
