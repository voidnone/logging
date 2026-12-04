using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoidNone.Logging.Core;
using VoidNone.Logging.File;

namespace VoidNone.Logging.CoreTest;

[TestClass]
public class FileLogWriterTest
{
    private sealed class BatchFileLogWriter(string path) : FileLogWriter(Options.Create(new FileLoggerOptions { Path = path }))
    {
        public Task WriteBatchAsync(params Log[] logs) => WriteAsync(logs);
    }

    [TestMethod]
    public async Task WriteBatch_ShouldKeepOrderWithinEachFileAndSeparateLogPaths()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var writer = new BatchFileLogWriter(directory.FullName);
            var time = new DateTimeOffset(2024, 11, 12, 13, 14, 15, TimeSpan.Zero);
            await writer.WriteBatchAsync(
                new Log(LogLevel.Error, "test", default, "first", null) { CreationTime = time },
                new Log(LogLevel.Warning, "test", default, "other level", null) { CreationTime = time },
                new Log(LogLevel.Error, "test", default, "other date", null) { CreationTime = time.AddDays(1) },
                new Log(LogLevel.Error, "test", default, "second", null) { CreationTime = time });

            var errors = System.IO.File.ReadAllLines(Path.Combine(directory.FullName, "Error", "20241112.log"));
            Assert.HasCount(6, errors);
            Assert.AreEqual("first", errors[1]);
            Assert.AreEqual("second", errors[4]);
            Assert.AreEqual("other level", System.IO.File.ReadAllLines(Path.Combine(directory.FullName, "Warning", "20241112.log"))[1]);
            Assert.AreEqual("other date", System.IO.File.ReadAllLines(Path.Combine(directory.FullName, "Error", "20241113.log"))[1]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void WriteLog_ShouldSucceedWhenLogDirectoryDoesNotExist()
    {
        var relativePath = Path.Combine("test-logs", Guid.NewGuid().ToString("N"));
        var rootDirectory = Path.Combine(AppContext.BaseDirectory, relativePath);

        if (Directory.Exists(rootDirectory))
        {
            Directory.Delete(rootDirectory, true);
        }

        var fileLogWriter = new FileLogWriter(Options.Create(new FileLoggerOptions
        {
            Path = relativePath,
        }));

        try
        {
            var creationTime = new DateTimeOffset(2024, 11, 12, 13, 14, 15, TimeSpan.Zero);
            fileLogWriter.WriteLog(new Log(LogLevel.Error, "FileLogWriterTest", new EventId(1), "first log", null)
            {
                CreationTime = creationTime,
            });
            fileLogWriter.Dispose();

            var logFilePath = Path.Combine(rootDirectory, LogLevel.Error.ToString(), $"{creationTime:yyyyMMdd}.log");
            Assert.IsTrue(System.IO.File.Exists(logFilePath));

            var content = System.IO.File.ReadAllText(logFilePath);
            StringAssert.Contains(content, "[Error] [FileLogWriterTest] [1] [2024/11/12 13:14:15 +00:00]");
            StringAssert.Contains(content, "first log");
        }
        finally
        {
            if (Directory.Exists(rootDirectory))
            {
                Directory.Delete(rootDirectory, true);
            }
        }
    }

    [TestMethod]
    public void WriteLog_ShouldAppendExceptionDetails()
    {
        var relativePath = Path.Combine("test-logs", Guid.NewGuid().ToString("N"));
        var rootDirectory = Path.Combine(AppContext.BaseDirectory, relativePath);
        var exception = new InvalidOperationException("file logger failure");

        var fileLogWriter = new FileLogWriter(Options.Create(new FileLoggerOptions
        {
            Path = relativePath,
        }));

        try
        {
            var creationTime = new DateTimeOffset(2024, 11, 12, 13, 14, 16, TimeSpan.Zero);
            fileLogWriter.WriteLog(new Log(LogLevel.Error, "FileLogWriterTest", new EventId(2), "second log", exception)
            {
                CreationTime = creationTime,
            });
            fileLogWriter.Dispose();

            var logFilePath = Path.Combine(rootDirectory, LogLevel.Error.ToString(), $"{creationTime:yyyyMMdd}.log");
            var content = System.IO.File.ReadAllText(logFilePath);

            StringAssert.Contains(content, "second log");
            StringAssert.Contains(content, exception.ToString());
        }
        finally
        {
            if (Directory.Exists(rootDirectory))
            {
                Directory.Delete(rootDirectory, true);
            }
        }
    }
}
