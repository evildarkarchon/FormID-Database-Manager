using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.TestUtilities.Fakes;
using FormID_Database_Manager.TestUtilities.Mocks;
using Moq;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Avalonia.Tests;

public sealed class MainWindowBindingAndResyncTests
{
    private const string SkyrimRootA = @"C:\Games\Skyrim Special Edition";
    private const string SkyrimRootB = @"D:\Games\Skyrim Special Edition";
    private const string SkyrimRootC = @"E:\Games\Skyrim Special Edition";

    [Fact]
    public void OneWayBindings_ProgrammaticProjections_UpdateControlsWithoutEchoingBackToWorkflow()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRootA, SkyrimRootB);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        var gameComboBox = harness.GetRequiredControl<ComboBox>("GameComboBox");
        var gameDirectoryTextBox = harness.GetRequiredControl<TextBox>("GameDirectoryTextBox");
        var directoryComboBox = harness.GetRequiredControl<ComboBox>("DirectoryComboBox");
        var databasePathTextBox = harness.GetRequiredControl<TextBox>("DatabasePathTextBox");
        var formIdListPathTextBox = harness.GetRequiredControl<TextBox>("FormIdListPathTextBox");
        var advancedModeCheckBox = harness.GetRequiredControl<CheckBox>("AdvancedModeCheckBox");

        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            SkyrimRootA,
            [SkyrimRootA, SkyrimRootB],
            AdvancedMode.On);
        harness.ViewModel.DatabasePath = @"C:\Databases\FormIDs.db";
        harness.ViewModel.FormIdListPath = @"C:\Lists\FormIDs.txt";
        harness.FlushUi();

        Assert.Equal(GameRelease.SkyrimSE, gameComboBox.SelectedItem);
        Assert.Equal(SkyrimRootA, gameDirectoryTextBox.Text);
        Assert.Equal(SkyrimRootA, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootA, directoryComboBox.SelectedItem);
        Assert.True(advancedModeCheckBox.IsChecked);
        Assert.Equal(@"C:\Databases\FormIDs.db", databasePathTextBox.Text);
        Assert.Equal(@"C:\Lists\FormIDs.txt", formIdListPathTextBox.Text);

        // Replacing DetectedDirectories clears the backing ObservableCollection transiently; it must not echo.
        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.Fallout4,
            @"C:\Games\Fallout 4",
            [@"C:\Games\Fallout 4"],
            AdvancedMode.Off);
        harness.FlushUi();

        Assert.Equal(GameRelease.Fallout4, gameComboBox.SelectedItem);
        Assert.Equal(@"C:\Games\Fallout 4", harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(@"C:\Games\Fallout 4", directoryComboBox.SelectedItem);
        Assert.False(advancedModeCheckBox.IsChecked);
        Assert.Empty(probe.InstalledDirectoryLookups);
        Assert.Empty(loadOrders.DiscoveredSources);
    }

    [Fact]
    public async Task GameComboBox_WhenSelectionDoesNotAdvanceProjectedGame_SnapsBackViaSetCurrentValueAndPreservesOneWayBinding()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRootA);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        // Make SkyrimSE authoritative in GameContext, then project Fallout4 onto the ViewModel so selecting
        // SkyrimSE in the ComboBox is a GameContext no-op that leaves ViewModel.SelectedGame at Fallout4.
        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.SelectedGame == GameRelease.SkyrimSE,
            TestContext.Current.CancellationToken);

        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.Fallout4,
            null,
            [],
            AdvancedMode.Off);
        harness.FlushUi();

        var gameComboBox = harness.GetRequiredControl<ComboBox>("GameComboBox");
        Assert.Equal(GameRelease.Fallout4, gameComboBox.SelectedItem);

        // SetCurrentValue matches how Avalonia ComboBox applies user selection without detaching Mode=OneWay.
        gameComboBox.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, GameRelease.SkyrimSE);
        harness.FlushUi();

        Assert.Equal(GameRelease.Fallout4, harness.ViewModel.SelectedGame);
        Assert.Equal(GameRelease.Fallout4, gameComboBox.SelectedItem);

        // Subsequent programmatic projection must still flow through the intact Mode=OneWay binding.
        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.Starfield,
            null,
            [],
            AdvancedMode.Off);
        harness.FlushUi();

        Assert.Equal(GameRelease.Starfield, gameComboBox.SelectedItem);
    }

    /// <summary>
    ///     Verifies that switching <c>DirectoryComboBox</c> from one detected directory to another updates Game
    ///     Context, <c>SelectedDetectedDirectory</c>, and the displayed Plugin List with exactly one load-order
    ///     discovery and zero spurious echo back to the workflow.
    /// </summary>
    [Fact]
    public async Task DirectoryComboBox_WhenUserSelectsAnotherDetectedDirectory_UpdatesContextAndPluginListOnceWithoutEcho()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRootA, SkyrimRootB);
        var loadOrders = ScriptedGameLoadOrders.Sequenced(
            ScriptedDiscovery.Completes("Alpha.esp"),
            ScriptedDiscovery.Completes("Beta.esp", "Gamma.esp"));

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => string.Equals(harness.ViewModel.GameDirectory, SkyrimRootA, StringComparison.Ordinal) &&
                  harness.ViewModel.FilteredPlugins.Count == 1,
            TestContext.Current.CancellationToken);

        var directoryComboBox = harness.GetRequiredControl<ComboBox>("DirectoryComboBox");
        var gameDirectoryTextBox = harness.GetRequiredControl<TextBox>("GameDirectoryTextBox");
        var pluginList = harness.GetRequiredControl<ListBox>("PluginList");
        var sourceA = PluginListSource.Create(GameRelease.SkyrimSE, SkyrimRootA);
        var sourceB = PluginListSource.Create(GameRelease.SkyrimSE, SkyrimRootB);

        Assert.Equal(SkyrimRootA, harness.ViewModel.GameDirectory);
        Assert.Equal(SkyrimRootA, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootA, directoryComboBox.SelectedItem);
        Assert.Equal(SkyrimRootA, gameDirectoryTextBox.Text);
        Assert.Equal(["Alpha.esp"], harness.ViewModel.FilteredPlugins.Select(static item => item.Name).ToArray());
        Assert.Equal([GameRelease.SkyrimSE], probe.InstalledDirectoryLookups);
        Assert.Empty(probe.ProbedPaths);
        Assert.Equal([sourceA], loadOrders.DiscoveredSources);

        var selectionChangedCount = 0;
        directoryComboBox.SelectionChanged += (_, _) => selectionChangedCount++;

        // SetCurrentValue matches how Avalonia ComboBox applies user selection without detaching Mode=OneWay.
        directoryComboBox.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, SkyrimRootB);
        await harness.WaitForAsync(
            () => string.Equals(harness.ViewModel.GameDirectory, SkyrimRootB, StringComparison.Ordinal) &&
                  harness.ViewModel.FilteredPlugins.Count == 2,
            TestContext.Current.CancellationToken);
        harness.FlushUi();

        Assert.Equal(SkyrimRootB, harness.ViewModel.GameDirectory);
        Assert.Equal(SkyrimRootB, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootB, directoryComboBox.SelectedItem);
        Assert.Equal(SkyrimRootB, gameDirectoryTextBox.Text);
        Assert.Equal(
            ["Beta.esp", "Gamma.esp"],
            harness.ViewModel.Plugins.Select(static item => item.Name).ToArray());
        Assert.Equal(
            ["Beta.esp", "Gamma.esp"],
            harness.ViewModel.FilteredPlugins.Select(static item => item.Name).ToArray());
        Assert.Equal(2, pluginList.ItemCount);
        Assert.False(harness.GetPluginCheckBox("Beta.esp").IsChecked);
        Assert.False(harness.GetPluginCheckBox("Gamma.esp").IsChecked);
        Assert.Equal(1, selectionChangedCount);
        Assert.Equal([GameRelease.SkyrimSE], probe.InstalledDirectoryLookups);
        Assert.Empty(probe.ProbedPaths);
        Assert.Equal([sourceA, sourceB], loadOrders.DiscoveredSources);
        Assert.Empty(harness.ViewModel.ErrorMessages);
    }

    [Fact]
    public async Task DirectoryComboBox_WhenSelectedDirectoryIsRefused_SnapsBackToProjectedDirectoryAndPreservesOneWayBinding()
    {
        const string invalidDirectory = "   ";
        var probe = new InMemoryGameInstallationProbe();
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.SelectedGame == GameRelease.SkyrimSE,
            TestContext.Current.CancellationToken);

        // Project a detected directory list that includes an invalid entry alongside the active directory.
        // SelectedDetectedDirectory transitions from null -> SkyrimRootA so the OneWay binding selects SkyrimRootA.
        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            SkyrimRootA,
            [SkyrimRootA, invalidDirectory],
            AdvancedMode.Off);
        harness.FlushUi();

        var directoryComboBox = harness.GetRequiredControl<ComboBox>("DirectoryComboBox");
        Assert.Equal(SkyrimRootA, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootA, directoryComboBox.SelectedItem);

        directoryComboBox.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, invalidDirectory);
        await harness.WaitForAsync(
            () => harness.ViewModel.ErrorMessages.Count > 0,
            TestContext.Current.CancellationToken);

        Assert.Equal(SkyrimRootA, harness.ViewModel.GameDirectory);
        Assert.Equal(SkyrimRootA, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootA, directoryComboBox.SelectedItem);

        // Verify SetCurrentValue kept the Mode=OneWay binding live for subsequent projections.
        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            SkyrimRootB,
            [SkyrimRootA, SkyrimRootB],
            AdvancedMode.Off);
        harness.FlushUi();

        Assert.Equal(SkyrimRootB, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootB, directoryComboBox.SelectedItem);
    }

    [Fact]
    public async Task DirectoryComboBox_WhenCustomBrowsedPathIsActiveAndPickIsRefused_SnapsBackToNullAndPreservesOneWayBinding()
    {
        const string customBrowsedRoot = @"E:\Modded\Skyrim Custom";
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRootA, SkyrimRootB);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.FileDialogService
            .Setup(service => service.SelectGameDirectory())
            .ReturnsAsync(FileDialogResult.Success(customBrowsedRoot));
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => string.Equals(harness.ViewModel.GameDirectory, SkyrimRootA, StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        // Browse to a custom path outside DetectedDirectories so DirectoryComboBox's projected selection is null.
        harness.ClickButton(harness.GetRequiredControl<Button>("BrowseDirectoryButton"));
        await harness.WaitForAsync(
            () => string.Equals(harness.ViewModel.GameDirectory, customBrowsedRoot, StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        var directoryComboBox = harness.GetRequiredControl<ComboBox>("DirectoryComboBox");
        Assert.Null(harness.ViewModel.SelectedDetectedDirectory);
        Assert.Null(directoryComboBox.SelectedItem);

        // Project an invalid option alongside the detected roots while GameDirectory remains the custom browsed path.
        const string invalidDirectory = "   ";
        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            customBrowsedRoot,
            [SkyrimRootA, invalidDirectory],
            AdvancedMode.Off);
        harness.FlushUi();

        directoryComboBox.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, invalidDirectory);
        await harness.WaitForAsync(
            () => harness.ViewModel.ErrorMessages.Count > 0,
            TestContext.Current.CancellationToken);

        Assert.Equal(customBrowsedRoot, harness.ViewModel.GameDirectory);
        Assert.Null(harness.ViewModel.SelectedDetectedDirectory);
        Assert.Null(directoryComboBox.SelectedItem);

        // Verify the Mode=OneWay binding still updates DirectoryComboBox when a detected directory is later projected.
        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            SkyrimRootA,
            [SkyrimRootA, SkyrimRootB],
            AdvancedMode.Off);
        harness.FlushUi();

        Assert.Equal(SkyrimRootA, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootA, directoryComboBox.SelectedItem);
    }

    [Fact]
    public async Task DirectoryComboBox_WhenCustomDataDirectoryIsActiveAndEquivalentRootPicked_SnapsBackToNull()
    {
        var customDataDirectory = Path.Combine(SkyrimRootB, "Data");
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRootA, SkyrimRootB);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.FileDialogService
            .Setup(service => service.SelectGameDirectory())
            .ReturnsAsync(FileDialogResult.Success(customDataDirectory));
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => string.Equals(harness.ViewModel.GameDirectory, SkyrimRootA, StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        // Browse directly to SkyrimRootB\Data: GameContext adopts it as a custom path not present in
        // DetectedDirectories, so DirectoryComboBox shows its placeholder (null).
        harness.ClickButton(harness.GetRequiredControl<Button>("BrowseDirectoryButton"));
        await harness.WaitForAsync(
            () => string.Equals(harness.ViewModel.GameDirectory, customDataDirectory, StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        var directoryComboBox = harness.GetRequiredControl<ComboBox>("DirectoryComboBox");
        Assert.Null(harness.ViewModel.SelectedDetectedDirectory);
        Assert.Null(directoryComboBox.SelectedItem);

        // Selecting SkyrimRootB resolves to the same PluginListSource as SkyrimRootB\Data, so GameContext keeps
        // ViewModel.GameDirectory at customDataDirectory (SelectedDetectedDirectory stays null) and DirectoryComboBox
        // snaps back to null.
        directoryComboBox.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, SkyrimRootB);
        harness.FlushUi();

        Assert.Equal(customDataDirectory, harness.ViewModel.GameDirectory);
        Assert.Null(harness.ViewModel.SelectedDetectedDirectory);
        Assert.Null(directoryComboBox.SelectedItem);
    }

    [Fact]
    public async Task DirectoryComboBox_WhenDetectedDirectoriesChangeWhileSelectionSurvives_KeepsSelectedItemSyncedWithoutEcho()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRootB);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        // Arm GameContext with SkyrimSE -> SkyrimRootB so any accidental DirectoryComboBox echo of SkyrimRootA or null
        // back to UserWorkflow would trigger a real GameContext transition and an extra load-order discovery.
        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => string.Equals(harness.ViewModel.GameDirectory, SkyrimRootB, StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        var expectedAuthoritativeSource = PluginListSource.Create(GameRelease.SkyrimSE, SkyrimRootB);
        Assert.Equal([GameRelease.SkyrimSE], probe.InstalledDirectoryLookups);
        Assert.Equal([expectedAuthoritativeSource], loadOrders.DiscoveredSources);

        var directoryComboBox = harness.GetRequiredControl<ComboBox>("DirectoryComboBox");

        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            SkyrimRootA,
            [SkyrimRootA, SkyrimRootB],
            AdvancedMode.Off);
        harness.FlushUi();

        Assert.Equal(SkyrimRootA, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootA, directoryComboBox.SelectedItem);

        // Repopulate DetectedDirectories (removing SkyrimRootB and inserting SkyrimRootC ahead of SkyrimRootA) while
        // the matched directory stays SkyrimRootA: the ItemsSource Reset must resync SelectedItem with zero echo.
        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            SkyrimRootA,
            [SkyrimRootC, SkyrimRootA],
            AdvancedMode.Off);
        harness.FlushUi();

        Assert.Equal([SkyrimRootC, SkyrimRootA], harness.ViewModel.DetectedDirectories);
        Assert.Equal(SkyrimRootA, harness.ViewModel.GameDirectory);
        Assert.Equal(SkyrimRootA, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootA, directoryComboBox.SelectedItem);
        Assert.Equal([GameRelease.SkyrimSE], probe.InstalledDirectoryLookups);
        Assert.Equal([expectedAuthoritativeSource], loadOrders.DiscoveredSources);

        // Repopulate again by removing the remaining sibling to confirm the Mode=OneWay binding stays live and silent.
        harness.ViewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            SkyrimRootA,
            [SkyrimRootA],
            AdvancedMode.Off);
        harness.FlushUi();

        Assert.Equal([SkyrimRootA], harness.ViewModel.DetectedDirectories);
        Assert.Equal(SkyrimRootA, harness.ViewModel.SelectedDetectedDirectory);
        Assert.Equal(SkyrimRootA, directoryComboBox.SelectedItem);
        Assert.Equal([GameRelease.SkyrimSE], probe.InstalledDirectoryLookups);
        Assert.Equal([expectedAuthoritativeSource], loadOrders.DiscoveredSources);
    }

    [Fact]
    public void AdvancedModeCheckBox_WhenToggleDoesNotChangeProjectedState_SnapsBackViaSetCurrentValueAndPreservesOneWayBinding()
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        // Set GameContext authoritative AdvancedMode to On, then project Off onto the ViewModel so clicking the
        // CheckBox (requesting On) is a no-op that leaves ViewModel.AdvancedMode false.
        harness.UserWorkflow.SetAdvancedMode(true);
        harness.ViewModel.ApplyGameContextProjection(null, null, [], AdvancedMode.Off);
        harness.FlushUi();

        var advancedModeCheckBox = harness.GetRequiredControl<CheckBox>("AdvancedModeCheckBox");
        Assert.False(advancedModeCheckBox.IsChecked);

        harness.ClickCheckBox(advancedModeCheckBox);

        Assert.False(harness.ViewModel.AdvancedMode);
        Assert.False(advancedModeCheckBox.IsChecked);

        // Verify SetCurrentValue preserved the Mode=OneWay binding.
        harness.ViewModel.ApplyGameContextProjection(null, null, [], AdvancedMode.On);
        harness.FlushUi();

        Assert.True(advancedModeCheckBox.IsChecked);
    }

    [Fact]
    public async Task PluginCheckBox_WhenMembershipVersionIsStale_SnapsBackViaSetCurrentValueAndPreservesOneWayBinding()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRootA);
        var loadOrders = ScriptedGameLoadOrders.Sequenced(
            ScriptedDiscovery.Completes("Alpha.esp"),
            ScriptedDiscovery.Completes("Alpha.esp", "Beta.esp"));
        var dispatcher = new RecordingThreadDispatcher(hasAccess: true);

        using var harness = new MainWindowTestHarness(
            probe: probe,
            loadOrders: loadOrders,
            dispatcher: dispatcher);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        dispatcher.Drain();
        harness.FlushUi();

        var staleItem = Assert.Single(harness.ViewModel.Plugins);
        var staleCheckBox = harness.GetPluginCheckBox("Alpha.esp");
        var initialVersion = staleItem.MembershipVersion;
        Assert.False(staleCheckBox.IsChecked);

        // Queue the newer membership projection on RecordingThreadDispatcher without applying it yet,
        // deterministically recreating the race where the UI still holds the older MembershipVersion.
        dispatcher.HasAccess = false;
        var source = PluginListSource.Create(GameRelease.SkyrimSE, SkyrimRootA);
        await harness.PluginList.RefreshAsync(source, TestContext.Current.CancellationToken);
        Assert.NotNull(harness.PluginList.Current.Confirmed);
        Assert.True(harness.PluginList.Current.Confirmed.MembershipVersion > initialVersion);
        Assert.True(dispatcher.PendingCount > 0);
        Assert.Equal(initialVersion, staleItem.MembershipVersion);

        dispatcher.HasAccess = true;

        // Click the stale CheckBox while the newer projection is still queued.
        harness.ClickCheckBox(staleCheckBox);

        // PluginList rejects the stale MembershipVersion; MainWindow snaps the CheckBox back via SetCurrentValue.
        Assert.False(staleItem.IsSelected);
        Assert.False(staleCheckBox.IsChecked);

        // Prove SetCurrentValue did not sever the Mode=OneWay binding on the CheckBox.
        staleItem.IsSelected = true;
        harness.FlushUi();
        Assert.True(staleCheckBox.IsChecked);

        // Drain the queued version-2 projection and confirm the updated membership lands cleanly.
        dispatcher.Drain();
        harness.FlushUi();
        Assert.Equal(2, harness.ViewModel.Plugins.Count);
    }

    [Fact]
    public async Task PluginCheckBox_WhenClickedOnUiThread_TransitionsOnceWithoutIntermediateSnapBack()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRootA);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp", "Beta.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.Plugins.Count == 2,
            TestContext.Current.CancellationToken);

        var betaItem = harness.ViewModel.Plugins[1];
        var betaCheckBox = harness.GetPluginCheckBox("Beta.esp");
        var peer = ControlAutomationPeer.CreatePeerForElement(betaCheckBox);
        var toggleProvider = Assert.IsAssignableFrom<IToggleProvider>(peer);
        Assert.False(betaItem.IsSelected);
        Assert.False(betaCheckBox.IsChecked);

        var observedStates = new List<bool?>();
        betaCheckBox.PropertyChanged += (_, args) =>
        {
            if (args.Property == ToggleButton.IsCheckedProperty)
            {
                observedStates.Add((bool?)args.NewValue);
            }
        };

        // Toggle false -> true and verify immediate inline projection BEFORE flushing the Avalonia dispatcher queue.
        toggleProvider.Toggle();

        Assert.Equal([true], observedStates);
        Assert.True(betaCheckBox.IsChecked);
        Assert.True(betaItem.IsSelected);

        harness.FlushUi();
        Assert.Equal([true], observedStates);
        Assert.True(betaCheckBox.IsChecked);
        Assert.True(betaItem.IsSelected);

        // Toggle true -> false and verify the same single transition with zero snap-back before FlushUi().
        observedStates.Clear();
        toggleProvider.Toggle();

        Assert.Equal([false], observedStates);
        Assert.False(betaCheckBox.IsChecked);
        Assert.False(betaItem.IsSelected);

        harness.FlushUi();
        Assert.Equal([false], observedStates);
        Assert.False(betaCheckBox.IsChecked);
        Assert.False(betaItem.IsSelected);
    }

    [Fact]
    public async Task TwoWayBindings_PluginFilterUpdateModeAndDryRun_UpdateViewModelAndUiLive()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRootA);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp", "Beta.esp", "Gamma.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.Plugins.Count == 3,
            TestContext.Current.CancellationToken);

        var filterTextBox = harness.GetRequiredControl<TextBox>("PluginFilterTextBox");
        var updateModeCheckBox = harness.GetRequiredControl<CheckBox>("UpdateModeCheckBox");
        var dryRunCheckBox = harness.GetRequiredControl<CheckBox>("DryRunCheckBox");

        // PluginFilter TwoWay: UI -> ViewModel -> FilteredPlugins, and ViewModel -> UI.
        filterTextBox.Text = "Bet";
        harness.FlushUi();
        Assert.Equal("Bet", harness.ViewModel.PluginFilter);
        Assert.Equal(["Beta.esp"], harness.ViewModel.FilteredPlugins.Select(static item => item.Name).ToArray());

        harness.ViewModel.PluginFilter = "Gam";
        harness.FlushUi();
        Assert.Equal("Gam", filterTextBox.Text);
        Assert.Equal(["Gamma.esp"], harness.ViewModel.FilteredPlugins.Select(static item => item.Name).ToArray());

        // UpdateMode TwoWay: UI click -> ViewModel, and ViewModel -> UI.
        Assert.False(harness.ViewModel.UpdateMode);
        harness.ClickCheckBox(updateModeCheckBox);
        Assert.True(harness.ViewModel.UpdateMode);
        Assert.True(updateModeCheckBox.IsChecked);

        harness.ViewModel.UpdateMode = false;
        harness.FlushUi();
        Assert.False(updateModeCheckBox.IsChecked);

        // DryRun TwoWay: UI click -> ViewModel, and ViewModel -> UI.
        Assert.False(harness.ViewModel.DryRun);
        harness.ClickCheckBox(dryRunCheckBox);
        Assert.True(harness.ViewModel.DryRun);
        Assert.True(dryRunCheckBox.IsChecked);

        harness.ViewModel.DryRun = false;
        harness.FlushUi();
        Assert.False(dryRunCheckBox.IsChecked);
    }
}
