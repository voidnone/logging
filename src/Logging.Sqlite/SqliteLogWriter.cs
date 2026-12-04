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
    private bool initialized;
    private DateTime nextCleanup;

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
        connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();
    }

    protected override Task WriteLogAsync(Log log)
    {
        // SQLite I/O is synchronous; QueueLogWriter runs it off the calling thread.
        if (!initialized) Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();

        if (!initialized)
        {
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
            initialized = true;
        }

        command.CommandText = """
            INSERT INTO Logs (CreationTime, Level, Name, EventId, EventName, Message, Exception)
            VALUES ($creationTime, $level, $name, $eventId, $eventName, $message, $exception);
            """;
        command.Parameters.AddWithValue("$creationTime", FormatUtc(log.CreationTime.UtcDateTime));
        command.Parameters.AddWithValue("$level", log.Level.ToString());
        command.Parameters.AddWithValue("$name", log.Name);
        command.Parameters.AddWithValue("$eventId", log.EventId.Id);
        command.Parameters.AddWithValue("$eventName", (object?)log.EventId.Name ?? DBNull.Value);
        command.Parameters.AddWithValue("$message", log.Message);
        command.Parameters.AddWithValue("$exception", (object?)log.Exception?.ToString() ?? DBNull.Value);
        command.ExecuteNonQuery();

        var now = DateTime.UtcNow;
        if (now >= nextCleanup)
        {
            command.CommandText = "DELETE FROM Logs WHERE CreationTime < $cutoff;";
            command.Parameters.Clear();
            var cutoff = retentionDays > (now - DateTime.MinValue).Days ? DateTime.MinValue : now.AddDays(-retentionDays);
            command.Parameters.AddWithValue("$cutoff", FormatUtc(DateTime.SpecifyKind(cutoff, DateTimeKind.Utc)));
            command.ExecuteNonQuery();
            nextCleanup = now.AddDays(1);
        }

        return Task.CompletedTask;
    }

    private static string FormatUtc(DateTime utc) => utc.ToString("O", CultureInfo.InvariantCulture);
}
