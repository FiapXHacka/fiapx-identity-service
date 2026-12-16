using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Domain.Users;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FiapX.Identity.Infrastructure.Security;

internal sealed class JwtTokenIssuer(SigningKeyProvider keys, IOptions<AuthOptions> options, TimeProvider timeProvider) : ITokenIssuer
{
    private static readonly JsonWebTokenHandler Handler = new() { SetDefaultTimesOnTokenCreation = false };

    public IssuedToken Issue(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var auth = options.Value;
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var token = Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = auth.IssuerValue,
            Audience = auth.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = now + auth.AccessTokenLifetime,
            SigningCredentials = keys.Credentials,
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = user.Id.ToString(),
                [JwtRegisteredClaimNames.Email] = user.Email,
                [JwtRegisteredClaimNames.Name] = user.Name,
            },
        });

        return new IssuedToken(token, (int)auth.AccessTokenLifetime.TotalSeconds);
    }
}
