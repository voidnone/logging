using Microsoft.Extensions.Logging;
using VoidNone.Logging.Core;

namespace VoidNone.Logging.Sqlite;

[ProviderAlias("Sqlite")]
public class SqliteLoggerProvider : LoggerProvider<SqliteLogWriter>
{
    public SqliteLoggerProvider(SqliteLogWriter loggerWriter) : this(loggerWriter, ownsWriter: true)
    {
    }

    internal SqliteLoggerProvider(SqliteLogWriter loggerWriter, bool ownsWriter) : base(loggerWriter, ownsWriter)
    {
    }
}
