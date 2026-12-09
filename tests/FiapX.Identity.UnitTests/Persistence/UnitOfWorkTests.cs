using FiapX.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FiapX.Identity.UnitTests.Persistence;

public sealed class UnitOfWorkTests
{
    private static DbUpdateException Failure(Exception inner) => new("save failed", inner);

    private static PostgresException Postgres(string sqlState, string? constraint) =>
        new("violation", "ERROR", "ERROR", sqlState, constraintName: constraint);

    [Fact]
    public void Unique_violation_on_the_email_index_is_a_duplicate_email() =>
        UnitOfWork.IsDuplicateEmail(Failure(Postgres(PostgresErrorCodes.UniqueViolation, UnitOfWork.EmailUniqueIndex)))
            .ShouldBeTrue();

    [Fact]
    public void Unique_violation_on_another_constraint_is_not() =>
        UnitOfWork.IsDuplicateEmail(Failure(Postgres(PostgresErrorCodes.UniqueViolation, "pk_users"))).ShouldBeFalse();

    [Fact]
    public void Other_errors_on_the_email_index_are_not() =>
        UnitOfWork.IsDuplicateEmail(Failure(Postgres(PostgresErrorCodes.CheckViolation, UnitOfWork.EmailUniqueIndex)))
            .ShouldBeFalse();

    [Fact]
    public void Non_postgres_failures_are_not() =>
        UnitOfWork.IsDuplicateEmail(Failure(new InvalidOperationException("boom"))).ShouldBeFalse();
}
