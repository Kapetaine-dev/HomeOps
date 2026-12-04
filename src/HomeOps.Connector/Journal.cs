using System.Globalization;
using Microsoft.Data.Sqlite;

namespace HomeOps.Connector;

/// <summary>Opération du journal ; RUNNING tant que Docker n'a pas répondu.</summary>
public sealed record Operation(
    Guid OperationId, string ContainerId, string Action, string RequestHash, string State, string? Code,
    string? ContainerState, DateTime ReceivedAt, DateTime? FinishedAt);

public enum StartResult { Started, Duplicate, Busy }

/// <summary>
/// Journal durable des opérations (spec §10.2, DEC05) : l'identifiant est validé sur disque avant tout appel à Docker,
/// une répétition relit le journal, et une opération interrompue devient UNKNOWN : au redémarrage, ou passé son budget
/// si son résultat n'a pas pu être écrit. Les opérations terminées sont gardées 30 jours ; UNKNOWN ne sont jamais purgées.
/// Sa date de création accompagne une opération absente : un journal recréé (volume perdu) ne prouve rien d'une demande
/// antérieure.
/// </summary>
public sealed class Journal(ConnectorOptions options)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    /// <summary>Au-delà, une opération RUNNING ne peut plus aboutir : l'échéance d'une opération est de 25 s au plus.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromMinutes(2);
    const string Columns = "operation_id, container_id, action, request_hash, state, result_code, container_state, received_at, finished_at";

    readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = options.Journal,
        Mode = SqliteOpenMode.ReadWriteCreate,
    }.ToString();

    /// <summary>Schéma, puis UNKNOWN pour toute opération restée RUNNING : son issue n'est plus connaissable.</summary>
    public void Initialize()
    {
        using var connection = Open();
        Execute(connection, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS operation (
                operation_id    TEXT NOT NULL PRIMARY KEY,
                container_id    TEXT NOT NULL,
                action          TEXT NOT NULL CHECK (action IN ('start', 'stop', 'restart')),
                request_hash    TEXT NOT NULL,
                state           TEXT NOT NULL CHECK (state IN ('RUNNING', 'SUCCEEDED', 'FAILED', 'UNKNOWN')),
                result_code     TEXT,
                container_state TEXT,
                received_at     TEXT NOT NULL,
                finished_at     TEXT
            ) STRICT;
            CREATE UNIQUE INDEX IF NOT EXISTS ux_operation_running ON operation (container_id) WHERE state = 'RUNNING';
            CREATE TABLE IF NOT EXISTS journal (created_at TEXT NOT NULL) STRICT;
            INSERT INTO journal (created_at) SELECT $now WHERE NOT EXISTS (SELECT 1 FROM journal);
            """, ("$now", Text(DateTime.UtcNow)));
        Interrupt(connection, DateTime.MaxValue);
    }

    /// <summary>Date de création du journal.</summary>
    public DateTime Since()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT created_at FROM journal";
        return Date((string)command.ExecuteScalar()!);
    }

    public Operation? Find(Guid id)
    {
        using var connection = Open();
        Interrupt(connection, DateTime.UtcNow - Stale);
        return Read(connection, id);
    }

    /// <summary>Purge, puis enregistre l'opération RUNNING ; une seule par conteneur (contrainte du journal).</summary>
    public StartResult TryStart(Operation operation)
    {
        using var connection = Open();
        Interrupt(connection, operation.ReceivedAt - Stale);
        Execute(connection, "DELETE FROM operation WHERE state IN ('SUCCEEDED', 'FAILED') AND finished_at < $before",
            ("$before", Text(operation.ReceivedAt - Retention)));
        try
        {
            Execute(connection, $"INSERT INTO operation ({Columns}) VALUES ($id, $container, $action, $hash, 'RUNNING', NULL, NULL, $received, NULL)",
                ("$id", operation.OperationId.ToString()), ("$container", operation.ContainerId), ("$action", operation.Action),
                ("$hash", operation.RequestHash), ("$received", Text(operation.ReceivedAt)));
            return StartResult.Started;
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 19) // SQLITE_CONSTRAINT
        {
            // L'index des opérations en cours peut échouer avant la clé primaire : l'identifiant connu prime.
            return Read(connection, operation.OperationId) is null ? StartResult.Busy : StartResult.Duplicate;
        }
    }

    public Operation Finish(Guid id, string state, string? code, string? containerState)
    {
        using var connection = Open();
        Execute(connection, "UPDATE operation SET state = $state, result_code = $code, container_state = $container, finished_at = $now WHERE operation_id = $id AND state = 'RUNNING'",
            ("$id", id.ToString()), ("$state", state), ("$code", code), ("$container", containerState), ("$now", Text(DateTime.UtcNow)));
        return Read(connection, id) ?? throw new InvalidOperationException("Opération absente du journal.");
    }

    /// <summary>Santé : une écriture réelle, qui échoue si le disque ou le fichier refuse l'écriture.</summary>
    public void Check()
    {
        using var connection = Open();
        Interrupt(connection, DateTime.UtcNow - Stale);
    }

    static void Interrupt(SqliteConnection connection, DateTime receivedBefore) =>
        Execute(connection, "UPDATE operation SET state = 'UNKNOWN', result_code = 'CONNECTOR_INTERRUPTED', finished_at = $now WHERE state = 'RUNNING' AND received_at < $before",
            ("$now", Text(DateTime.UtcNow)), ("$before", Text(receivedBefore)));

    // synchronous = FULL : chaque validation est sur disque avant le retour, donc avant l'appel à Docker.
    SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        Execute(connection, "PRAGMA synchronous = FULL");
        return connection;
    }

    static Operation? Read(SqliteConnection connection, Guid id)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM operation WHERE operation_id = $id";
        command.Parameters.AddWithValue("$id", id.ToString());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        string? Optional(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        return new Operation(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetString(4), Optional(5), Optional(6), Date(reader.GetString(7)), Optional(8) is { } f ? Date(f) : null);
    }

    static void Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    static string Text(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
    static DateTime Date(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
}
