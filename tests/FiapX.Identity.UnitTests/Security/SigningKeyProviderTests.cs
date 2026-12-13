using System.Security.Cryptography;
using FiapX.Identity.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace FiapX.Identity.UnitTests.Security;

public sealed class SigningKeyProviderTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fiapx-identity-keys-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string WritePem(string pem)
    {
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.pem");
        File.WriteAllText(path, pem);
        return path;
    }

    private static SigningKeyProvider FromPath(string path) =>
        new(Options.Create(new AuthOptions { SigningKeyPath = path }));

    [Fact]
    public void Generated_key_is_a_2048_bit_rsa_key_identified_by_its_thumbprint()
    {
        using var provider = new SigningKeyProvider(Options.Create(new AuthOptions { GenerateSigningKey = true }));

        var key = provider.Credentials.Key.ShouldBeOfType<RsaSecurityKey>();
        key.KeySize.ShouldBe(2048);
        key.KeyId.ShouldBe(provider.KeyId);
        provider.Credentials.Algorithm.ShouldBe(SecurityAlgorithms.RsaSha256);

        var jwk = provider.PublicJwk;
        jwk.Kty.ShouldBe("RSA");
        jwk.Use.ShouldBe("sig");
        jwk.Alg.ShouldBe("RS256");
        jwk.Kid.ShouldBe(provider.KeyId);
        jwk.E.ShouldBe("AQAB");
        var thumbprint = new JsonWebKey { Kty = jwk.Kty, N = jwk.N, E = jwk.E }.ComputeJwkThumbprint();
        provider.KeyId.ShouldBe(Base64UrlEncoder.Encode(thumbprint));
    }

    [Fact]
    public void Same_pem_file_always_gives_the_same_kid()
    {
        using var rsa = RSA.Create(2048);
        var path = WritePem(rsa.ExportPkcs8PrivateKeyPem());

        using var first = FromPath(path);
        using var second = FromPath(path);

        second.KeyId.ShouldBe(first.KeyId);
        first.PublicJwk.N.ShouldBe(Base64UrlEncoder.Encode(rsa.ExportParameters(false).Modulus));
    }

    [Fact]
    public void Accepts_a_pkcs1_pem()
    {
        using var rsa = RSA.Create(3072);

        using var provider = FromPath(WritePem(rsa.ExportRSAPrivateKeyPem()));

        provider.Credentials.Key.KeySize.ShouldBe(3072);
    }

    [Fact]
    public void Rejects_a_key_shorter_than_2048_bits()
    {
        using var rsa = RSA.Create(1024);

        Should.Throw<InvalidOperationException>(() => FromPath(WritePem(rsa.ExportPkcs8PrivateKeyPem())))
            .Message.ShouldContain("2048");
    }

    [Fact]
    public void Rejects_a_public_key_only()
    {
        using var rsa = RSA.Create(2048);

        Should.Throw<InvalidOperationException>(() => FromPath(WritePem(rsa.ExportSubjectPublicKeyInfoPem())))
            .Message.ShouldContain("private key");
    }

    [Fact]
    public void Rejects_a_file_that_is_not_a_pem() =>
        Should.Throw<InvalidOperationException>(() => FromPath(WritePem("not a key")))
            .Message.ShouldContain("PEM");

    [Fact]
    public void Rejects_a_missing_file() =>
        Should.Throw<InvalidOperationException>(() => FromPath(Path.Combine(_directory, "missing.pem")))
            .Message.ShouldContain("missing file");

    [Fact]
    public void Rejects_null_options() =>
        Should.Throw<ArgumentNullException>(() => new SigningKeyProvider(null!));
}
