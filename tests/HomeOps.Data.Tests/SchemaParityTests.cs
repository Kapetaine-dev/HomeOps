using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Tests;

/// <summary>MPD.sql fait référence : la migration EF Core doit produire exactement le même schéma.</summary>
public sealed class SchemaParityTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Signature = """
        SELECT line FROM (
            SELECT format('column %s.%s %s %s default=%s identity=%s collation=%s', c.relname, a.attname,
                          format_type(a.atttypid, a.atttypmod), CASE WHEN a.attnotnull THEN 'not null' ELSE 'null' END,
                          coalesce(pg_get_expr(d.adbin, d.adrelid), '-'), a.attidentity, a.attcollation::regcollation) AS line
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
            WHERE n.nspname = 'public' AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
              AND c.relname <> '__EFMigrationsHistory'
            UNION ALL
            SELECT format('constraint %s.%s %s', c.relname, k.conname, pg_get_constraintdef(k.oid))
            FROM pg_constraint k
            JOIN pg_class c ON c.oid = k.conrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relname <> '__EFMigrationsHistory'
            UNION ALL
            SELECT format('relation %s %s', c.relname, c.relkind)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind NOT IN ('r', 'i') AND c.relname NOT LIKE '%EFMigrationsHistory%'
            UNION ALL
            SELECT format('index %s', indexdef)
            FROM pg_indexes
            WHERE schemaname = 'public' AND tablename <> '__EFMigrationsHistory'
        ) s ORDER BY line
        """;

    [Fact]
    public async Task Migration_produces_the_reference_schema()
    {
        var ct = TestContext.Current.CancellationToken;
        var reference = await pg.CreateDatabaseAsync("reference");
        await PostgresFixture.ExecuteAsync(reference, await File.ReadAllTextAsync(Path.Combine("Sql", "MPD.sql"), ct));

        var migrated = await pg.CreateDatabaseAsync("migrated");
        await PostgresFixture.MigrateAsync(migrated);

        var expected = await PostgresFixture.QueryLinesAsync(reference, Signature);
        var actual = await PostgresFixture.QueryLinesAsync(migrated, Signature);

        var missing = expected.Except(actual).ToList();
        var extra = actual.Except(expected).ToList();
        Assert.True(missing.Count == 0 && extra.Count == 0,
            "Écarts avec MPD.sql\n- absent de la migration :\n  " + string.Join("\n  ", missing) +
            "\n- en trop dans la migration :\n  " + string.Join("\n  ", extra));
        Assert.True(expected.Count > 200, $"Signature trop courte ({expected.Count} lignes) : MPD.sql non appliqué ?");
    }

    [Fact]
    public async Task New_rows_get_their_defaults_from_the_database()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await pg.CreateDatabaseAsync("defaults");
        await PostgresFixture.MigrateAsync(database);

        await using (var db = PostgresFixture.Context(database))
        {
            db.InstanceSettings.Add(new InstanceSettings());
            await db.SaveChangesAsync(ct);
        }

        await using var read = PostgresFixture.Context(database);
        var settings = await read.InstanceSettings.SingleAsync(ct);
        Assert.Equal(("Europe/Paris", Theme.Light, 60, 5, (short)3, (short)2, (short)30),
            (settings.Timezone, settings.ThemeDefault, settings.DefaultIntervalSeconds, settings.DefaultTimeoutSeconds,
             settings.DefaultFailThreshold, settings.DefaultSuccessThreshold, settings.TlsWarningDays));
        Assert.NotEqual(0u, settings.Version);
    }

    [Fact]
    public async Task Migrated_schema_passes_the_MPD_rule_tests()
    {
        var ct = TestContext.Current.CancellationToken;
        var migrated = await pg.CreateDatabaseAsync("rules");
        await PostgresFixture.MigrateAsync(migrated);

        var script = await File.ReadAllBytesAsync(Path.Combine("Sql", "MPD-tests.sql"), ct);
        await pg.Container.CopyAsync(script, "/tmp/mpd-tests.sql", ct: ct);
        var run = await pg.Container.ExecAsync(["psql", "-U", "postgres", "-d", "rules", "-q", "-t", "-A", "-f", "/tmp/mpd-tests.sql"], ct);

        Assert.True(run.ExitCode == 0, $"psql a échoué (code {run.ExitCode}) :\n{run.Stderr}");
        var lines = run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var failures = lines.Where(l => l.StartsWith("f|")).ToList();
        var totals = lines.Last().Split('|');
        Assert.True(failures.Count == 0 && totals[1] == "0", $"Échecs :\n{string.Join('\n', failures)}");
        Assert.True(int.Parse(totals[0]) >= 71, $"Seulement {totals[0]} cas exécutés");
    }
}
