using Microsoft.Extensions.Logging;

namespace VoidNone.Logging.Core
{
    [ProviderAlias("Implementation")]
    public class LoggerProvider<TLogWriter> : ILoggerProvider
        where TLogWriter : class, ILogWriter
    {
        private readonly Func<string, LogLevel, bool>? filter;
        private readonly TLogWriter loggerWriter;
        private readonly bool ownsWriter;

        public LoggerProvider(TLogWriter loggerWriter) : this(loggerWriter, ownsWriter: true)
        {
        }

        protected internal LoggerProvider(TLogWriter loggerWriter, bool ownsWriter)
        {
            this.loggerWriter = loggerWriter;
            this.ownsWriter = ownsWriter;
        }

        public LoggerProvider(Func<string, LogLevel, bool>? filter, TLogWriter loggerWriter)
            : this(loggerWriter)
        {
            this.filter = filter;
        }

        public ILogger CreateLogger(string name)
        {
            return new Logger(name, filter, loggerWriter);
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
            if (ownsWriter && loggerWriter is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
