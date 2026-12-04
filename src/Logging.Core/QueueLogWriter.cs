namespace VoidNone.Logging.Core;

public abstract class QueueLogWriter : ILogWriter, IDisposable
{
    private readonly object syncRoot = new();
    private readonly Queue<Log> queue = new();
    private bool writing;
    private volatile Exception? exception;
    private bool disposed;
    private Task processingTask = Task.CompletedTask;

    protected virtual Action? OnQueueLogWriting { get; }

    public void WriteLog(Log log)
    {
        ArgumentNullException.ThrowIfNull(log);

        lock (syncRoot)
        {
            if (disposed)
            {
                throw new ObjectDisposedException(GetType().FullName);
            }
            if (exception != null) throw exception;

            queue.Enqueue(log);
            if (writing) return;

            writing = true;
            processingTask = Task.Run(WriteQueueLogAsync);
        }
    }

    public void Dispose()
    {
        Task processingTask;

        lock (syncRoot)
        {
            if (disposed) return;
            disposed = true;

            processingTask = this.processingTask;
        }

        processingTask.GetAwaiter().GetResult();
        GC.SuppressFinalize(this);

        if (exception != null) throw exception;
    }

    private async Task WriteQueueLogAsync()
    {
        try
        {
            OnQueueLogWriting?.Invoke();
        }
        catch (Exception ex)
        {
            exception = ex;
            lock (syncRoot) writing = false;
            return;
        }

        while (true)
        {
            Log log;
            lock (syncRoot)
            {
                if (queue.Count == 0)
                {
                    writing = false;
                    return;
                }

                log = queue.Dequeue();
            }

            try
            {
                await WriteLogAsync(log);
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        }
    }

    protected abstract Task WriteLogAsync(Log log);
}
