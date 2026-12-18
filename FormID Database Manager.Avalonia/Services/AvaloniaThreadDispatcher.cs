using Avalonia.Threading;
using FormID_Database_Manager.Services;

namespace FormID_Database_Manager.Avalonia.Services;

/// <summary>
///     Marshals core ViewModel updates through Avalonia's UI <see cref="Dispatcher" />.
/// </summary>
public sealed class AvaloniaThreadDispatcher : IThreadDispatcher
{
    private readonly Dispatcher _dispatcher;

    /// <summary>
    ///     Creates a dispatcher backed by the supplied Avalonia UI <see cref="Dispatcher" />.
    /// </summary>
    /// <param name="dispatcher">The Avalonia dispatcher that owns UI-bound state.</param>
    public AvaloniaThreadDispatcher(Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
    }

    /// <inheritdoc />
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        // ADR-0017: Accept Avalonia's native post-shutdown silent-abort rather than subscribing to
        // Dispatcher.ShutdownStarted or throwing. MainWindow.Closed disposes UserWorkflow before desktop
        // lifetime invokes dispatcher shutdown, so any late post dropped after shutdown only targets the
        // closing window's dead ViewModel and avoids spurious teardown exceptions or static-event leaks.
        _dispatcher.Post(action);
    }

    /// <inheritdoc />
    public bool CheckAccess()
    {
        return _dispatcher.CheckAccess();
    }
}
