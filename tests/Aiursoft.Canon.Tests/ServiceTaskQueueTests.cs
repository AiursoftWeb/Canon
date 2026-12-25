using System.Collections.Concurrent;
using Aiursoft.Canon.TaskQueue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aiursoft.Canon.Tests;

internal sealed class QueueWorkerTestService
{
    public int ExecutedCount;
}

internal sealed class UnregisteredQueueService;

[TestClass]
public class ServiceTaskQueueTests
{
    [TestMethod]
    public void HasPendingOrProcessingTasks_QueueDoesNotExist_ReturnsFalse()
    {
        var queue = new ServiceTaskQueue();

        var result = queue.HasPendingOrProcessingTasks("nonexistent");

        Assert.IsFalse(result);
    }

    [TestMethod]
    public void HasPendingOrProcessingTasks_QueueHasPendingTasks_ReturnsTrue()
    {
        var queue = new ServiceTaskQueue();
        queue.QueueWithDependency<object>("myQueue", "test", _ => Task.CompletedTask);

        var result = queue.HasPendingOrProcessingTasks("myQueue");

        Assert.IsTrue(result);
    }

    [TestMethod]
    public void HasPendingOrProcessingTasks_QueueProcessing_ReturnsTrue()
    {
        var queue = new ServiceTaskQueue();
        queue.QueueWithDependency<object>("myQueue", "test", _ => Task.CompletedTask);
        var task = queue.TryDequeueNextTask("myQueue");

        Assert.IsNotNull(task);
        var result = queue.HasPendingOrProcessingTasks("myQueue");

        Assert.IsTrue(result);
    }

    [TestMethod]
    public void HasPendingOrProcessingTasks_AfterCompletion_ReturnsFalse()
    {
        var queue = new ServiceTaskQueue();
        queue.QueueWithDependency<object>("myQueue", "test", _ => Task.CompletedTask);
        var task = queue.TryDequeueNextTask("myQueue");
        queue.CompleteTask(task!.TaskId, true);

        var result = queue.HasPendingOrProcessingTasks("myQueue");

        Assert.IsFalse(result);
    }

    [TestMethod]
    public void HasPendingOrProcessingTasks_MultipleQueues_Independent()
    {
        var queue = new ServiceTaskQueue();
        queue.QueueWithDependency<object>("queueA", "test", _ => Task.CompletedTask);

        Assert.IsTrue(queue.HasPendingOrProcessingTasks("queueA"));
        Assert.IsFalse(queue.HasPendingOrProcessingTasks("queueB"));
    }

    [TestMethod]
    public async Task WorkerService_RapidStartStopDispose_DoesNotThrowObjectDisposedException()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new object());
        await using var provider = services.BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        for (var i = 0; i < 100; i++)
        {
            var queue = new ServiceTaskQueue();
            queue.QueueWithDependency<object>($"q-{i}", "work", _ => Task.CompletedTask);
            var worker = new TaskQueueWorkerService(
                queue,
                scopeFactory,
                NullLogger<TaskQueueWorkerService>.Instance);

            await worker.StartAsync(CancellationToken.None);
            // Immediately stop and dispose while the dueTime=0 timer callback is racing on the ThreadPool.
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
            // Idempotent Dispose and StopAsync after Dispose must not throw.
            worker.Dispose();
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public void AddTaskQueueEngine_RegistersQueueAndWorkerService()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddTaskQueueEngine();
        using var provider = services.BuildServiceProvider();

        var queue1 = provider.GetRequiredService<ServiceTaskQueue>();
        var queue2 = provider.GetRequiredService<ServiceTaskQueue>();
        var hostedServices = provider.GetServices<IHostedService>().ToList();

        Assert.AreSame(queue1, queue2);
        Assert.IsTrue(hostedServices.OfType<TaskQueueWorkerService>().Any());
    }

    [TestMethod]
    public void QueueWithDependency_SingleParamOverload_DefaultsNamesToServiceTypeName()
    {
        var queue = new ServiceTaskQueue();

        var taskId = queue.QueueWithDependency<QueueWorkerTestService>(_ => Task.CompletedTask);

        var task = queue.GetAllTasks().Single(t => t.TaskId == taskId);
        Assert.AreEqual(nameof(QueueWorkerTestService), task.QueueName);
        Assert.AreEqual(nameof(QueueWorkerTestService), task.TaskName);
        Assert.AreEqual(typeof(QueueWorkerTestService), task.ServiceType);
        Assert.AreEqual(TaskTriggerSource.Unknown, task.TriggerSource);
        Assert.AreEqual(TaskExecutionStatus.Pending, task.Status);
    }

    [TestMethod]
    public async Task QueryMethods_PendingProcessingAndRecentCompleted_ReturnExpectedTasks()
    {
        var queue = new ServiceTaskQueue();
        var id1 = queue.QueueWithDependency<object>("q1", "task1", _ => Task.CompletedTask);
        var id2 = queue.QueueWithDependency<object>("q2", "task2", _ => Task.CompletedTask);
        var id3 = queue.QueueWithDependency<object>("q3", "task3", _ => Task.CompletedTask);

        Assert.HasCount(3, queue.GetPendingTasks().ToList());
        Assert.IsEmpty(queue.GetProcessingTasks().ToList());
        Assert.IsEmpty(queue.GetRecentCompletedTasks(TimeSpan.FromMinutes(5)).ToList());

        var dequeued1 = queue.TryDequeueNextTask("q1");
        Assert.IsNotNull(dequeued1);
        Assert.AreEqual(id1, dequeued1.TaskId);

        var processing = queue.GetProcessingTasks().ToList();
        Assert.HasCount(1, processing);
        Assert.AreEqual(id1, processing[0].TaskId);

        var pending = queue.GetPendingTasks().ToList();
        Assert.HasCount(2, pending);
        Assert.IsTrue(pending.Any(t => t.TaskId == id2));
        Assert.IsTrue(pending.Any(t => t.TaskId == id3));

        queue.CompleteTask(id1, true);
        await Task.Delay(15);

        var dequeued2 = queue.TryDequeueNextTask("q2");
        Assert.IsNotNull(dequeued2);
        queue.CompleteTask(id2, false, "boom");

        var recent = queue.GetRecentCompletedTasks(TimeSpan.FromMinutes(5)).ToList();
        Assert.HasCount(2, recent);
        Assert.AreEqual(id2, recent[0].TaskId);
        Assert.AreEqual(TaskExecutionStatus.Failed, recent[0].Status);
        Assert.AreEqual("boom", recent[0].ErrorMessage);
        Assert.AreEqual(id1, recent[1].TaskId);
        Assert.AreEqual(TaskExecutionStatus.Success, recent[1].Status);

        Assert.IsEmpty(queue.GetRecentCompletedTasks(TimeSpan.Zero).ToList());
    }

    [TestMethod]
    public void CancelTask_NonExistentOrNonPending_ReturnsFalse()
    {
        var queue = new ServiceTaskQueue();
        Assert.IsFalse(queue.CancelTask(Guid.NewGuid()));

        var id = queue.QueueWithDependency<object>("q", "t", _ => Task.CompletedTask);
        var task = queue.TryDequeueNextTask("q");
        Assert.IsNotNull(task);
        Assert.IsFalse(queue.CancelTask(id));

        queue.CompleteTask(id, true);
        Assert.IsFalse(queue.CancelTask(id));

        var id2 = queue.QueueWithDependency<object>("q", "t2", _ => Task.CompletedTask);
        Assert.IsTrue(queue.CancelTask(id2));
        Assert.IsFalse(queue.CancelTask(id2));
    }

    [TestMethod]
    public void TryDequeueNextTask_EdgeCases_HandlesUnknownProcessingCancelledAndEmptyQueues()
    {
        var queue = new ServiceTaskQueue();

        // Unknown queue
        Assert.IsNull(queue.TryDequeueNextTask("unknown"));

        var id1 = queue.QueueWithDependency<object>("q", "t1", _ => Task.CompletedTask);
        var id2 = queue.QueueWithDependency<object>("q", "t2", _ => Task.CompletedTask);
        var id3 = queue.QueueWithDependency<object>("q", "t3", _ => Task.CompletedTask);

        // Cancel first task; TryDequeueNextTask should skip it and return id2
        Assert.IsTrue(queue.CancelTask(id1));
        var dequeued = queue.TryDequeueNextTask("q");
        Assert.IsNotNull(dequeued);
        Assert.AreEqual(id2, dequeued.TaskId);

        // While q is processing, TryDequeueNextTask returns null
        Assert.IsNull(queue.TryDequeueNextTask("q"));

        // Complete id2, cancel id3, then TryDequeueNextTask skips id3 and returns null
        queue.CompleteTask(id2, true);
        Assert.IsTrue(queue.CancelTask(id3));
        Assert.IsNull(queue.TryDequeueNextTask("q"));

        var queues = queue.GetQueuesWithPendingTasks().ToList();
        Assert.Contains("q", queues);
    }

    [TestMethod]
    public async Task CleanupOldCompletedTasks_RemovesOnlyExpiredCompletedTasks()
    {
        var queue = new ServiceTaskQueue();
        var oldId = queue.QueueWithDependency<object>("q1", "old", _ => Task.CompletedTask);
        var pendingId = queue.QueueWithDependency<object>("q2", "pending", _ => Task.CompletedTask);

        var dequeuedOld = queue.TryDequeueNextTask("q1");
        Assert.IsNotNull(dequeuedOld);
        queue.CompleteTask(oldId, true);

        await Task.Delay(50);

        var recentId = queue.QueueWithDependency<object>("q1", "recent", _ => Task.CompletedTask);
        var dequeuedRecent = queue.TryDequeueNextTask("q1");
        Assert.IsNotNull(dequeuedRecent);
        queue.CompleteTask(recentId, true);

        queue.CleanupOldCompletedTasks(TimeSpan.FromMilliseconds(25));

        var remainingIds = queue.GetAllTasks().Select(t => t.TaskId).ToHashSet();
        Assert.DoesNotContain(oldId, remainingIds);
        Assert.Contains(recentId, remainingIds);
        Assert.Contains(pendingId, remainingIds);
    }

    [TestMethod]
    public async Task WorkerService_StartAsyncAfterDispose_DoesNotProcessTasks()
    {
        var services = new ServiceCollection();
        services.AddSingleton<QueueWorkerTestService>();
        await using var provider = services.BuildServiceProvider();

        var queue = new ServiceTaskQueue();
        var taskId = queue.QueueWithDependency<QueueWorkerTestService>("q", "work", svc =>
        {
            Interlocked.Increment(ref svc.ExecutedCount);
            return Task.CompletedTask;
        });

        var worker = new TaskQueueWorkerService(
            queue,
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TaskQueueWorkerService>.Instance);

        worker.Dispose();
        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(150);

        var task = queue.GetAllTasks().Single(t => t.TaskId == taskId);
        Assert.AreEqual(TaskExecutionStatus.Pending, task.Status);
        Assert.AreEqual(0, provider.GetRequiredService<QueueWorkerTestService>().ExecutedCount);
    }

    [TestMethod]
    public async Task WorkerService_ExecutesTasksSuccessfully_SeriallyPerQueueAndParallelAcrossQueues()
    {
        var services = new ServiceCollection();
        services.AddSingleton<QueueWorkerTestService>();
        await using var provider = services.BuildServiceProvider();

        var queue = new ServiceTaskQueue();
        var activeInSerialQueue = 0;
        var maxConcurrentInSerialQueue = 0;
        var serialOrder = new ConcurrentQueue<int>();

        var id1 = queue.QueueWithDependency<QueueWorkerTestService>("serial", "s1", async svc =>
        {
            var current = Interlocked.Increment(ref activeInSerialQueue);
            maxConcurrentInSerialQueue = Math.Max(maxConcurrentInSerialQueue, current);
            await Task.Delay(40);
            serialOrder.Enqueue(1);
            Interlocked.Increment(ref svc.ExecutedCount);
            Interlocked.Decrement(ref activeInSerialQueue);
        });

        var id2 = queue.QueueWithDependency<QueueWorkerTestService>("serial", "s2", async svc =>
        {
            var current = Interlocked.Increment(ref activeInSerialQueue);
            maxConcurrentInSerialQueue = Math.Max(maxConcurrentInSerialQueue, current);
            await Task.Delay(20);
            serialOrder.Enqueue(2);
            Interlocked.Increment(ref svc.ExecutedCount);
            Interlocked.Decrement(ref activeInSerialQueue);
        });

        // Two tasks in different queues should run concurrently.
        var q1Started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var q2Started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var p1 = queue.QueueWithDependency<QueueWorkerTestService>("parallel-a", "pa", async svc =>
        {
            q1Started.TrySetResult(true);
            await q2Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Interlocked.Increment(ref svc.ExecutedCount);
        });
        var p2 = queue.QueueWithDependency<QueueWorkerTestService>("parallel-b", "pb", async svc =>
        {
            q2Started.TrySetResult(true);
            await q1Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Interlocked.Increment(ref svc.ExecutedCount);
        });

        using var worker = new TaskQueueWorkerService(
            queue,
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TaskQueueWorkerService>.Instance);

        await worker.StartAsync(CancellationToken.None);

        var trackedIds = new[] { id1, id2, p1, p2 };
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline &&
               queue.GetAllTasks().Count(t => trackedIds.Contains(t.TaskId) && t.Status == TaskExecutionStatus.Success) < 4)
        {
            await Task.Delay(25);
        }

        await worker.StopAsync(CancellationToken.None);

        foreach (var id in trackedIds)
        {
            var info = queue.GetAllTasks().Single(t => t.TaskId == id);
            Assert.AreEqual(TaskExecutionStatus.Success, info.Status);
            Assert.IsNotNull(info.StartedAt);
            Assert.IsNotNull(info.CompletedAt);
            Assert.IsNull(info.ErrorMessage);
        }

        Assert.AreEqual(1, maxConcurrentInSerialQueue);
        CollectionAssert.AreEqual(new[] { 1, 2 }, serialOrder.ToArray());
        Assert.AreEqual(4, provider.GetRequiredService<QueueWorkerTestService>().ExecutedCount);
    }

    [TestMethod]
    public async Task WorkerService_WhenTaskFailsOrServiceMissing_MarksFailedAndContinuesQueue()
    {
        var services = new ServiceCollection();
        services.AddSingleton<QueueWorkerTestService>();
        await using var provider = services.BuildServiceProvider();

        var queue = new ServiceTaskQueue();
        var failingId = queue.QueueWithDependency<QueueWorkerTestService>("errQueue", "fail", _ =>
            throw new InvalidOperationException("intentional worker failure"));
        var followUpId = queue.QueueWithDependency<QueueWorkerTestService>("errQueue", "followup", svc =>
        {
            Interlocked.Increment(ref svc.ExecutedCount);
            return Task.CompletedTask;
        });
        var missingServiceId = queue.QueueWithDependency<UnregisteredQueueService>("missingQueue", "missing", _ => Task.CompletedTask);

        using var worker = new TaskQueueWorkerService(
            queue,
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TaskQueueWorkerService>.Instance);

        await worker.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline &&
               queue.GetAllTasks().Any(t => t.Status is TaskExecutionStatus.Pending or TaskExecutionStatus.Processing))
        {
            await Task.Delay(25);
        }

        await worker.StopAsync(CancellationToken.None);

        var failingTask = queue.GetAllTasks().Single(t => t.TaskId == failingId);
        Assert.AreEqual(TaskExecutionStatus.Failed, failingTask.Status);
        Assert.IsNotNull(failingTask.ErrorMessage);
        Assert.Contains("intentional worker failure", failingTask.ErrorMessage);

        var followUpTask = queue.GetAllTasks().Single(t => t.TaskId == followUpId);
        Assert.AreEqual(TaskExecutionStatus.Success, followUpTask.Status);
        Assert.AreEqual(1, provider.GetRequiredService<QueueWorkerTestService>().ExecutedCount);

        var missingTask = queue.GetAllTasks().Single(t => t.TaskId == missingServiceId);
        Assert.AreEqual(TaskExecutionStatus.Failed, missingTask.Status);
        Assert.IsNotNull(missingTask.ErrorMessage);
    }
}
