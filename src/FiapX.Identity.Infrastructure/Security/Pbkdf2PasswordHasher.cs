using FiapX.Identity.Application.Abstractions;
using Microsoft.AspNetCore.Identity;

namespace FiapX.Identity.Infrastructure.Security;

internal sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private readonly PasswordHasher<Pbkdf2PasswordHasher> _hasher = new();

    public string Hash(string password) => _hasher.HashPassword(this, password);

    public bool Verify(string passwordHash, string password) =>
        _hasher.VerifyHashedPassword(this, passwordHash, password) != PasswordVerificationResult.Failed;
}
