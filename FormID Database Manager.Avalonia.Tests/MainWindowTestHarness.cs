using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FormID_Database_Manager.Avalonia.Services;
using FormID_Database_Manager.Models;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.TestUtilities.Fakes;
using FormID_Database_Manager.ViewModels;
using Moq;
using Xunit;

namespace FormID_Database_Manager.Avalonia.Tests;

/// <summary>
///     Shared headless <see cref="MainWindow" /> test harness wired with deterministic in-memory Core collaborators
///     for workflow, binding, layout, and accessibility tests.
/// </summary>
internal sealed class MainWindowTestHarness : IDisposable
{
    private bool _disposed;

    public MainWindowTestHarness(
        InMemoryGameInstallationProbe? probe = null,
        ScriptedGameLoadOrders? loadOrders = null,
        RecordingProcessingRunExecutor? executor = null,
        Mock<IFileDialogService>? fileDialogService = null,
        IThreadDispatcher? dispatcher = null,
        string? defaultDatabaseRoot = null)
    {
        Dispatcher = dispatcher ?? new AvaloniaThreadDispatcher(global::Avalonia.Threading.Dispatcher.UIThread);
        Probe = probe ?? new InMemoryGameInstallationProbe();
        LoadOrders = loadOrders ?? ScriptedGameLoadOrders.Fixed();
        Executor = executor ?? new RecordingProcessingRunExecutor();
        FileDialogService = fileDialogService ?? CreateDefaultFileDialogService();
        PluginList = new PluginList(LoadOrders);
        ViewModel = new MainWindowViewModel(Dispatcher);
        UserWorkflow = new UserWorkflow(
            ViewModel,
            Dispatcher,
            FileDialogService.Object,
            new GameInstallations(Probe),
            PluginList,
            Executor,
            defaultDatabaseRoot ?? Path.Combine(Path.GetTempPath(), "FormIdDatabaseManager.HeadlessTests"));
        Window = new MainWindow(ViewModel, UserWorkflow);
    }

    public IThreadDispatcher Dispatcher { get; }

    public InMemoryGameInstallationProbe Probe { get; }

    public ScriptedGameLoadOrders LoadOrders { get; }

    public RecordingProcessingRunExecutor Executor { get; }

    public Mock<IFileDialogService> FileDialogService { get; }

    public PluginList PluginList { get; }

    public MainWindowViewModel ViewModel { get; }

    public UserWorkflow UserWorkflow { get; }

    public MainWindow Window { get; }

    /// <summary>
    ///     Shows the headless window at a deterministic normal size and flushes initial layout and bindings.
    /// </summary>
    /// <param name="width">The window width in DIPs.</param>
    /// <param name="height">The window height in DIPs.</param>
    public void Show(double width = 1100, double height = 760)
    {
        Window.WindowState = WindowState.Normal;
        Window.Width = width;
        Window.Height = height;
        Window.Show();
        FlushUi();
    }

    /// <summary>
    ///     Flushes queued Avalonia UI dispatcher work and updates layout on the window.
    /// </summary>
    public void FlushUi()
    {
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Window.UpdateLayout();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    ///     Pumps the headless UI dispatcher until <paramref name="condition" /> holds or <paramref name="timeout" /> expires.
    /// </summary>
    /// <param name="condition">The condition expected to become true once asynchronous UI work settles.</param>
    /// <param name="cancellationToken">Cancellation token for the enclosing test.</param>
    /// <param name="timeout">Maximum time to wait before failing the assertion.</param>
    public async Task WaitForAsync(
        Func<bool> condition,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));

        while (true)
        {
            FlushUi();
            if (condition())
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                Assert.True(condition(), "Timed out waiting for headless UI state to settle.");
                return;
            }

            await Task.Delay(5, cancellationToken);
        }
    }

    /// <summary>
    ///     Finds a required named control in <see cref="Window" />.
    /// </summary>
    /// <typeparam name="TControl">The expected control type.</typeparam>
    /// <param name="name">The XAML <c>x:Name</c> of the control.</param>
    /// <returns>The non-null control instance.</returns>
    public TControl GetRequiredControl<TControl>(string name)
        where TControl : Control
    {
        var control = Window.FindControl<TControl>(name);
        Assert.NotNull(control);
        return control;
    }

    /// <summary>
    ///     Invokes a <see cref="Button" /> through its Avalonia automation peer, executing its real click pipeline.
    /// </summary>
    /// <param name="button">The button to click.</param>
    public void ClickButton(Button button)
    {
        var peer = ControlAutomationPeer.CreatePeerForElement(button);
        var invokeProvider = Assert.IsAssignableFrom<IInvokeProvider>(peer);
        invokeProvider.Invoke();
        FlushUi();
    }

    /// <summary>
    ///     Toggles a <see cref="CheckBox" /> through its Avalonia automation peer, flipping <c>IsChecked</c> and firing
    ///     <see cref="Button.ClickEvent" /> identically to user activation.
    /// </summary>
    /// <param name="checkBox">The checkbox to toggle.</param>
    public void ClickCheckBox(CheckBox checkBox)
    {
        var peer = ControlAutomationPeer.CreatePeerForElement(checkBox);
        var toggleProvider = Assert.IsAssignableFrom<IToggleProvider>(peer);
        toggleProvider.Toggle();
        FlushUi();
    }

    /// <summary>
    ///     Finds the realized per-plugin <see cref="CheckBox" /> for <paramref name="pluginName" /> inside <c>PluginList</c>.
    /// </summary>
    /// <param name="pluginName">The exact plugin name projected on the <see cref="PluginListItem" />.</param>
    /// <returns>The realized checkbox bound to that plugin item.</returns>
    public CheckBox GetPluginCheckBox(string pluginName)
    {
        FlushUi();
        var pluginList = GetRequiredControl<ListBox>("PluginList");
        var checkBox = pluginList
            .GetVisualDescendants()
            .OfType<CheckBox>()
            .FirstOrDefault(candidate =>
                candidate.DataContext is PluginListItem item &&
                string.Equals(item.Name, pluginName, StringComparison.Ordinal));
        Assert.NotNull(checkBox);
        return checkBox;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (Window.IsVisible)
        {
            Window.Close();
        }

        Window.Dispose();
        FlushUi();
    }

    private static Mock<IFileDialogService> CreateDefaultFileDialogService()
    {
        var mock = new Mock<IFileDialogService>();
        mock.Setup(service => service.SelectGameDirectory()).ReturnsAsync(FileDialogResult.Cancelled());
        mock.Setup(service => service.SelectDatabaseFile()).ReturnsAsync(FileDialogResult.Cancelled());
        mock.Setup(service => service.SelectFormIdListFile()).ReturnsAsync(FileDialogResult.Cancelled());
        return mock;
    }
}
