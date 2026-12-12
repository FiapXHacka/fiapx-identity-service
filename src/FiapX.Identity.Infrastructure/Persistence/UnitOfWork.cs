using FiapX.Identity.Application.Abstractions;
using FiapX.Identity.Application.Users;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FiapX.Identity.Infrastructure.Persistence;

internal sealed class UnitOfWork(IdentityDbContext db) : IUnitOfWork
{
    internal const string EmailUniqueIndex = "ux_users_email_lower";

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (IsDuplicateEmail(ex))
        {
            throw new EmailAlreadyRegisteredException("E-mail is already registered.", ex);
        }
    }

    internal static bool IsDuplicateEmail(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: EmailUniqueIndex,
        };
}
