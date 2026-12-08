using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aiursoft.Canon.TaskQueue;

public class TaskQueueWorkerService(
    ServiceTaskQueue taskQueue,
    IServiceScopeFactory serviceScopeFactory,
    ILogger<TaskQueueWorkerService> logger) : IHostedService, IDisposable
{
    private Timer? _timer;
    private Timer? _cleanupTimer;
    private int _isProcessing;
    private int _disposed;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        logger.LogInformation("Task Queue Worker is starting");
        _timer = new Timer(ProcessTasks, null, TimeSpan.Zero, TimeSpan.FromMilliseconds(100));
        _cleanupTimer = new Timer(CleanupOldTasks, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5));
        return Task.CompletedTask;
    }

    private void ProcessTasks(object? state)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _isProcessing, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            var queues = taskQueue.GetQueuesWithPendingTasks().ToList();
            foreach (var queueName in queues)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    break;
                }

                var task = taskQueue.TryDequeueNextTask(queueName);
                if (task != null)
                {
                    _ = Task.Run(async () => await ProcessTaskAsync(task));
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Task Queue Worker: failed to process pending tasks");
        }
        finally
        {
            Interlocked.Exchange(ref _isProcessing, 0);
        }
    }

    private async Task ProcessTaskAsync(TaskExecutionInfo task)
    {
        try
        {
            logger.LogInformation("Processing task {TaskId} ({TaskName}) from queue {QueueName}",
                task.TaskId, task.TaskName, task.QueueName);

            using var scope = serviceScopeFactory.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService(task.ServiceType);
            await task.TaskAction(service);

            taskQueue.CompleteTask(task.TaskId, true);
            logger.LogInformation("Task {TaskId} ({TaskName}) completed successfully", task.TaskId, task.TaskName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Task {TaskId} ({TaskName}) failed with error: {Error}",
                task.TaskId, task.TaskName, ex.Message);
            taskQueue.CompleteTask(task.TaskId, false, ex.ToString());
        }
    }

    private void CleanupOldTasks(object? state)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            logger.LogInformation("Task Queue Worker: cleaning up old task records");
            taskQueue.CleanupOldCompletedTasks(TimeSpan.FromHours(1));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Task Queue Worker: failed to clean up old task records");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        logger.LogInformation("Task Queue Worker is stopping");
        try
        {
            _timer?.Change(Timeout.Infinite, 0);
            _cleanupTimer?.Change(Timeout.Infinite, 0);
        }
        catch (ObjectDisposedException)
        {
            // Ignore race if Dispose ran concurrently with StopAsync.
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _timer?.Dispose();
        _cleanupTimer?.Dispose();
        GC.SuppressFinalize(this);
    }
}
