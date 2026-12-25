using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;

namespace Aiursoft.Canon.Tests;

[TestClass]
public class RetryEngineTests
{
    private readonly ILogger<RetryEngine> _logger = LoggerFactory.Create(logging => logging.AddConsole()).CreateLogger<RetryEngine>();

    private sealed class CaptureLogger : ILogger<RetryEngine>
    {
        public ConcurrentQueue<LogLevel> Levels { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Levels.Enqueue(logLevel);
    }

    [TestMethod]
    public async Task RunWithRetry_ThrowsExceptionAfterMaxAttempts()
    {
        var engine = new RetryEngine(_logger);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            engine.RunWithRetry<int>(_ => throw new InvalidOperationException("Test exception"), attempts: 3));
    }

    [TestMethod]
    public async Task RunWithRetryWithoutResponse_ReturnsResultOnSuccess()
    {
        var engine = new RetryEngine(_logger);

        await engine.RunWithRetry(attempt =>
        {
            if (attempt == 2)
            {
                return Task.CompletedTask;
            }

            throw new Exception("Test exception");
        }, attempts: 3);
    }

    [TestMethod]
    public async Task RunWithRetry_ReturnsResultOnSuccess()
    {
        var engine = new RetryEngine(_logger);

        var result = await engine.RunWithRetry(attempt =>
        {
            if (attempt == 2)
            {
                return Task.FromResult(42);
            }

            throw new Exception("Test exception");
        }, attempts: 3);

        Assert.AreEqual(42, result);
    }

    [TestMethod]
    public async Task RunWithRetry_LogsIntermediateFailuresAsWarningNotCritical()
    {
        var capture = new CaptureLogger();
        var engine = new RetryEngine(capture);

        var result = await engine.RunWithRetry(attempt =>
        {
            if (attempt == 2)
            {
                return Task.FromResult(7);
            }

            throw new InvalidOperationException("Transient failure");
        }, attempts: 3);

        Assert.AreEqual(7, result);
        Assert.IsTrue(capture.Levels.Contains(LogLevel.Warning));
        Assert.IsFalse(capture.Levels.Any(level => level >= LogLevel.Error));
    }

    [TestMethod]
    public async Task RunWithRetry_ShouldNotRetry()
    {
        var engine = new RetryEngine(_logger);

        try
        {
            await engine.RunWithRetry<int>(
                // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
                attempt =>
                {
                    if (attempt == 1)
                    {
                        throw new BadImageFormatException("Test BadImageFormatException");
                    }
                    throw new WebException("Test exception");
                },
                attempts: int.MaxValue,
                when: e => e is BadImageFormatException);
            Assert.Fail("Should not success!");
        }
        catch (Exception e)
        {
            Assert.IsTrue(e is WebException);
        }
    }

    [TestMethod]
    public async Task RunWithRetry_WhenTaskCanceled_RethrowsImmediatelyWithoutRetryOrOnError()
    {
        var engine = new RetryEngine(_logger);
        var attempts = 0;
        var errorCallbackCount = 0;

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() =>
            engine.RunWithRetry<int>(_ =>
            {
                attempts++;
                throw new TaskCanceledException("cancelled");
            }, attempts: 3, onError: _ => errorCallbackCount++));

        Assert.AreEqual(1, attempts);
        Assert.AreEqual(0, errorCallbackCount);
    }

    [TestMethod]
    public async Task RunWithRetry_WithZeroAttempts_ThrowsInvalidOperationException()
    {
        var engine = new RetryEngine(_logger);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            engine.RunWithRetry(_ => Task.FromResult(1), attempts: 0));
    }

    [TestMethod]
    public async Task RunWithRetry_InvokesOnErrorOnEachFailure()
    {
        var engine = new RetryEngine(_logger);
        var capturedErrors = new List<Exception>();

        var result = await engine.RunWithRetry(attempt =>
        {
            if (attempt < 2)
            {
                throw new InvalidOperationException($"fail-{attempt}");
            }

            return Task.FromResult("ok");
        }, attempts: 3, onError: ex => capturedErrors.Add(ex));

        Assert.AreEqual("ok", result);
        Assert.HasCount(1, capturedErrors);
        Assert.AreEqual("fail-1", capturedErrors[0].Message);
    }
}
