using Avalonia.Controls;
using Avalonia.Threading;
using FormID_Database_Manager.Avalonia.Services;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.ViewModels;

namespace FormID_Database_Manager.Avalonia;

/// <summary>
///     Main Avalonia desktop window hosting the FormID Database Manager workflow.
/// </summary>
public partial class MainWindow : Window, IDisposable
{
    private readonly UserWorkflow _userWorkflow;
    private bool _disposed;

    /// <summary>
    ///     Creates the production main window and composes its <see cref="UserWorkflow" /> through Core's public seam.
    /// </summary>
    public MainWindow()
    {
        var dispatcher = new AvaloniaThreadDispatcher(Dispatcher.UIThread);
        ViewModel = new MainWindowViewModel(dispatcher);

        InitializeComponent();
        DataContext = ViewModel;

        _userWorkflow = UserWorkflow.Create(
            ViewModel,
            dispatcher,
            new AvaloniaFileDialogService(StorageProvider));

        // Subscribe after _userWorkflow is assigned so a construction failure cannot dispose an uninitialized workflow.
        Closed += MainWindow_Closed;
    }

    /// <summary>
    ///     Creates a main window bound to pre-constructed workflow collaborators for deterministic headless UI tests.
    /// </summary>
    /// <param name="viewModel">The Core view model to bind to this window.</param>
    /// <param name="userWorkflow">The workflow instance owning user actions and lifecycle teardown.</param>
    internal MainWindow(MainWindowViewModel viewModel, UserWorkflow userWorkflow)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(userWorkflow);

        ViewModel = viewModel;
        _userWorkflow = userWorkflow;

        InitializeComponent();
        DataContext = ViewModel;

        Closed += MainWindow_Closed;
    }

    /// <summary>
    ///     Gets the Core view model projected by this window.
    /// </summary>
    public MainWindowViewModel ViewModel { get; }

    /// <summary>
    ///     Releases the owned <see cref="UserWorkflow" /> idempotently.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Closed -= MainWindow_Closed;
        _userWorkflow.Dispose();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        Dispose();
    }
}
