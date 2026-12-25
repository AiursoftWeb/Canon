using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.Canon.ScheduledTasks;
using Aiursoft.Canon.TaskQueue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aiursoft.Canon.Tests;

// ── Fixtures ─────────────────────────────────────────────────────────────────

internal class CounterJob : IBackgroundJob
{
    public string Name        => "Counter Job";
    public string Description => "Counts things.";
    public Task ExecuteAsync() => Task.CompletedTask;
}

internal class CleanupJob : IBackgroundJob
{
    public string Name        => "Cleanup Job";
    public string Description => "Cleans up things.";
    public Task ExecuteAsync() => Task.CompletedTask;
}

// ── Tests ─────────────────────────────────────────────────────────────────────

[TestClass]
public class ScheduledTaskTests
{
    private static (IServiceProvider Provider, RegisteredJob Registration) BuildWithSchedule(
        TimeSpan? period = null,
        TimeSpan? startDelay = null,
        bool skipIfStacked = false)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ServiceTaskQueue>();
        var reg = services.RegisterBackgroundJob<CounterJob>();
        services.RegisterScheduledTask(reg, period, startDelay, skipIfStacked);
        return (services.BuildServiceProvider(), reg);
    }

    // ── Registration storage ──────────────────────────────────────────────────

    [TestMethod]
    public void RegisterScheduledTask_WithExplicitValues_StoredCorrectly()
    {
        var (provider, _) = BuildWithSchedule(
            period:     TimeSpan.FromHours(6),
            startDelay: TimeSpan.FromMinutes(10));

        var schedules = provider.GetServices<ScheduledTaskRegistration>().ToList();

        Assert.AreEqual(1, schedules.Count);
        Assert.AreEqual(typeof(CounterJob),         schedules[0].JobType);
        Assert.AreEqual(TimeSpan.FromHours(6),      schedules[0].Period);
        Assert.AreEqual(TimeSpan.FromMinutes(10),   schedules[0].StartDelay);
    }

    [TestMethod]
    public void RegisterScheduledTask_WithNullPeriod_DefaultsToThreeHours()
    {
        var (provider, _) = BuildWithSchedule(period: null, startDelay: TimeSpan.FromMinutes(1));

        var schedule = provider.GetServices<ScheduledTaskRegistration>().Single();

        Assert.AreEqual(TimeSpan.FromHours(3), schedule.Period);
    }

    [TestMethod]
    public void RegisterScheduledTask_WithNullStartDelay_DefaultsToThreeMinutes()
    {
        var (provider, _) = BuildWithSchedule(period: TimeSpan.FromHours(1), startDelay: null);

        var schedule = provider.GetServices<ScheduledTaskRegistration>().Single();

        Assert.AreEqual(TimeSpan.FromMinutes(3), schedule.StartDelay);
    }

    [TestMethod]
    public void RegisterScheduledTask_WithBothNulls_UsesBothDefaults()
    {
        var (provider, _) = BuildWithSchedule(period: null, startDelay: null);

        var schedule = provider.GetServices<ScheduledTaskRegistration>().Single();

        Assert.AreEqual(TimeSpan.FromHours(3),   schedule.Period);
        Assert.AreEqual(TimeSpan.FromMinutes(3), schedule.StartDelay);
    }

    [TestMethod]
    public void RegisterScheduledTask_MultipleJobs_AllRegistered()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ServiceTaskQueue>();

        var counterReg = services.RegisterBackgroundJob<CounterJob>();
        var cleanupReg = services.RegisterBackgroundJob<CleanupJob>();

        services.RegisterScheduledTask(counterReg, period: TimeSpan.FromHours(1),  startDelay: TimeSpan.FromMinutes(1));
        services.RegisterScheduledTask(cleanupReg, period: TimeSpan.FromHours(6),  startDelay: TimeSpan.FromMinutes(5));

        var provider  = services.BuildServiceProvider();
        var schedules = provider.GetServices<ScheduledTaskRegistration>().ToList();

        Assert.AreEqual(2, schedules.Count);
        Assert.IsTrue(schedules.Any(s => s.JobType == typeof(CounterJob)));
        Assert.IsTrue(schedules.Any(s => s.JobType == typeof(CleanupJob)));
    }

    [TestMethod]
    public void RegisterScheduledTask_JobTypeMatchesRegistration()
    {
        var (provider, reg) = BuildWithSchedule(TimeSpan.FromDays(1), TimeSpan.FromSeconds(30));

        var schedule = provider.GetServices<ScheduledTaskRegistration>().Single();

        Assert.AreEqual(reg.JobType, schedule.JobType);
    }

    // ── Null registration guard ───────────────────────────────────────────────

    [TestMethod]
    public void RegisterScheduledTask_NullRegistration_ThrowsArgumentNullException()
    {
        var services = new ServiceCollection();

        try
        {
            services.RegisterScheduledTask(null!);
            Assert.Fail("Expected ArgumentNullException was not thrown.");
        }
        catch (ArgumentNullException) { }
    }

    // ── SkipIfStacked ──────────────────────────────────────────────────────────

    [TestMethod]
    public void RegisterScheduledTask_SkipIfStacked_DefaultsToFalse()
    {
        var (provider, _) = BuildWithSchedule(period: TimeSpan.FromHours(1), startDelay: null);

        var schedule = provider.GetServices<ScheduledTaskRegistration>().Single();

        Assert.IsFalse(schedule.SkipIfStacked);
    }

    [TestMethod]
    public void RegisterScheduledTask_SkipIfStacked_True_StoredCorrectly()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ServiceTaskQueue>();
        var reg = services.RegisterBackgroundJob<CounterJob>();
        services.RegisterScheduledTask(reg, period: TimeSpan.FromHours(1), skipIfStacked: true);

        var provider  = services.BuildServiceProvider();
        var schedule  = provider.GetServices<ScheduledTaskRegistration>().Single();

        Assert.IsTrue(schedule.SkipIfStacked);
    }

    [TestMethod]
    public void RegisterScheduledTask_SkipIfStacked_False_StoredCorrectly()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ServiceTaskQueue>();
        var reg = services.RegisterBackgroundJob<CounterJob>();
        services.RegisterScheduledTask(reg, period: TimeSpan.FromHours(1), skipIfStacked: false);

        var provider  = services.BuildServiceProvider();
        var schedule  = provider.GetServices<ScheduledTaskRegistration>().Single();

        Assert.IsFalse(schedule.SkipIfStacked);
    }

    // ── AddScheduledTaskEngine & JobSchedulerService ──────────────────────────

    private sealed class CapturingSchedulerLogger : ILogger<JobSchedulerService>
    {
        public List<LogLevel> Levels { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Levels)
            {
                Levels.Add(logLevel);
            }
        }
    }

    private sealed class TrackingJob(TaskCompletionSource<bool> executedSignal) : IBackgroundJob
    {
        public string Name => "Tracking Job";
        public string Description => "Signals when executed.";

        public Task ExecuteAsync()
        {
            executedSignal.TrySetResult(true);
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public void AddScheduledTaskEngine_RegistersJobSchedulerServiceAsHostedService()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddTaskQueueEngine();
        services.RegisterBackgroundJob<CounterJob>();
        services.AddScheduledTaskEngine();

        using var provider = services.BuildServiceProvider();
        var hostedServices = provider.GetServices<IHostedService>().ToList();

        Assert.IsTrue(hostedServices.OfType<JobSchedulerService>().Any());
    }

    [TestMethod]
    public async Task JobSchedulerService_NoScheduledTasks_StartsStopsAndDisposesCleanly()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ServiceTaskQueue>();
        services.RegisterBackgroundJob<CounterJob>();
        using var provider = services.BuildServiceProvider();

        using var scheduler = new JobSchedulerService(
            provider.GetRequiredService<BackgroundJobRegistry>(),
            provider.GetRequiredService<ServiceTaskQueue>(),
            [],
            NullLogger<JobSchedulerService>.Instance);

        await scheduler.StartAsync(CancellationToken.None);
        await scheduler.StopAsync(CancellationToken.None);
    }

    [TestMethod]
    public async Task JobSchedulerService_FiresTimer_EnqueuesScheduledJob()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ServiceTaskQueue>();
        var reg = services.RegisterBackgroundJob<CounterJob>();
        services.RegisterScheduledTask(
            reg,
            period: TimeSpan.FromHours(1),
            startDelay: TimeSpan.FromMilliseconds(20));
        using var provider = services.BuildServiceProvider();

        var queue = provider.GetRequiredService<ServiceTaskQueue>();
        using var scheduler = new JobSchedulerService(
            provider.GetRequiredService<BackgroundJobRegistry>(),
            queue,
            provider.GetServices<ScheduledTaskRegistration>(),
            NullLogger<JobSchedulerService>.Instance);

        await scheduler.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!queue.GetAllTasks().Any() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await scheduler.StopAsync(CancellationToken.None);

        var tasks = queue.GetAllTasks().ToList();
        Assert.IsNotEmpty(tasks);
        Assert.AreEqual(nameof(CounterJob), tasks[0].QueueName);
        Assert.AreEqual(TaskTriggerSource.Scheduled, tasks[0].TriggerSource);
    }

    [TestMethod]
    public async Task JobSchedulerService_SkipIfStackedTrue_SkipsWhenTaskAlreadyPending()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ServiceTaskQueue>();
        var reg = services.RegisterBackgroundJob<CounterJob>();
        services.RegisterScheduledTask(
            reg,
            period: TimeSpan.FromMilliseconds(40),
            startDelay: TimeSpan.FromMilliseconds(10),
            skipIfStacked: true);
        using var provider = services.BuildServiceProvider();

        var queue = provider.GetRequiredService<ServiceTaskQueue>();
        var registry = provider.GetRequiredService<BackgroundJobRegistry>();
        // Pre-enqueue a pending task so the queue is already stacked.
        registry.TriggerNow<CounterJob>();

        using var scheduler = new JobSchedulerService(
            registry,
            queue,
            provider.GetServices<ScheduledTaskRegistration>(),
            NullLogger<JobSchedulerService>.Instance);

        await scheduler.StartAsync(CancellationToken.None);
        await Task.Delay(150);
        await scheduler.StopAsync(CancellationToken.None);

        var tasks = queue.GetAllTasks().ToList();
        Assert.HasCount(1, tasks);
    }

    [TestMethod]
    public async Task JobSchedulerService_SkipIfStackedFalse_EnqueuesEvenWhenTaskPending()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ServiceTaskQueue>();
        var reg = services.RegisterBackgroundJob<CounterJob>();
        services.RegisterScheduledTask(
            reg,
            period: TimeSpan.FromHours(1),
            startDelay: TimeSpan.FromMilliseconds(20),
            skipIfStacked: false);
        using var provider = services.BuildServiceProvider();

        var queue = provider.GetRequiredService<ServiceTaskQueue>();
        var registry = provider.GetRequiredService<BackgroundJobRegistry>();
        registry.TriggerNow<CounterJob>();

        using var scheduler = new JobSchedulerService(
            registry,
            queue,
            provider.GetServices<ScheduledTaskRegistration>(),
            NullLogger<JobSchedulerService>.Instance);

        await scheduler.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (queue.GetAllTasks().Count() < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await scheduler.StopAsync(CancellationToken.None);

        var tasks = queue.GetAllTasks().ToList();
        Assert.IsGreaterThanOrEqualTo(2, tasks.Count);
    }

    [TestMethod]
    public async Task JobSchedulerService_UnregisteredJobType_LogsErrorWithoutCrashing()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ServiceTaskQueue>();
        services.RegisterBackgroundJob<CounterJob>();
        using var provider = services.BuildServiceProvider();

        var logger = new CapturingSchedulerLogger();
        var unregisteredSchedule = new ScheduledTaskRegistration
        {
            JobType = typeof(CleanupJob), // Not registered in BackgroundJobRegistry
            StartDelay = TimeSpan.FromMilliseconds(15),
            Period = TimeSpan.FromHours(1)
        };

        using var scheduler = new JobSchedulerService(
            provider.GetRequiredService<BackgroundJobRegistry>(),
            provider.GetRequiredService<ServiceTaskQueue>(),
            [unregisteredSchedule],
            logger);

        await scheduler.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(3);
        var hasError = false;
        while (DateTime.UtcNow < deadline)
        {
            lock (logger.Levels)
            {
                if (logger.Levels.Contains(LogLevel.Error))
                {
                    hasError = true;
                    break;
                }
            }

            await Task.Delay(20);
        }

        await scheduler.StopAsync(CancellationToken.None);

        Assert.IsTrue(hasError);
    }

    [TestMethod]
    public async Task EndToEnd_ScheduledJob_ExecutesThroughTaskQueueWorker()
    {
        var executedSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(executedSignal);
        services.AddTaskQueueEngine();
        var reg = services.RegisterBackgroundJob<TrackingJob>();
        services.RegisterScheduledTask(
            reg,
            period: TimeSpan.FromHours(1),
            startDelay: TimeSpan.FromMilliseconds(20));
        services.AddScheduledTaskEngine();

        await using var provider = services.BuildServiceProvider();
        var hostedServices = provider.GetServices<IHostedService>().ToList();
        foreach (var svc in hostedServices)
        {
            await svc.StartAsync(CancellationToken.None);
        }

        var completed = await Task.WhenAny(executedSignal.Task, Task.Delay(5000));

        foreach (var svc in hostedServices)
        {
            await svc.StopAsync(CancellationToken.None);
        }

        Assert.AreEqual(executedSignal.Task, completed);
        Assert.IsTrue(await executedSignal.Task);
    }
}
