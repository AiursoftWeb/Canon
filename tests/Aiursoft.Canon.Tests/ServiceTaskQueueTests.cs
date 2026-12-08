using Aiursoft.Canon.TaskQueue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aiursoft.Canon.Tests;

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
}
