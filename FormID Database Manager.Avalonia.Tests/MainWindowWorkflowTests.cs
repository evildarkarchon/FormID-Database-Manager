using Avalonia.Controls;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.TestUtilities.Builders;
using FormID_Database_Manager.TestUtilities.Fakes;
using FormID_Database_Manager.TestUtilities.Mocks;
using FormID_Database_Manager.ViewModels;
using Moq;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Avalonia.Tests;

public sealed class MainWindowWorkflowTests
{
    private const string SkyrimRoot = @"C:\Games\Skyrim Special Edition";

    [Fact]
    public void InternalConstructor_NullArguments_ThrowsArgumentNullException()
    {
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        var fileDialog = new Mock<IFileDialogService>();
        using var pluginList = new PluginList(ScriptedGameLoadOrders.Fixed());
        using var workflow = new UserWorkflow(
            viewModel,
            dispatcher,
            fileDialog.Object,
            new GameInstallations(new InMemoryGameInstallationProbe()),
            pluginList,
            new RecordingProcessingRunExecutor(),
            defaultDatabaseRoot: null);

        var nullViewModelException = Assert.Throws<ArgumentNullException>(() => new MainWindow(null!, workflow));
        var nullWorkflowException = Assert.Throws<ArgumentNullException>(() => new MainWindow(viewModel, null!));

        Assert.Equal("viewModel", nullViewModelException.ParamName);
        Assert.Equal("userWorkflow", nullWorkflowException.ParamName);
    }

    [Fact]
    public async Task BrowseDirectoryButton_WhenValidGameDirectorySelected_DetectsGameAndLoadsPluginList()
    {
        var layout = new GameDetectionBuilder()
            .WithGameRoot(SkyrimRoot)
            .AddRootFile("SkyrimSE.exe")
            .AddPlugin("Skyrim.esm")
            .AddPlugin("Update.esm")
            .AddPlugin("CustomMod.esp")
            .Build();
        var probe = new InMemoryGameInstallationProbe().WithLayout(layout);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Skyrim.esm", "Update.esm", "CustomMod.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.FileDialogService
            .Setup(service => service.SelectGameDirectory())
            .ReturnsAsync(FileDialogResult.Success(SkyrimRoot));
        harness.Show();

        var browseButton = harness.GetRequiredControl<Button>("BrowseDirectoryButton");
        var gameComboBox = harness.GetRequiredControl<ComboBox>("GameComboBox");
        var directoryTextBox = harness.GetRequiredControl<TextBox>("GameDirectoryTextBox");

        harness.ClickButton(browseButton);

        await harness.WaitForAsync(
            () => harness.ViewModel.Plugins.Count == 1,
            TestContext.Current.CancellationToken);

        Assert.Equal(GameRelease.SkyrimSE, harness.ViewModel.SelectedGame);
        Assert.Equal(GameRelease.SkyrimSE, gameComboBox.SelectedItem);
        Assert.Equal(SkyrimRoot, harness.ViewModel.GameDirectory);
        Assert.Equal(SkyrimRoot, directoryTextBox.Text);
        var onlyPlugin = Assert.Single(harness.ViewModel.Plugins);
        Assert.Equal("CustomMod.esp", onlyPlugin.Name);
        var pluginCheckBox = harness.GetPluginCheckBox("CustomMod.esp");
        Assert.False(pluginCheckBox.IsChecked);
    }

    [Fact]
    public async Task SelectDatabaseButton_WhenDatabaseSelected_UpdatesDatabasePathTextBox()
    {
        const string databasePath = @"C:\Databases\SkyrimFormIDs.db";
        using var harness = new MainWindowTestHarness();
        harness.FileDialogService
            .Setup(service => service.SelectDatabaseFile())
            .ReturnsAsync(FileDialogResult.Success(databasePath));
        harness.Show();

        var selectDatabaseButton = harness.GetRequiredControl<Button>("SelectDatabaseButton");
        var databaseTextBox = harness.GetRequiredControl<TextBox>("DatabasePathTextBox");

        harness.ClickButton(selectDatabaseButton);

        await harness.WaitForAsync(
            () => string.Equals(databaseTextBox.Text, databasePath, StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        Assert.Equal(databasePath, harness.ViewModel.DatabasePath);
        Assert.Equal(databasePath, databaseTextBox.Text);
    }

    [Fact]
    public async Task SelectListFileButton_WhenFormIdListSelected_UpdatesFormIdListPathTextBox()
    {
        const string listFilePath = @"C:\Lists\SkyrimFormIDs.txt";
        using var harness = new MainWindowTestHarness();
        harness.FileDialogService
            .Setup(service => service.SelectFormIdListFile())
            .ReturnsAsync(FileDialogResult.Success(listFilePath));
        harness.Show();

        var selectListButton = harness.GetRequiredControl<Button>("SelectListFileButton");
        var listTextBox = harness.GetRequiredControl<TextBox>("FormIdListPathTextBox");

        harness.ClickButton(selectListButton);

        await harness.WaitForAsync(
            () => string.Equals(listTextBox.Text, listFilePath, StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        Assert.Equal(listFilePath, harness.ViewModel.FormIdListPath);
        Assert.Equal(listFilePath, listTextBox.Text);
    }

    [Fact]
    public async Task SelectAllAndSelectNoneButtons_WhenFiltered_UpdateAllPluginsIncludingFilteredOutItems()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp", "Beta.esp", "Gamma.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.Plugins.Count == 3,
            TestContext.Current.CancellationToken);

        var filterTextBox = harness.GetRequiredControl<TextBox>("PluginFilterTextBox");
        var selectAllButton = harness.GetRequiredControl<Button>("SelectAllButton");
        var selectNoneButton = harness.GetRequiredControl<Button>("SelectNoneButton");

        filterTextBox.Text = "Alpha";
        harness.FlushUi();
        Assert.Single(harness.ViewModel.FilteredPlugins);

        harness.ClickButton(selectAllButton);

        Assert.All(harness.ViewModel.Plugins, plugin => Assert.True(plugin.IsSelected));
        Assert.True(harness.GetPluginCheckBox("Alpha.esp").IsChecked);

        harness.ClickButton(selectNoneButton);

        Assert.All(harness.ViewModel.Plugins, plugin => Assert.False(plugin.IsSelected));
        Assert.False(harness.GetPluginCheckBox("Alpha.esp").IsChecked);
    }

    [Fact]
    public async Task AdvancedModeCheckBox_Click_TogglesBaseGamePluginsInPluginList()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Skyrim.esm", "Update.esm", "UserPlugin.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.Plugins.Count == 1,
            TestContext.Current.CancellationToken);

        var advancedModeCheckBox = harness.GetRequiredControl<CheckBox>("AdvancedModeCheckBox");
        Assert.False(advancedModeCheckBox.IsChecked);

        harness.ClickCheckBox(advancedModeCheckBox);

        Assert.True(harness.ViewModel.AdvancedMode);
        Assert.True(advancedModeCheckBox.IsChecked);
        Assert.Equal(
            ["Skyrim.esm", "Update.esm", "UserPlugin.esp"],
            harness.ViewModel.Plugins.Select(static plugin => plugin.Name).ToArray());

        harness.ClickCheckBox(advancedModeCheckBox);

        Assert.False(harness.ViewModel.AdvancedMode);
        Assert.False(advancedModeCheckBox.IsChecked);
        Assert.Equal(
            ["UserPlugin.esp"],
            harness.ViewModel.Plugins.Select(static plugin => plugin.Name).ToArray());
    }

    [Fact]
    public async Task PluginCheckBox_Click_TogglesSinglePluginSelection()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp", "Beta.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.Plugins.Count == 2,
            TestContext.Current.CancellationToken);

        var betaCheckBox = harness.GetPluginCheckBox("Beta.esp");
        Assert.False(betaCheckBox.IsChecked);

        harness.ClickCheckBox(betaCheckBox);

        Assert.False(harness.ViewModel.Plugins[0].IsSelected);
        Assert.True(harness.ViewModel.Plugins[1].IsSelected);
        Assert.True(betaCheckBox.IsChecked);

        harness.ClickCheckBox(betaCheckBox);

        Assert.False(harness.ViewModel.Plugins[1].IsSelected);
        Assert.False(betaCheckBox.IsChecked);
    }

    [Fact]
    public async Task ProcessFormIdsButton_ClickWhileIdleThenActive_StartsRunUpdatesCaptionAndCancels()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp");
        var runGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new RecordingProcessingRunExecutor { Gate = runGate.Task };

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders, executor: executor);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.Plugins.Count == 1,
            TestContext.Current.CancellationToken);

        harness.ClickCheckBox(harness.GetPluginCheckBox("Alpha.esp"));

        var processButton = harness.GetRequiredControl<Button>("ProcessFormIdsButton");
        Assert.Equal("Process FormIDs", processButton.Content);

        // First press starts the gated Processing Run.
        harness.ClickButton(processButton);

        await harness.WaitForAsync(
            () => executor.Requests.Count == 1 &&
                  string.Equals(processButton.Content as string, "Cancel Processing", StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        Assert.Single(executor.ReceivedTokens);
        Assert.False(executor.ReceivedTokens[0].IsCancellationRequested);
        Assert.Equal("Cancel Processing", harness.ViewModel.ProcessButtonText);
        Assert.Equal("Cancel Processing", processButton.Content);

        // Second press cancels the active run's token.
        harness.ClickButton(processButton);

        Assert.True(executor.ReceivedTokens[0].IsCancellationRequested);

        runGate.TrySetResult();

        await harness.WaitForAsync(
            () => string.Equals(processButton.Content as string, "Process FormIDs", StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        Assert.Equal("Process FormIDs", harness.ViewModel.ProcessButtonText);
        Assert.Equal("Process FormIDs", processButton.Content);
    }

    [Fact]
    public async Task HandlerFailure_WhenWorkflowThrowsUnexpectedException_RoutesToReportUnexpectedError()
    {
        using var harness = new MainWindowTestHarness();
        harness.FileDialogService
            .Setup(service => service.SelectDatabaseFile())
            .ThrowsAsync(new InvalidOperationException("Simulated database picker crash."));
        harness.Show();

        var selectDatabaseButton = harness.GetRequiredControl<Button>("SelectDatabaseButton");

        harness.ClickButton(selectDatabaseButton);

        await harness.WaitForAsync(
            () => harness.ViewModel.ErrorMessages.Count > 0,
            TestContext.Current.CancellationToken);

        var errorMessage = Assert.Single(harness.ViewModel.ErrorMessages);
        Assert.Equal("Unexpected error: Simulated database picker crash.", errorMessage);
    }

    [Fact]
    public async Task SyncHandlerFailure_WhenPluginListThrowsUnexpectedException_RoutesToReportUnexpectedError()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.Plugins.Count == 1,
            TestContext.Current.CancellationToken);

        // Dispose PluginList directly so the workflow itself remains live while SelectAllPlugins throws.
        harness.PluginList.Dispose();

        harness.ClickButton(harness.GetRequiredControl<Button>("SelectAllButton"));

        var errorMessage = Assert.Single(harness.ViewModel.ErrorMessages);
        Assert.StartsWith("Unexpected error: ", errorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WindowClose_WithActiveRun_DisposesUserWorkflowCancelsRunAndAllowsIdempotentDispose()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp");
        var runGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new RecordingProcessingRunExecutor { Gate = runGate.Task };

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders, executor: executor);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.Plugins.Count == 1,
            TestContext.Current.CancellationToken);

        harness.ClickCheckBox(harness.GetPluginCheckBox("Alpha.esp"));
        harness.ClickButton(harness.GetRequiredControl<Button>("ProcessFormIdsButton"));

        await harness.WaitForAsync(
            () => executor.ReceivedTokens.Count == 1,
            TestContext.Current.CancellationToken);
        Assert.False(executor.ReceivedTokens[0].IsCancellationRequested);

        harness.Window.Close();
        harness.FlushUi();

        // Closing the window disposes the workflow, cancelling the active run and retiring the workflow.
        Assert.True(executor.ReceivedTokens[0].IsCancellationRequested);
        Assert.Throws<ObjectDisposedException>(() => harness.UserWorkflow.SelectAllPlugins());

        // Subsequent explicit Dispose calls must be idempotent.
        harness.Window.Dispose();
        harness.Window.Dispose();

        runGate.TrySetResult();
    }
}
