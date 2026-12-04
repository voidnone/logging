using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using VoidNone.Logging.Core;

namespace VoidNone.Logging.Sqlite;

public class SqliteLogWriter : QueueLogWriter
{
    private readonly string databasePath;
    private readonly string connectionString;
    private readonly int retentionDays;
    private DateTime nextCleanup;
    private bool schemaInitialized;

    // Preserve single-entry delivery for subclasses unless they opt into batching.
    protected override int MaxBatchSize => GetType() == typeof(SqliteLogWriter) ? 64 : 1;

    public SqliteLogWriter(IOptions<SqliteLoggerOptions> options)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.Path))
        {
            throw new ArgumentException("A SQLite database file path is required.", nameof(SqliteLoggerOptions.Path));
        }

        retentionDays = settings.RetentionDays;
        if (retentionDays <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SqliteLoggerOptions.RetentionDays), "Retention days must be positive.");
        }

        databasePath = Path.GetFullPath(settings.Path, AppContext.BaseDirectory);
        connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath}.ToString();
    }

    protected override Task WriteAsync(ReadOnlyMemory<Log> logs)
    {
        WriteLogs(logs.Span);
        return Task.CompletedTask;
    }

    private void WriteLogs(ReadOnlySpan<Log> logs)
    {
        // SQLite I/O is synchronous; QueueLogWriter runs it off the calling thread.
        using var connection = EnsureDatabase();
        using var transaction = logs.Length > 1 ? connection.BeginTransaction() : null;
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;

        insert.CommandText = """
            INSERT INTO Logs (CreationTime, Level, Name, EventId, EventName, Message, Exception)
            VALUES ($creationTime, $level, $name, $eventId, $eventName, $message, $exception);
            """;
        var creationTime = insert.Parameters.Add("$creationTime", SqliteType.Text);
        var level = insert.Parameters.Add("$level", SqliteType.Text);
        var name = insert.Parameters.Add("$name", SqliteType.Text);
        var eventId = insert.Parameters.Add("$eventId", SqliteType.Integer);
        var eventName = insert.Parameters.Add("$eventName", SqliteType.Text);
        var message = insert.Parameters.Add("$message", SqliteType.Text);
        var error = insert.Parameters.Add("$exception", SqliteType.Text);
        foreach (var log in logs)
        {
            creationTime.Value = FormatUtc(log.CreationTime.UtcDateTime);
            level.Value = log.Level.ToString();
            name.Value = log.Name;
            eventId.Value = log.EventId.Id;
            eventName.Value = (object?)log.EventId.Name ?? DBNull.Value;
            message.Value = log.Message;
            error.Value = (object?)log.Exception?.ToString() ?? DBNull.Value;
            insert.ExecuteNonQuery();
        }
        transaction?.Commit();

        var now = DateTime.UtcNow;
        if (now >= nextCleanup)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Logs WHERE CreationTime < $cutoff;";
            var cutoff = retentionDays > (now - DateTime.MinValue).Days ? DateTime.MinValue : now.AddDays(-retentionDays);
            command.Parameters.AddWithValue("$cutoff", FormatUtc(DateTime.SpecifyKind(cutoff, DateTimeKind.Utc)));
            command.ExecuteNonQuery();
            nextCleanup = now.AddDays(1);
        }
    }

    private SqliteConnection EnsureDatabase()
    {
        var initializeSchema = !schemaInitialized || !File.Exists(databasePath);
        if (initializeSchema) Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            if (initializeSchema)
            {
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS Logs (
                        Id INTEGER PRIMARY KEY,
                        CreationTime TEXT NOT NULL,
                        Level TEXT NOT NULL,
                        Name TEXT NOT NULL,
                        EventId INTEGER NOT NULL,
                        EventName TEXT,
                        Message TEXT NOT NULL,
                        Exception TEXT
                    );
                    CREATE INDEX IF NOT EXISTS IX_Logs_CreationTime ON Logs (CreationTime);
                    """;
                command.ExecuteNonQuery();
                schemaInitialized = true;
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static string FormatUtc(DateTime utc) => utc.ToString("O", CultureInfo.InvariantCulture);
}
