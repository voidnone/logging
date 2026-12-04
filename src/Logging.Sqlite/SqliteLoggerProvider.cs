using Microsoft.Extensions.Logging;
using VoidNone.Logging.Core;

namespace VoidNone.Logging.Sqlite;

[ProviderAlias("Sqlite")]
public class SqliteLoggerProvider(SqliteLogWriter loggerWriter) : LoggerProvider<SqliteLogWriter>(loggerWriter)
{
}
