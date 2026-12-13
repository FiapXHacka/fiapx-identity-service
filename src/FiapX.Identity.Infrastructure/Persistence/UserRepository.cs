using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FiapX.Identity.Infrastructure.Persistence;

internal sealed class UserRepository(IdentityDbContext db) : IUserRepository
{
    public void Add(User user) => db.Users.Add(user);

    public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken) =>
        ByEmail(db.Users, email).SingleOrDefaultAsync(cancellationToken);

    internal static IQueryable<User> ByEmail(IQueryable<User> users, string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        var normalized = email.ToLowerInvariant();
#pragma warning disable CA1862
        return users.Where(u => u.Email.ToLower() == normalized);
#pragma warning restore CA1862
    }
}
