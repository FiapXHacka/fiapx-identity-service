using FiapX.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FiapX.Identity.UnitTests.Persistence;

public sealed class UserRepositoryTests
{
    [Fact]
    public void Email_lookup_compares_lower_on_both_sides_so_the_unique_index_is_used()
    {
        var builder = new DbContextOptionsBuilder<IdentityDbContext>();
        IdentityDbContext.Configure(builder, "Host=localhost;Database=identity_db");
        using var db = new IdentityDbContext(builder.Options);

        var sql = UserRepository.ByEmail(db.Users, "Ana@Example.com").ToQueryString();

        sql.ShouldContain("lower(u.email) = @normalized");
        sql.ShouldContain("'ana@example.com'");
    }

    [Fact]
    public void Email_lookup_rejects_null() =>
        Should.Throw<ArgumentNullException>(() => UserRepository.ByEmail(Array.Empty<FiapX.Identity.Domain.Users.User>().AsQueryable(), null!));
}
