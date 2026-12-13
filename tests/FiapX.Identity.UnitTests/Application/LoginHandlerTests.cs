using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Application.Users;
using FiapX.Identity.Domain.Users;
using NSubstitute;

namespace FiapX.Identity.UnitTests.Application;

public sealed class LoginHandlerTests
{
    private const string Password = "correct horse battery";

    private static readonly User Ana = User.Register(
        Guid.NewGuid(), "Ana@Example.com", "Ana Souza", "stored-hash", DateTimeOffset.UnixEpoch);

    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly IPasswordHasher _hasher = Substitute.For<IPasswordHasher>();
    private readonly ITokenIssuer _tokens = Substitute.For<ITokenIssuer>();
    private readonly LoginHandler _handler;

    public LoginHandlerTests()
    {
        _users.FindByEmailAsync("ana@example.com", Arg.Any<CancellationToken>()).Returns(Ana);
        _hasher.Verify("stored-hash", Password).Returns(true);
        _tokens.Issue(Ana).Returns(new IssuedToken("jwt", 3600));
        _handler = new LoginHandler(_users, _hasher, _tokens);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Issues_a_token_when_the_password_matches()
    {
        var token = await _handler.HandleAsync(new LoginCommand(" ana@example.com ", Password), Ct);

        token.ShouldBe(new IssuedToken("jwt", 3600));
    }

    [Fact]
    public async Task Rejects_a_wrong_password_without_issuing_a_token()
    {
        await Should.ThrowAsync<InvalidCredentialsException>(
            () => _handler.HandleAsync(new LoginCommand("ana@example.com", "wrong password"), Ct));

        _tokens.DidNotReceive().Issue(Arg.Any<User>());
    }

    [Fact]
    public async Task Unknown_email_still_runs_the_hasher_and_fails_the_same_way()
    {
        var ex = await Should.ThrowAsync<InvalidCredentialsException>(
            () => _handler.HandleAsync(new LoginCommand("nobody@example.com", Password), Ct));

        _hasher.Received(1).Verify(null, Password);
        ex.Message.ShouldBe(new InvalidCredentialsException().Message);
        _tokens.DidNotReceive().Issue(Arg.Any<User>());
    }

    [Fact]
    public async Task Password_over_the_policy_limit_is_rejected_without_hashing()
    {
        var tooLong = new string('x', PasswordPolicy.MaxLength + 1);

        await Should.ThrowAsync<InvalidCredentialsException>(
            () => _handler.HandleAsync(new LoginCommand("ana@example.com", tooLong), Ct));

        _hasher.DidNotReceiveWithAnyArgs().Verify(default, default!);
        await _users.DidNotReceive().FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Rejects_a_null_command() =>
        await Should.ThrowAsync<ArgumentNullException>(() => _handler.HandleAsync(null!, Ct));

    [Fact]
    public void Command_never_prints_the_password() =>
        new LoginCommand("ana@example.com", Password).ToString().ShouldNotContain(Password);

    [Fact]
    public void Exception_has_the_standard_constructors()
    {
        new InvalidCredentialsException("custom").Message.ShouldBe("custom");
        var inner = new InvalidOperationException();
        new InvalidCredentialsException("custom", inner).InnerException.ShouldBeSameAs(inner);
    }
}
