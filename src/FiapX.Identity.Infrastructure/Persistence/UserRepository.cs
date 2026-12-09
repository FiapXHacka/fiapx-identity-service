using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Domain.Users;

namespace FiapX.Identity.Infrastructure.Persistence;

internal sealed class UserRepository(IdentityDbContext db) : IUserRepository
{
    public void Add(User user) => db.Users.Add(user);
}
