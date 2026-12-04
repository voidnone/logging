namespace VoidNone.Logging.Sqlite;

public class SqliteLoggerOptions
{
    /// <summary>The database file path. Relative paths are resolved against the application base directory.</summary>
    public string Path { get; set; } = "logs.db";

    /// <summary>The number of days to keep logs. Must be positive. Cleanup runs at most once a day while writing logs.</summary>
    public int RetentionDays { get; set; } = 90;
}
