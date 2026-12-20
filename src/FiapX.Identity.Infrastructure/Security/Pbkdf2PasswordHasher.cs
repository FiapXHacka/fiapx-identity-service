using System.Security.Cryptography;
using FiapX.Identity.Application.Abstractions;
using Microsoft.AspNetCore.Identity;

namespace FiapX.Identity.Infrastructure.Security;

internal sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private readonly PasswordHasher<Pbkdf2PasswordHasher> _hasher = new();
    private readonly string _hashForMissingUsers;

    public Pbkdf2PasswordHasher()
    {
        _hashForMissingUsers = Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    }

    public string Hash(string password) => _hasher.HashPassword(this, password);

    public bool Verify(string? passwordHash, string password)
    {
        var result = _hasher.VerifyHashedPassword(this, passwordHash ?? _hashForMissingUsers, password);
        return passwordHash is not null && result != PasswordVerificationResult.Failed;
    }
}
