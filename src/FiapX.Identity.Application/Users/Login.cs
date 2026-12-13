using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Domain.Users;

namespace FiapX.Identity.Application.Users;

public sealed record LoginCommand(string Email, string Password)
{
    public override string ToString() => $"{nameof(LoginCommand)} {{ Email = {Email} }}";
}

public sealed class LoginHandler(IUserRepository users, IPasswordHasher passwordHasher, ITokenIssuer tokenIssuer)
{
    public async Task<IssuedToken> HandleAsync(LoginCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Password.Length > PasswordPolicy.MaxLength)
        {
            throw new InvalidCredentialsException();
        }

        var user = await users.FindByEmailAsync(command.Email.Trim(), cancellationToken).ConfigureAwait(false);
        var passwordMatches = passwordHasher.Verify(user?.PasswordHash, command.Password);

        if (user is null || !passwordMatches)
        {
            throw new InvalidCredentialsException();
        }

        return tokenIssuer.Issue(user);
    }
}
