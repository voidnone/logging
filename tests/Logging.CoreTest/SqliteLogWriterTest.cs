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
    public void WriteLog_ShouldInitializeAnExistingEmptyDatabase()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "empty.db");

        try
        {
            System.IO.File.WriteAllBytes(path, []);
            using (var writer = new SqliteLogWriter(Options.Create(new SqliteLoggerOptions { Path = path })))
            {
                writer.WriteLog(CreateLog("first", DateTimeOffset.UtcNow));
            }

            using var connection = OpenDatabase(path);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Message FROM Logs INDEXED BY IX_Logs_CreationTime;";
            Assert.AreEqual("first", command.ExecuteScalar());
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

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WriteLog_ShouldFlushBacklogInOrderAndRollBackOnlyTheFailedBatch(bool failBatch)
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "logs.db");
        using var started = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();

        try
        {
            using var writer = new SqliteLogWriter(Options.Create(new SqliteLoggerOptions { Path = path }));
            try
            {
                writer.WriteLog(new Log(LogLevel.Information, "test.category", default, "first", new BlockingException(started, resume)));
                Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10)));
                for (var i = 0; i < 65; i++)
                {
                    var exception = failBatch && i == 63 ? new FormattingException() : null;
                    writer.WriteLog(new Log(LogLevel.Information, "test.category", default, $"log-{i}", exception));
                }
            }
            finally
            {
                resume.Set();
            }

            if (failBatch) Assert.ThrowsExactly<InvalidOperationException>(writer.Dispose);
            else writer.Dispose();

            using var connection = OpenDatabase(path);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Message FROM Logs ORDER BY Id;";
            using var reader = command.ExecuteReader();
            var messages = new List<string>();
            while (reader.Read()) messages.Add(reader.GetString(0));

            var expected = failBatch ? ["first", "log-64"] : new[] { "first" }.Concat(Enumerable.Range(0, 65).Select(i => $"log-{i}")).ToArray();
            CollectionAssert.AreEqual(expected, messages);
        }
        finally
        {
            DeleteDatabaseDirectory(directory, path);
        }
    }

    private sealed class FormattingException : Exception
    {
        public override string ToString() => throw new InvalidOperationException("Cannot format log exception.");
    }

    private sealed class BlockingException(ManualResetEventSlim started, ManualResetEventSlim resume) : Exception
    {
        public override string ToString()
        {
            started.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return nameof(BlockingException);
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
