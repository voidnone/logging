using System.Runtime.ExceptionServices;
using System.Threading.Channels;

namespace VoidNone.Logging.Core;

public abstract class QueueLogWriter : ILogWriter, IDisposable
{
    private const int DefaultQueueCapacity = 65535;
    private readonly Channel<Log> queue;
    private readonly Task processingTask;
    private ExceptionDispatchInfo? failure;
    private ExceptionDispatchInfo? maintenanceFailure;
    private int disposalFailureReported;

    protected QueueLogWriter() : this(DefaultQueueCapacity)
    {
    }

    /// <summary>Sets the maximum number of pending logs, excluding the batch being written.</summary>
    protected QueueLogWriter(int queueCapacity)
    {
        queue = Channel.CreateBounded<Log>(new BoundedChannelOptions(queueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        // The empty channel suspends the consumer until the first write.
        processingTask = ProcessQueueAsync();
    }

    /// <summary>Runs before draining queued logs. Callback failures are reported on disposal without stopping writes.</summary>
    protected virtual Action? OnQueueLogWriting { get; }

    /// <summary>The maximum number of queued logs to write together without waiting for more.</summary>
    protected virtual int MaxBatchSize => 1;

    /// <summary>Enqueues a log, blocking the caller if the queue is full. The default capacity is 8192 pending logs.</summary>
    public void WriteLog(Log log)
    {
        ArgumentNullException.ThrowIfNull(log);
        var writer = queue.Writer;
        if (writer.TryWrite(log)) return;

        try
        {
            writer.WriteAsync(log).AsTask().GetAwaiter().GetResult();
        }
        catch (ChannelClosedException)
        {
            Volatile.Read(ref failure)?.Throw();
            throw new ObjectDisposedException(GetType().FullName);
        }
    }

    /// <summary>Drains pending writes and reports the first processing failure on disposal once.</summary>
    public void Dispose()
    {
        queue.Writer.TryComplete();
        processingTask.GetAwaiter().GetResult();
        GC.SuppressFinalize(this);

        if ((failure ?? maintenanceFailure) is { } error && Interlocked.Exchange(ref disposalFailureReported, 1) == 0)
        {
            if (failure is not null && maintenanceFailure is not null)
            {
                throw new AggregateException(failure.SourceException, maintenanceFailure.SourceException);
            }

            error.Throw();
        }
    }

    private async Task ProcessQueueAsync()
    {
        var reader = queue.Reader;
        Log[]? batch = null;
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                try
                {
                    OnQueueLogWriting?.Invoke();
                }
                catch (Exception exception)
                {
                    maintenanceFailure ??= ExceptionDispatchInfo.Capture(exception);
                }

                var batchSize = Math.Max(1, MaxBatchSize);
                while (reader.TryRead(out var log))
                {
                    try
                    {
                        if (batch is null || batch.Length < batchSize) batch = new Log[batchSize];
                        batch[0] = log;
                        var count = 1;
                        while (count < batchSize && reader.TryRead(out var next))
                        {
                            batch[count++] = next;
                        }

                        try
                        {
                            await WriteAsync(batch.AsMemory(0, count)).ConfigureAwait(false);
                        }
                        finally
                        {
                            Array.Clear(batch, 0, count);
                        }
                    }
                    catch (Exception exception)
                    {
                        StopAcceptingWrites(exception);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            StopAcceptingWrites(exception);
            while (reader.TryRead(out _)) { }
        }
    }

    private void StopAcceptingWrites(Exception exception)
    {
        // Preserve the first failure while the consumer drains already accepted writes.
        if (failure is not null) return;
        Volatile.Write(ref failure, ExceptionDispatchInfo.Capture(exception));
        queue.Writer.TryComplete();
    }

    /// <summary>Writes a batch whose memory is valid only until the returned task completes.</summary>
    /// <remarks>Do not enqueue logs back into this writer from the consumer; a full queue would block it.</remarks>
    protected abstract Task WriteAsync(ReadOnlyMemory<Log> logs);
}
