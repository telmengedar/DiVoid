using Backend.Services.Teams;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Backend.tests.Tests;

/// <summary>Worker scan failures preserve ordinary causes and narrowly redact proven input-quoting chains.</summary>
[TestFixture, Parallelizable, Category("Unit")]
public sealed class TeamsAttachmentWorkerLoggingTests {
    /// <summary>Ordinary worker failure logs retain the actual exception and stage.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task CaptureWorker_OrdinaryFailure_PreservesExceptionObjectAndStage() {
        InvalidOperationException failure = new("synthetic storage unavailable", new IOException("synthetic database connection closed"));
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Mock<IServiceScopeFactory> scopes = new(MockBehavior.Strict);
        scopes.Setup(factory => factory.CreateScope()).Callback(() => { started.TrySetResult(); }).Throws(failure);
        using TeamsLogCapture capture = new();
        using ILoggerFactory logs = LoggerFactory.Create(builder => builder.AddProvider(capture));
        using TeamsAttachmentCaptureWorker worker = new(scopes.Object, logs.CreateLogger<TeamsAttachmentCaptureWorker>());

        await worker.StartAsync(default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(default);

        scopes.Verify(factory => factory.CreateScope(), Times.AtLeastOnce);
        Assert.That(capture.Entries.Any(entry => entry.Level == LogLevel.Error && ReferenceEquals(entry.Exception, failure) &&
            entry.Fields.GetValueOrDefault("Stage") as string == "scope"), Is.True);
        Assert.That(string.Join("\n", capture.Messages), Does.Contain(failure.Message).And.Contain(failure.InnerException!.Message));
    }

    /// <summary>Known input-quoting causes retain locatable type and stack without capability messages.</summary>
    /// <param name="aggregate">The aggregate fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task CaptureWorker_KnownQuotingChain_PreservesTypeAndStackWithoutMessage(bool aggregate) {
        const string PrivateInput = "https://tenant.sharepoint.com/file?tempauth=synthetic-worker-private-capability";
        FormatException quoted = Assert.Throws<FormatException>(() => int.Parse(PrivateInput))!;
        Exception failure = aggregate ? new AggregateException("wrapper", new IOException("ordinary cause"), quoted) : new InvalidOperationException("wrapper", quoted);
        Assert.That(failure.ToString(), Does.Contain(PrivateInput));
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Mock<IServiceScopeFactory> scopes = new(MockBehavior.Strict);
        scopes.Setup(factory => factory.CreateScope()).Callback(() => { started.TrySetResult(); }).Throws(failure);
        using TeamsLogCapture capture = new();
        using ILoggerFactory logs = LoggerFactory.Create(builder => builder.AddProvider(capture));
        using TeamsAttachmentCaptureWorker worker = new(scopes.Object, logs.CreateLogger<TeamsAttachmentCaptureWorker>());

        await worker.StartAsync(default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(default);

        scopes.Verify(factory => factory.CreateScope(), Times.AtLeastOnce);
        Assert.That(capture.Entries.Any(entry => entry.Level == LogLevel.Error && entry.Exception == null &&
            entry.Fields.GetValueOrDefault("Stage") as string == "scope"), Is.True);
        string logged = string.Join("\n", capture.Messages);
        Assert.That(logged, Does.Contain(typeof(FormatException).FullName).And.Contain(nameof(CaptureWorker_KnownQuotingChain_PreservesTypeAndStackWithoutMessage)));
        Assert.That(logged, Does.Not.Contain(PrivateInput).And.Not.Contain("synthetic-worker-private-capability"));
    }

    /// <summary>Requested shutdown cancellation produces no failure log after the canceled operation actually starts.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task CaptureWorker_ShutdownCancellation_DoesNotLogFailure() {
        using CancellationTokenSource stopping = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Mock<IServiceScopeFactory> scopes = new(MockBehavior.Strict);
        scopes.Setup(factory => factory.CreateScope()).Callback(() => { stopping.Cancel(); started.TrySetResult(); }).Throws(new OperationCanceledException());
        using TeamsLogCapture capture = new();
        using ILoggerFactory logs = LoggerFactory.Create(builder => builder.AddProvider(capture));
        using TeamsAttachmentCaptureWorker worker = new(scopes.Object, logs.CreateLogger<TeamsAttachmentCaptureWorker>());

        await worker.StartAsync(stopping.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(default);

        scopes.Verify(factory => factory.CreateScope(), Times.Once);
        Assert.That(stopping.IsCancellationRequested, Is.True);
        Assert.That(capture.Entries, Is.Empty);
    }
}
