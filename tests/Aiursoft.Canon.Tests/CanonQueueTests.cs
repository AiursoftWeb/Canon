using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

namespace Aiursoft.Canon.Tests;

[TestClass]
public class CanonQueueTests
{
    private IServiceProvider? _serviceProvider;

    [TestInitialize]
    public void Init()
    {
        var dbContext = new SqlDbContext();
        dbContext.Database.EnsureDeleted();
        dbContext.Database.EnsureCreated();

        _serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddTaskCanon()
            .AddScoped<DemoController>()
            .AddTransient<DemoService>()
            .AddDbContext<SqlDbContext>()
            .BuildServiceProvider();
    }

    [TestCleanup]
    public void Clean()
    {
        DemoService.DoneTimes = 0;
        DemoService.Done = false;
        DemoService.DoneAsync = false;
    }

    [TestMethod]
    public async Task TestCanonQueueMultipleTimes()
    {
        await TestCanonQueue();
        await Task.Delay(100);
        Clean();
        await TestCanonQueue();
    }

    [TestMethod]
    public async Task TestCanonQueue()
    {
        var controller = _serviceProvider?.GetRequiredService<DemoController>();
        var stopwatch = new Stopwatch();
        stopwatch.Start();
        controller?.QueueActionAsync();
        stopwatch.Stop();
        Assert.IsLessThan(1000, stopwatch.ElapsedMilliseconds, "Demo action should finish very fast.");
        Assert.IsFalse(DemoService.DoneAsync, "When demo action finished, work is not over yet.");

        stopwatch = new Stopwatch();
        stopwatch.Start();
        while (DemoService.DoneTimes != 32)
        {
            await Task.Delay(20);
            Console.WriteLine(
                $"Waited for {stopwatch.Elapsed}. And {DemoService.DoneTimes} tasks are finished.");
        }
        stopwatch.Stop();
        Assert.IsLessThan(5000, stopwatch.ElapsedMilliseconds, "All actions should finish in 5 seconds.");
    }

    private sealed class DisposableFailingQueueDependency(TaskCompletionSource<bool> disposedSignal) : IDisposable
    {
        public Task FailAsync() => throw new InvalidOperationException("Queue dependency failure");

        public void Dispose()
        {
            disposedSignal.TrySetResult(true);
        }
    }

    [TestMethod]
    public async Task QueueNew_WithStartEngineFalse_DoesNotRunUntilRunTasksInQueueCalled()
    {
        var queue = _serviceProvider!.GetRequiredService<CanonQueue>();
        var executed = 0;

        queue.QueueNew(() =>
        {
            Interlocked.Increment(ref executed);
            return Task.CompletedTask;
        }, startTheEngine: false);
        queue.QueueNew(() =>
        {
            Interlocked.Increment(ref executed);
            return Task.CompletedTask;
        }, startTheEngine: false);

        Assert.AreEqual(0, executed);
        Assert.IsTrue(queue.Engine.IsCompleted);

        await queue.RunTasksInQueue(2);
        Assert.AreEqual(2, executed);
    }

    [TestMethod]
    public async Task RunTasksInQueue_WithNonPositiveParallelism_ThrowsArgumentOutOfRangeException()
    {
        var queue = _serviceProvider!.GetRequiredService<CanonQueue>();

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => queue.RunTasksInQueue(0));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => queue.RunTasksInQueue(-1));
    }

    [TestMethod]
    public async Task QueueWithDependency_WhenTaskThrows_CatchesExceptionAndDisposesDependency()
    {
        var disposedSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection()
            .AddLogging()
            .AddTaskCanon()
            .AddSingleton(disposedSignal)
            .AddTransient<DisposableFailingQueueDependency>()
            .BuildServiceProvider();

        var queue = services.GetRequiredService<CanonQueue>();
        queue.QueueWithDependency<DisposableFailingQueueDependency>(dep => dep.FailAsync());

        await queue.Engine;
        var completed = await Task.WhenAny(disposedSignal.Task, Task.Delay(3000));
        Assert.AreEqual(disposedSignal.Task, completed);
        Assert.IsTrue(await disposedSignal.Task);
    }
}
