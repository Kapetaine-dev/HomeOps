using HomeOps.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace HomeOps.Data.Tests;

/// <summary>
/// Un PostgreSQL jetable par classe de tests ; chaque test crée sa propre base. L'image est celle du lab
/// (deploy/compose.lab.yaml), tenue à jour par Dependabot : tests et lab tournent sur la même version.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private static readonly string Image = File.ReadLines(Path.Combine("Sql", "compose.lab.yaml"))
        .Select(line => line.Trim()).First(line => line.StartsWith("image: postgres:"))["image: ".Length..];

    public PostgreSqlContainer Container { get; } = new PostgreSqlBuilder(Image).Build();

    public ValueTask InitializeAsync() => new(Container.StartAsync());

    public ValueTask DisposeAsync() => Container.DisposeAsync();

    public async Task<string> CreateDatabaseAsync(string name)
    {
        await using var admin = new NpgsqlConnection(Container.GetConnectionString());
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin))
            await create.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(Container.GetConnectionString()) { Database = name }.ConnectionString;
    }

    public static HomeOpsDbContext Context(string connectionString)
    {
        var options = new DbContextOptionsBuilder<HomeOpsDbContext>();
        HomeOpsDbContext.Configure(options, connectionString);
        return new HomeOpsDbContext(options.Options);
    }

    public static async Task MigrateAsync(string connectionString)
    {
        await using var db = Context(connectionString);
        await db.Database.MigrateAsync();
    }

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public static async Task<List<string>> QueryLinesAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync())
            lines.Add(reader.GetString(0));
        return lines;
    }
}
