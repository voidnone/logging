using VoidNone.Logging.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace VoidNone.Logging.CoreTest;

[TestClass]
public class QueueLogWriterTest
{
    private class CustomQueueLogWriter : QueueLogWriter
    {
        public ConcurrentQueue<Log> Logs { get; } = new();

        protected override Task WriteAsync(ReadOnlyMemory<Log> logs)
        {
            foreach (var log in logs.Span) Logs.Enqueue(log);
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task WriteLogAsync()
    {
        var customQueueLogWriter = new CustomQueueLogWriter();

        Parallel.ForEach(Enumerable.Range(0, 1000), index =>
        {
            customQueueLogWriter.WriteLog(CreateLog(string.Empty, index.ToString(), index));
        });

        await WaitUntilAsync(() => customQueueLogWriter.Logs.Count == 1000);
        Assert.HasCount(1000, customQueueLogWriter.Logs);
    }

    [TestMethod]
    public async Task WriteLogAsync_ShouldKeepQueuesIsolatedBetweenInstances()
    {
        var firstQueueLogWriter = new CustomQueueLogWriter();
        var secondQueueLogWriter = new CustomQueueLogWriter();

        Parallel.ForEach(Enumerable.Range(0, 500), index =>
        {
            firstQueueLogWriter.WriteLog(CreateLog("first", index.ToString(), index));
            secondQueueLogWriter.WriteLog(CreateLog("second", index.ToString(), index));
        });

        await WaitUntilAsync(() => firstQueueLogWriter.Logs.Count == 500 && secondQueueLogWriter.Logs.Count == 500);

        Assert.IsTrue(firstQueueLogWriter.Logs.All(log => log.Name == "first"));
        Assert.IsTrue(secondQueueLogWriter.Logs.All(log => log.Name == "second"));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (condition()) return;
            await Task.Delay(10);
        }

        Assert.Fail("Condition was not met within the expected time.");
    }

    private class FirstLogWriter : ILogWriter
    {
        public ConcurrentQueue<Log> Logs { get; } = new();

        public void WriteLog(Log log)
        {
            Logs.Enqueue(log);
        }
    }

    private class SecondLogWriter : ILogWriter
    {
        public ConcurrentQueue<Log> Logs { get; } = new();

        public void WriteLog(Log log)
        {
            Logs.Enqueue(log);
        }
    }

    [TestMethod]
    public void AddImplementation_ShouldBindEachProviderToItsOwnWriter()
    {
        var services = new ServiceCollection();

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddImplementation<FirstLogWriter>();
            builder.AddImplementation<SecondLogWriter>();
        });

        using var serviceProvider = services.BuildServiceProvider();
        var loggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>();
        var firstLogWriter = serviceProvider.GetRequiredService<FirstLogWriter>();
        var secondLogWriter = serviceProvider.GetRequiredService<SecondLogWriter>();
        var logger = loggerFactory.CreateLogger<QueueLogWriterTest>();

        logger.LogError("test message");

        Assert.HasCount(1, firstLogWriter.Logs);
        Assert.HasCount(1, secondLogWriter.Logs);
        Assert.AreEqual("test message", firstLogWriter.Logs.Single().Message);
        Assert.AreEqual("test message", secondLogWriter.Logs.Single().Message);
    }

    private sealed class DisposableLogWriter : ILogWriter, IDisposable
    {
        public int DisposeCount { get; private set; }
        public void WriteLog(Log log) { }

        public void Dispose()
        {
            if (++DisposeCount != 1) throw new InvalidOperationException("Writer was disposed twice.");
        }
    }

    [TestMethod]
    public void AddImplementation_ShouldLeaveWriterDisposalToContainer()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddImplementation<DisposableLogWriter>().AddImplementation<DisposableLogWriter>());

        DisposableLogWriter writer;
        using (var container = services.BuildServiceProvider())
        {
            writer = container.GetRequiredService<DisposableLogWriter>();
            var provider = container.GetServices<ILoggerProvider>().Single();
            provider.Dispose();
            Assert.AreEqual(0, writer.DisposeCount);
        }

        Assert.AreEqual(1, writer.DisposeCount);
    }

    private class BlockingQueueLogWriter : QueueLogWriter
    {
        public BlockingQueueLogWriter() { }

        public BlockingQueueLogWriter(int capacity) : base(capacity) { }

        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource allowWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<Log> Logs { get; } = new();

        public Task Started => started.Task;

        public void ReleaseWrites()
        {
            allowWrite.TrySetResult();
        }

        protected override async Task WriteAsync(ReadOnlyMemory<Log> logs)
        {
            started.TrySetResult();
            await allowWrite.Task;
            foreach (var log in logs.Span) Logs.Enqueue(log);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WriteLog_WhenFull_ShouldWaitForSpaceOrQueueClosure(bool disposeWhileWaiting)
    {
        using var writer = new BlockingQueueLogWriter(2);
        var producerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(5);
        Task? disposeTask = null;
        Task pendingWrite;
        try
        {
            writer.WriteLog(CreateLog("capacity", "in flight", 0));
            await writer.Started.WaitAsync(timeout);
            writer.WriteLog(CreateLog("capacity", "queued first", 1));
            writer.WriteLog(CreateLog("capacity", "queued second", 2));

            pendingWrite = Task.Run(() =>
            {
                producerStarted.SetResult();
                writer.WriteLog(CreateLog("capacity", "waiting", 3));
            });
            await producerStarted.Task.WaitAsync(timeout);
            await Assert.ThrowsExactlyAsync<TimeoutException>(() => pendingWrite.WaitAsync(TimeSpan.FromMilliseconds(50)));

            if (disposeWhileWaiting)
            {
                disposeTask = Task.Run(writer.Dispose);
                await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => pendingWrite.WaitAsync(timeout));
            }
        }
        finally
        {
            writer.ReleaseWrites();
        }

        if (disposeTask is not null)
        {
            await disposeTask.WaitAsync(timeout);
        }
        else
        {
            await pendingWrite.WaitAsync(timeout);
            writer.Dispose();
        }

        int[] expected = disposeWhileWaiting ? [0, 1, 2] : [0, 1, 2, 3];
        CollectionAssert.AreEqual(expected, writer.Logs.Select(log => log.EventId.Id).ToArray());
    }

    private sealed class FailingMaintenanceWriter : CustomQueueLogWriter
    {
        public IOException Error { get; } = new("Cleanup failed.");
        protected override Action? OnQueueLogWriting => () => throw Error;
    }

    [TestMethod]
    public async Task MaintenanceFailure_ShouldAllowWritesAndReportOnDispose()
    {
        using var writer = new FailingMaintenanceWriter();
        writer.WriteLog(CreateLog("maintenance", "first", 1));
        await WaitUntilAsync(() => writer.Logs.Count == 1);
        writer.WriteLog(CreateLog("maintenance", "second", 2));

        Assert.AreSame(writer.Error, Assert.ThrowsExactly<IOException>(writer.Dispose));
        CollectionAssert.AreEqual(new[] { 1, 2 }, writer.Logs.Select(log => log.EventId.Id).ToArray());
    }

    [TestMethod]
    public async Task Dispose_ShouldFlushQueuedLogsBeforeReturning()
    {
        var queueLogWriter = new BlockingQueueLogWriter();

        queueLogWriter.WriteLog(new Log(LogLevel.Error, "first", new EventId(1), "first", null));
        await queueLogWriter.Started;
        queueLogWriter.WriteLog(new Log(LogLevel.Error, "second", new EventId(2), "second", null));

        var disposeTask = Task.Run(queueLogWriter.Dispose);

        await Task.Delay(50);
        Assert.IsFalse(disposeTask.IsCompleted);

        queueLogWriter.ReleaseWrites();
        await disposeTask;

        Assert.HasCount(2, queueLogWriter.Logs);
        CollectionAssert.AreEquivalent(new[] { "first", "second" }, queueLogWriter.Logs.Select(log => log.Message).ToArray());
    }

    [TestMethod]
    public void WriteLog_AfterDispose_ShouldThrowObjectDisposedException()
    {
        var queueLogWriter = new CustomQueueLogWriter();
        queueLogWriter.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() =>
            queueLogWriter.WriteLog(CreateLog("disposed", "message", 1))
        );
    }

    [TestMethod]
    public void Dispose_ImmediatelyAfterWrites_ShouldFlushQueuedLogs()
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            var queueLogWriter = new CustomQueueLogWriter();
            Parallel.For(0, 100, index => queueLogWriter.WriteLog(CreateLog("flush", "message", index)));
            queueLogWriter.Dispose();

            Assert.HasCount(100, queueLogWriter.Logs);
        }
    }

    private sealed class BatchQueueLogWriter : QueueLogWriter
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<Log[]> Batches { get; } = [];
        public Task Started => started.Task;
        public void Release() => release.TrySetResult();

        protected override int MaxBatchSize => 3;
        protected override async Task WriteAsync(ReadOnlyMemory<Log> logs)
        {
            started.TrySetResult();
            await release.Task;
            Batches.Add(logs.ToArray());
        }
    }

    [TestMethod]
    public async Task WriteLog_ShouldBatchAvailableLogsInOrderWithoutWaitingForFullBatch()
    {
        using var writer = new BatchQueueLogWriter();
        try
        {
            writer.WriteLog(CreateLog("batch", "first", 0));
            await writer.Started.WaitAsync(TimeSpan.FromSeconds(5));

            for (var i = 1; i <= 7; i++)
            {
                writer.WriteLog(CreateLog("batch", "queued", i));
            }
        }
        finally
        {
            writer.Release();
        }

        writer.Dispose();

        CollectionAssert.AreEqual(new[] { 1, 3, 3, 1 }, writer.Batches.Select(batch => batch.Length).ToArray());
        CollectionAssert.AreEqual(Enumerable.Range(0, 8).ToArray(), writer.Batches.SelectMany(batch => batch).Select(log => log.EventId.Id).ToArray());
    }

    private sealed class FailingQueueLogWriter : QueueLogWriter
    {
        public InvalidOperationException Failure { get; } = new("Write failed.");

        protected override Task WriteAsync(ReadOnlyMemory<Log> logs) => throw Failure;
    }

    [TestMethod]
    public void DisposeAndSubsequentWrites_ShouldReportOriginalWriteFailure()
    {
        var writer = new FailingQueueLogWriter();
        writer.WriteLog(CreateLog("failure", "message", 0));

        Assert.AreSame(writer.Failure, Assert.ThrowsExactly<InvalidOperationException>(writer.Dispose));
        Assert.AreSame(writer.Failure, Assert.ThrowsExactly<InvalidOperationException>(() =>
            writer.WriteLog(CreateLog("failure", "message", 1))));
    }

    private static Log CreateLog(string name, string message, int eventId, Exception? exception = null)
    {
        return new Log(LogLevel.Error, name, new EventId(eventId), message, exception);
    }
}
