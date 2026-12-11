using Npgsql;

namespace HomeOps.Data.Tests;

/// <summary>REQ-B03 : rôles de deploy/db/init-roles.sh, migration par homeops_migrator, données seules pour homeops_app.</summary>
public sealed class RoleTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task App_role_handles_data_but_neither_the_schema_nor_the_migration_history()
    {
        var ct = TestContext.Current.CancellationToken;
        var admin = await pg.CreateDatabaseAsync("roles");
        await pg.Container.CopyAsync("migrator-password"u8.ToArray(), "/run/secrets/db_migrator_password", ct: ct);
        await pg.Container.CopyAsync("app-password"u8.ToArray(), "/run/secrets/db_app_password", ct: ct);
        await pg.Container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine("Sql", "init-roles.sh"), ct), "/tmp/init-roles.sh", ct: ct);
        var init = await pg.Container.ExecAsync(["env", "POSTGRES_USER=postgres", "POSTGRES_DB=roles", "sh", "/tmp/init-roles.sh"], ct);
        Assert.True(init.ExitCode == 0, init.Stderr);

        string As(string role, string password) =>
            new NpgsqlConnectionStringBuilder(admin) { Username = role, Password = password }.ConnectionString;
        var app = As("homeops_app", "app-password");
        await PostgresFixture.MigrateAsync(As("homeops_migrator", "migrator-password"));

        await using (var db = PostgresFixture.Context(app))
        {
            Assert.True(await db.SchemaIsCurrentAsync(ct));
            db.InstanceSettings.Add(new InstanceSettings());
            await db.SaveChangesAsync(ct);
        }
        foreach (var sql in new[]
                 {
                     "CREATE TABLE intrus (id int)",
                     "ALTER TABLE instance_settings ADD intrus int",
                     """DELETE FROM migrations."__EFMigrationsHistory" """,
                     // Ni commande, ni fichier du serveur, ni empreinte, ni autre rôle (REQ-SEC02, REQ-SEC03).
                     "COPY probe FROM PROGRAM 'id'",
                     "SELECT pg_read_file('/run/secrets/db_app_password')",
                     "SELECT * FROM pg_authid",
                     "CREATE ROLE intrus SUPERUSER",
                     "SET ROLE homeops_migrator",
                     "TRUNCATE audit_event",
                 })
        {
            var denied = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.ExecuteAsync(app, sql));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }
    }
}
