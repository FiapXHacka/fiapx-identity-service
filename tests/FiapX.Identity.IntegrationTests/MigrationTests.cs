using FiapX.Identity.Infrastructure.Persistence;
using FiapX.Identity.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shouldly;

namespace FiapX.Identity.IntegrationTests;

public sealed class MigrationTests(PlatformFixture platform)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Database:MigrateOnStartup with several replicas starting together applies every migration exactly once.
    /// With two or more migrations, a plain MigrateAsync fails here ("column already exists"): see MigrationLock.
    /// </summary>
    [Fact]
    public async Task Concurrent_migrations_on_a_fresh_database_apply_once()
    {
        var connectionString = await CreateDatabaseAsync();
        var builder = new DbContextOptionsBuilder<IdentityDbContext>();
        IdentityDbContext.Configure(builder, connectionString);
        var options = builder.Options;

        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var db = new IdentityDbContext(options);
            await db.MigrateWithLockAsync(Ct);
        }));

        await using var check = new IdentityDbContext(options);
        (await check.Database.GetAppliedMigrationsAsync(Ct)).Count().ShouldBe(check.Database.GetMigrations().Count());
        (await check.Database.GetPendingMigrationsAsync(Ct)).ShouldBeEmpty();
    }

    private async Task<string> CreateDatabaseAsync()
    {
        var database = $"migrate_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(platform.PostgresConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync(Ct);
        }

        return new NpgsqlConnectionStringBuilder(platform.PostgresConnectionString) { Database = database }.ConnectionString;
    }
}
