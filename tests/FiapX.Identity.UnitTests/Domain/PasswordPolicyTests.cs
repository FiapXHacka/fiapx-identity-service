using FiapX.Identity.Domain;
using FiapX.Identity.Domain.Users;

namespace FiapX.Identity.UnitTests.Domain;

public sealed class PasswordPolicyTests
{
    [Theory]
    [InlineData(PasswordPolicy.MinLength)]
    [InlineData(PasswordPolicy.MaxLength)]
    public void Accepts_lengths_within_the_limits(int length) =>
        Should.NotThrow(() => PasswordPolicy.EnsureValid(new string('a', length)));

    [Theory]
    [InlineData(PasswordPolicy.MinLength - 1)]
    [InlineData(PasswordPolicy.MaxLength + 1)]
    [InlineData(0)]
    public void Rejects_lengths_outside_the_limits(int length) =>
        Should.Throw<DomainException>(() => PasswordPolicy.EnsureValid(new string('a', length)))
            .Message.ShouldContain("Password");

    [Fact]
    public void Rejects_null() =>
        Should.Throw<DomainException>(() => PasswordPolicy.EnsureValid(null));

    [Fact]
    public void Error_message_never_echoes_the_password()
    {
        const string password = "s3cr3t!";

        Should.Throw<DomainException>(() => PasswordPolicy.EnsureValid(password))
            .Message.ShouldNotContain(password);
    }
}
