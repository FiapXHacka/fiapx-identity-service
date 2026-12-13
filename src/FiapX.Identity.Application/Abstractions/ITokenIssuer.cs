using FiapX.Identity.Domain.Users;

namespace FiapX.Identity.Application.Abstractions;

public sealed record IssuedToken(string AccessToken, int ExpiresIn);

public interface ITokenIssuer
{
    IssuedToken Issue(User user);
}
