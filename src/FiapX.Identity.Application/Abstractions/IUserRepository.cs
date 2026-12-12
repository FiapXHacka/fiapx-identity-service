using FiapX.Identity.Domain.Users;

namespace FiapX.Identity.Application.Abstractions;

public interface IUserRepository
{
    void Add(User user);
}
