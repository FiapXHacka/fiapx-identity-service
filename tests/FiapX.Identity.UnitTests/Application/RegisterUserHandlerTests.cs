using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Application.IntegrationEvents;
using FiapX.Identity.Application.Users;
using FiapX.Identity.Domain;
using FiapX.Identity.Domain.Users;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace FiapX.Identity.UnitTests.Application;

public sealed class RegisterUserHandlerTests
{
    private const string Password = "correct horse battery";
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 18, 0, 0, TimeSpan.Zero);

    private readonly IPasswordHasher _hasher = Substitute.For<IPasswordHasher>();
    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly IEventOutbox _outbox = Substitute.For<IEventOutbox>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly RegisterUserHandler _handler;

    public RegisterUserHandlerTests()
    {
        _hasher.Hash(Password).Returns("hashed");
        _handler = new RegisterUserHandler(_hasher, _users, _outbox, _unitOfWork, new FakeTimeProvider(Now));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Registers_the_user_with_the_hash_and_records_the_event_before_saving()
    {
        User? added = null;
        UserRegistered? data = null;
        string? subject = null;
        _users.Add(Arg.Do<User>(u => added = u));
        _outbox.Enqueue(UserRegistered.EventType, Arg.Do<string>(s => subject = s), Arg.Do<UserRegistered>(d => data = d), 1);

        var result = await _handler.HandleAsync(new RegisterUserCommand(" Ana Souza ", " Ana@Example.com ", Password), Ct);

        added.ShouldNotBeNull();
        added.PasswordHash.ShouldBe("hashed");
        added.CreatedAt.ShouldBe(Now);
        added.Id.Version.ShouldBe(7);
        result.ShouldBe(new RegisteredUser(added.Id, "Ana Souza", "Ana@Example.com"));
        data.ShouldBe(new UserRegistered(added.Id, "Ana@Example.com", "Ana Souza"));
        subject.ShouldBe(added.Id.ToString());
        Received.InOrder(() =>
        {
            _users.Add(Arg.Any<User>());
            _outbox.Enqueue(UserRegistered.EventType, Arg.Any<string>(), Arg.Any<UserRegistered>(), 1);
            _unitOfWork.SaveChangesAsync(Ct);
        });
    }

    [Fact]
    public async Task Invalid_password_is_rejected_before_hashing()
    {
        await Should.ThrowAsync<DomainException>(() =>
            _handler.HandleAsync(new RegisterUserCommand("Ana", "ana@example.com", "short"), Ct));

        _hasher.DidNotReceiveWithAnyArgs().Hash(default!);
        _users.DidNotReceiveWithAnyArgs().Add(default!);
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Invalid_user_data_saves_nothing()
    {
        await Should.ThrowAsync<DomainException>(() =>
            _handler.HandleAsync(new RegisterUserCommand("Ana", "not-an-email", Password), Ct));

        _users.DidNotReceiveWithAnyArgs().Add(default!);
        _outbox.DidNotReceiveWithAnyArgs().Enqueue<UserRegistered>(default!, default!, default!);
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Duplicate_email_from_the_unit_of_work_propagates()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new EmailAlreadyRegisteredException()));

        await Should.ThrowAsync<EmailAlreadyRegisteredException>(() =>
            _handler.HandleAsync(new RegisterUserCommand("Ana", "ana@example.com", Password), Ct));
    }

    [Fact]
    public async Task Rejects_a_null_command() =>
        await Should.ThrowAsync<ArgumentNullException>(() => _handler.HandleAsync(null!, Ct));

    [Fact]
    public void Command_text_never_contains_the_password()
    {
        var text = new RegisterUserCommand("Ana", "ana@example.com", Password).ToString();

        text.ShouldNotContain(Password);
        text.ShouldContain("ana@example.com");
    }

    [Fact]
    public void EmailAlreadyRegisteredException_constructors_keep_message_and_inner_exception()
    {
        var inner = new InvalidOperationException("inner");

        new EmailAlreadyRegisteredException().Message.ShouldNotBeNullOrEmpty();
        new EmailAlreadyRegisteredException("msg").Message.ShouldBe("msg");
        new EmailAlreadyRegisteredException("msg", inner).InnerException.ShouldBe(inner);
    }
}
