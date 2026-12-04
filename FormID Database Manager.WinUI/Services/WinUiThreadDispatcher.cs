using FormID_Database_Manager.Services;
using Microsoft.UI.Dispatching;

namespace FormID_Database_Manager.WinUI.Services;

/// <summary>
///     Marshals core ViewModel updates through a WinUI window's <see cref="DispatcherQueue" />.
/// </summary>
public sealed class WinUiThreadDispatcher : IThreadDispatcher
{
    private readonly DispatcherQueue _dispatcherQueue;

    /// <summary>
    ///     Creates a dispatcher that targets the queue owned by the WinUI main window.
    /// </summary>
    /// <param name="dispatcherQueue">The dispatcher queue captured from the owning WinUI window.</param>
    public WinUiThreadDispatcher(DispatcherQueue dispatcherQueue)
    {
        _dispatcherQueue = dispatcherQueue ?? throw new ArgumentNullException(nameof(dispatcherQueue));
    }

    /// <inheritdoc />
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (!_dispatcherQueue.TryEnqueue(() => action()))
        {
            // Fire-and-forget work cannot report through a Task, so fail immediately on queue rejection.
            throw new InvalidOperationException("The WinUI dispatcher rejected queued work. The window may be closing.");
        }
    }

    /// <inheritdoc />
    public bool CheckAccess()
    {
        return _dispatcherQueue.HasThreadAccess;
    }
}
