using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VoidNone.Logging.Sqlite;

namespace Microsoft.Extensions.Logging;

public static class SqliteLoggerFactoryExtensions
{
    /// <summary>Adds a provider that writes logs to a SQLite database file.</summary>
    public static ILoggingBuilder AddSqlite(this ILoggingBuilder builder, Action<SqliteLoggerOptions>? options = null)
    {
        builder.Services.AddOptions<SqliteLoggerOptions>();
        if (options != null) builder.Services.Configure(options);
        builder.Services.TryAddSingleton<SqliteLogWriter>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, SqliteLoggerProvider>(
            services => new SqliteLoggerProvider(services.GetRequiredService<SqliteLogWriter>(), ownsWriter: false)));
        return builder;
    }
}
