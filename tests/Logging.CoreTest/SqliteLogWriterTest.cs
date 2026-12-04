using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoidNone.Logging.Core;
using VoidNone.Logging.Sqlite;

namespace VoidNone.Logging.CoreTest;

[TestClass]
public class SqliteLogWriterTest
{
    [TestMethod]
    public void AddSqlite_ShouldPersistLogsWhenServiceProviderIsDisposed()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "nested", "logs=test.db");
        const string message = "User's value: 'quoted'";
        var exception = new InvalidOperationException("write details");

        try
        {
            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddSqlite(options => options.Path = path));
            using (var provider = services.BuildServiceProvider())
            {
                var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("test.category");
                logger.LogError(new EventId(42, "TestEvent"), exception, "{Value}", message);
                logger.LogWarning("plain message");
            }

            using var connection = OpenDatabase(path);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT CreationTime, Level, Name, EventId, EventName, Message, Exception FROM Logs ORDER BY Id;";
            using var reader = command.ExecuteReader();

            Assert.IsTrue(reader.Read());
            StringAssert.EndsWith(reader.GetString(0), "Z");
            Assert.AreEqual("Error", reader.GetString(1));
            Assert.AreEqual("test.category", reader.GetString(2));
            Assert.AreEqual(42, reader.GetInt32(3));
            Assert.AreEqual("TestEvent", reader.GetString(4));
            Assert.AreEqual(message, reader.GetString(5));
            Assert.AreEqual(exception.ToString(), reader.GetString(6));
            Assert.IsTrue(reader.Read());
            Assert.IsTrue(reader.IsDBNull(4));
            Assert.AreEqual("plain message", reader.GetString(5));
            Assert.IsTrue(reader.IsDBNull(6));
            Assert.IsFalse(reader.Read());
        }
        finally
        {
            DeleteDatabaseDirectory(directory, path);
        }
    }

    [TestMethod]
    public void WriteLog_ShouldDeleteExpiredRowsAndKeepRecentRows()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "logs.db");

        try
        {
            var now = DateTimeOffset.UtcNow;
            using (var writer = new SqliteLogWriter(Options.Create(new SqliteLoggerOptions { Path = path })))
            {
                writer.WriteLog(CreateLog("expired", now.AddDays(-3)));
                writer.WriteLog(CreateLog("recent", now.AddHours(-12).ToOffset(TimeSpan.FromHours(8))));
            }

            using (var writer = new SqliteLogWriter(Options.Create(new SqliteLoggerOptions { Path = path, RetentionDays = 1 })))
            {
                writer.WriteLog(CreateLog("current", now));
            }

            using var connection = OpenDatabase(path);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Message FROM Logs ORDER BY Id;";
            using var reader = command.ExecuteReader();
            Assert.IsTrue(reader.Read());
            Assert.AreEqual("recent", reader.GetString(0));
            Assert.IsTrue(reader.Read());
            Assert.AreEqual("current", reader.GetString(0));
            Assert.IsFalse(reader.Read());
        }
        finally
        {
            DeleteDatabaseDirectory(directory, path);
        }
    }

    private static Log CreateLog(string message, DateTimeOffset creationTime) =>
        new(LogLevel.Information, "test.category", default, message, null) { CreationTime = creationTime };

    private static SqliteConnection OpenDatabase(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void DeleteDatabaseDirectory(DirectoryInfo directory, string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        SqliteConnection.ClearPool(connection);
        directory.Delete(recursive: true);
    }
}
