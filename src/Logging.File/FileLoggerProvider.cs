using Microsoft.Extensions.Logging;
using VoidNone.Logging.Core;

namespace VoidNone.Logging.File;

[ProviderAlias("File")]
public class FileLoggerProvider : LoggerProvider<FileLogWriter>
{
    public FileLoggerProvider(FileLogWriter loggerWriter) : this(loggerWriter, ownsWriter: true)
    {
    }

    internal FileLoggerProvider(FileLogWriter loggerWriter, bool ownsWriter) : base(loggerWriter, ownsWriter)
    {
    }
}
