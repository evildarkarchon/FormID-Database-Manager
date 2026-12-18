using Avalonia.Threading;
using FormID_Database_Manager.Avalonia.Services;
using Xunit;

namespace FormID_Database_Manager.Avalonia.Tests;

public sealed class AvaloniaThreadDispatcherTests
{
    [Fact]
    public void Constructor_NullDispatcher_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new AvaloniaThreadDispatcher(null!));

        Assert.Equal("dispatcher", exception.ParamName);
    }

    [Fact]
    public void Post_NullAction_ThrowsArgumentNullException()
    {
        var dispatcher = new AvaloniaThreadDispatcher(Dispatcher.UIThread);

        var exception = Assert.Throws<ArgumentNullException>(() => dispatcher.Post(null!));

        Assert.Equal("action", exception.ParamName);
    }

    [Fact]
    public void CheckAccess_OnUiThread_ReturnsTrue()
    {
        var dispatcher = new AvaloniaThreadDispatcher(Dispatcher.UIThread);

        Assert.True(dispatcher.CheckAccess());
    }

    [Fact]
    public async Task CheckAccess_OffUiThread_ReturnsFalse()
    {
        var dispatcher = new AvaloniaThreadDispatcher(Dispatcher.UIThread);

        var hasAccessOnWorkerThread = await Task.Run(
            () => dispatcher.CheckAccess(),
            TestContext.Current.CancellationToken);

        Assert.False(hasAccessOnWorkerThread);
    }

    [Fact]
    public async Task Post_FromBackgroundThread_ExecutesActionOnUiThread()
    {
        var dispatcher = new AvaloniaThreadDispatcher(Dispatcher.UIThread);
        var uiThreadId = Environment.CurrentManagedThreadId;
        var executed = new TaskCompletionSource<(bool HasAccess, int ThreadId)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        await Task.Run(() =>
        {
            Assert.False(dispatcher.CheckAccess());
            dispatcher.Post(() => executed.TrySetResult((dispatcher.CheckAccess(), Environment.CurrentManagedThreadId)));
        }, TestContext.Current.CancellationToken);

        Dispatcher.UIThread.RunJobs();
        var result = await executed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.True(result.HasAccess);
        Assert.Equal(uiThreadId, result.ThreadId);
    }
}
