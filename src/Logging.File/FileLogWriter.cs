using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoidNone.Logging.Core;

namespace VoidNone.Logging.File;

public class FileLogWriter : QueueLogWriter
{
    private readonly FileLoggerOptions options;
    private readonly string directory;
    private DateTime nextCleanTime = DateTime.UtcNow;

    protected override Action? OnQueueLogWriting => ClearLogFile;
    protected override int MaxBatchSize => GetType() == typeof(FileLogWriter) ? 64 : 1;

    public FileLogWriter(IOptions<FileLoggerOptions> options)
    {
        this.options = options.Value;
        directory = Path.Combine(AppContext.BaseDirectory, this.options.Path);
    }

    private void ClearLogFile()
    {
        if (DateTime.UtcNow < nextCleanTime) return;
        if (!Directory.Exists(directory)) return;

        nextCleanTime = DateTime.UtcNow.AddDays(1);
        var files = Directory.EnumerateFiles(directory, "*.log", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            var lastWriteTime = System.IO.File.GetLastWriteTimeUtc(file);
            if (lastWriteTime.AddDays(options.RetentionDays) > DateTime.UtcNow) continue;
            System.IO.File.Delete(file);
        }
    }

    protected override async Task WriteAsync(ReadOnlyMemory<Log> logs)
    {
        if (logs.Length == 1)
        {
            var log = logs.Span[0];
            var buffer = new StringBuilder();
            AppendLog(buffer, log);
            await AppendFileAsync(GetFilePath(log.Level, log.CreationTime), buffer).ConfigureAwait(false);
            return;
        }

        var buffers = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
        foreach (var log in logs.Span)
        {
            var path = GetFilePath(log.Level, log.CreationTime);
            if (!buffers.TryGetValue(path, out var buffer))
            {
                buffer = new StringBuilder();
                buffers.Add(path, buffer);
            }

            AppendLog(buffer, log);
        }

        foreach (var (path, buffer) in buffers)
        {
            await AppendFileAsync(path, buffer).ConfigureAwait(false);
        }
    }

    private static void AppendLog(StringBuilder buffer, Log log)
    {
        buffer.AppendLine($"[{log.Level}] [{log.Name}] [{log.EventId}] [{log.CreationTime:yyyy/MM/dd HH:mm:ss zzz}]");
        buffer.AppendLine(log.Message);
        if (log.Exception is not null) buffer.AppendLine(log.Exception.ToString());
        buffer.AppendLine();
    }

    private static Task AppendFileAsync(string path, StringBuilder buffer)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return System.IO.File.AppendAllTextAsync(path, buffer.ToString());
    }

    private string GetFilePath(LogLevel logLevel, DateTimeOffset creationTime)
    {
        var fileName = $"{creationTime.ToString(options.DateFormat)}.log";
        return Path.Combine(directory, logLevel.ToString(), fileName);
    }
}
