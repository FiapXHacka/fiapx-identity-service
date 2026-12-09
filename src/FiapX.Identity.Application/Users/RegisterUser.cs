using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Application.IntegrationEvents;
using FiapX.Identity.Domain.Users;

namespace FiapX.Identity.Application.Users;

public sealed record RegisterUserCommand(string Name, string Email, string Password)
{
    public override string ToString() => $"{nameof(RegisterUserCommand)} {{ Name = {Name}, Email = {Email} }}";
}

public sealed record RegisteredUser(Guid Id, string Name, string Email);

public sealed class RegisterUserHandler(
    IPasswordHasher passwordHasher,
    IUserRepository users,
    IEventOutbox outbox,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task<RegisteredUser> HandleAsync(RegisterUserCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        PasswordPolicy.EnsureValid(command.Password);

        var now = timeProvider.GetUtcNow();
        var user = User.Register(Guid.CreateVersion7(now), command.Email, command.Name, passwordHasher.Hash(command.Password), now);

        users.Add(user);
        outbox.Enqueue(UserRegistered.EventType, user.Id.ToString(), new UserRegistered(user.Id, user.Email, user.Name));
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new RegisteredUser(user.Id, user.Name, user.Email);
    }
}
