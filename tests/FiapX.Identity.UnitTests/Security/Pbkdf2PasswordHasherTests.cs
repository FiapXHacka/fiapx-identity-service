using FiapX.Identity.Infrastructure.Security;

namespace FiapX.Identity.UnitTests.Security;

public sealed class Pbkdf2PasswordHasherTests
{
    private const string Password = "correct horse battery";
    private readonly Pbkdf2PasswordHasher _hasher = new();

    [Fact]
    public void Hash_is_not_the_password_and_uses_the_identity_v3_format()
    {
        var hash = _hasher.Hash(Password);

        hash.ShouldNotContain(Password);
        Convert.FromBase64String(hash)[0].ShouldBe((byte)0x01);
    }

    [Fact]
    public void Verifies_the_right_password_and_rejects_a_wrong_one()
    {
        var hash = _hasher.Hash(Password);

        _hasher.Verify(hash, Password).ShouldBeTrue();
        _hasher.Verify(hash, Password + "x").ShouldBeFalse();
    }

    [Fact]
    public void Same_password_gets_a_different_salt_each_time() =>
        _hasher.Hash(Password).ShouldNotBe(_hasher.Hash(Password));

    [Fact]
    public void Missing_hash_never_verifies() =>
        _hasher.Verify(null, Password).ShouldBeFalse();
}
