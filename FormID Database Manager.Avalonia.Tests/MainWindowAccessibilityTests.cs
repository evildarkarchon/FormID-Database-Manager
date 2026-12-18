using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FormID_Database_Manager.Avalonia.Controls;
using FormID_Database_Manager.Models;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.TestUtilities.Fakes;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Avalonia.Tests;

public sealed class MainWindowAccessibilityTests
{
    private const string SkyrimRoot = @"C:\Games\Skyrim Special Edition";

    [Theory]
    [InlineData("GameComboBox")]
    [InlineData("GameDirectoryTextBox")]
    [InlineData("DirectoryComboBox")]
    [InlineData("BrowseDirectoryButton")]
    [InlineData("DatabasePathTextBox")]
    [InlineData("SelectDatabaseButton")]
    [InlineData("FormIdListPathTextBox")]
    [InlineData("SelectListFileButton")]
    [InlineData("PluginFilterTextBox")]
    [InlineData("PluginList")]
    [InlineData("SelectAllButton")]
    [InlineData("SelectNoneButton")]
    [InlineData("UpdateModeCheckBox")]
    [InlineData("DryRunCheckBox")]
    [InlineData("AdvancedModeCheckBox")]
    [InlineData("ProcessFormIdsButton")]
    [InlineData("ProgressStatusTextBlock")]
    [InlineData("ProcessingProgressBar")]
    [InlineData("ErrorMessagesInfoBar")]
    [InlineData("WarningMessagesInfoBar")]
    [InlineData("InformationMessagesInfoBar")]
    public void Control_AutomationId_MatchesExpectedValueOnControlAndPeer(string controlName)
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var control = harness.GetRequiredControl<Control>(controlName);
        var peer = ControlAutomationPeer.CreatePeerForElement(control);

        Assert.Equal(controlName, AutomationProperties.GetAutomationId(control));
        Assert.Equal(controlName, peer.GetAutomationId());
    }

    [Theory]
    [InlineData("DirectoryComboBox", "Detected installed directory")]
    [InlineData("PluginList", "Plugin selection list")]
    [InlineData("ProcessingProgressBar", "Processing progress")]
    [InlineData("ErrorMessagesInfoBar", "Error messages")]
    [InlineData("WarningMessagesInfoBar", "Warning messages")]
    [InlineData("InformationMessagesInfoBar", "Information messages")]
    public void NamedControls_AutomationName_MatchesExpectedValueOnControlAndPeer(
        string controlName,
        string expectedName)
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var control = harness.GetRequiredControl<Control>(controlName);
        var peer = ControlAutomationPeer.CreatePeerForElement(control);

        Assert.Equal(expectedName, AutomationProperties.GetName(control));
        Assert.Equal(expectedName, peer.GetName());
    }

    [Fact]
    public void ProgressStatusTextBlock_AutomationNameAndLivePeer_ExposeAccessibleNameAndLiveStatusText()
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var progressStatus = harness.GetRequiredControl<TextBlock>("ProgressStatusTextBlock");
        var peer = ControlAutomationPeer.CreatePeerForElement(progressStatus);

        Assert.Equal("Processing status", AutomationProperties.GetName(progressStatus));

        // TextBlockAutomationPeer reports live TextBlock.Text as its peer Name so screen readers announce updates.
        harness.ViewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Scanning plugins...", 25));
        harness.FlushUi();

        Assert.Equal("Scanning plugins...", peer.GetName());
    }

    [Theory]
    [InlineData("GameComboBox", "GameLabel", "Game")]
    [InlineData("GameDirectoryTextBox", "GameDirectoryLabel", "Game Directory")]
    [InlineData("DatabasePathTextBox", "DatabasePathLabel", "Database File")]
    [InlineData("FormIdListPathTextBox", "FormIdListPathLabel", "FormID List File")]
    [InlineData("PluginFilterTextBox", "PluginFilterLabel", "Filter Plugins")]
    public void LabeledControls_LabeledByBinding_ResolvesLabelElementAndAutomationPeer(
        string controlName,
        string labelName,
        string expectedLabelText)
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var control = harness.GetRequiredControl<Control>(controlName);
        var label = harness.GetRequiredControl<TextBlock>(labelName);
        var controlPeer = ControlAutomationPeer.CreatePeerForElement(control);
        var labelPeer = ControlAutomationPeer.CreatePeerForElement(label);

        Assert.Equal(expectedLabelText, label.Text);
        Assert.Same(label, AutomationProperties.GetLabeledBy(control));
        Assert.Same(labelPeer, controlPeer.GetLabeledBy());
    }

    [Theory]
    [InlineData("GameComboBox", "Select the Bethesda game release used for plugin parsing.")]
    [InlineData("GameDirectoryTextBox", "Selected game installation or data directory.")]
    [InlineData("DirectoryComboBox", "Choose from installed directories detected for the selected game.")]
    [InlineData("BrowseDirectoryButton", "Open a folder picker for a game installation or data directory.")]
    [InlineData("DatabasePathTextBox", "SQLite database file to create or update.")]
    [InlineData("SelectDatabaseButton", "Choose the SQLite database file.")]
    [InlineData("FormIdListPathTextBox", "Optional pipe-delimited FormID text file to import instead of scanning selected plugins.")]
    [InlineData("SelectListFileButton", "Choose an optional FormID text file.")]
    [InlineData("PluginFilterTextBox", "Filter the plugin list by plugin name.")]
    [InlineData("PluginList", "Use the arrow keys to move through plugins and Space to toggle a plugin checkbox.")]
    [InlineData("SelectAllButton", "Select every plugin, including plugins hidden by the filter.")]
    [InlineData("SelectNoneButton", "Clear every plugin selection, including plugins hidden by the filter.")]
    [InlineData("UpdateModeCheckBox", "Replace existing database entries for matching FormIDs.")]
    [InlineData("DryRunCheckBox", "Report what processing would do without opening or writing the database.")]
    [InlineData("AdvancedModeCheckBox", "Include base game and DLC plugins in the plugin list.")]
    [InlineData("ProcessingProgressBar", "Shows current processing progress from zero to one hundred percent.")]
    public void Controls_HelpText_MatchesExpectedValueOnControlAndPeer(
        string controlName,
        string expectedHelpText)
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var control = harness.GetRequiredControl<Control>(controlName);
        var peer = ControlAutomationPeer.CreatePeerForElement(control);

        Assert.Equal(expectedHelpText, AutomationProperties.GetHelpText(control));
        Assert.Equal(expectedHelpText, peer.GetHelpText());
    }

    [Theory]
    [InlineData("ErrorMessagesInfoBar", AutomationLiveSetting.Assertive)]
    [InlineData("WarningMessagesInfoBar", AutomationLiveSetting.Polite)]
    [InlineData("InformationMessagesInfoBar", AutomationLiveSetting.Polite)]
    [InlineData("ProgressStatusTextBlock", AutomationLiveSetting.Polite)]
    public void LiveRegionControls_LiveSetting_MatchesExpectedPoliteness(
        string controlName,
        AutomationLiveSetting expectedLiveSetting)
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var control = harness.GetRequiredControl<Control>(controlName);
        var peer = ControlAutomationPeer.CreatePeerForElement(control);

        Assert.Equal(expectedLiveSetting, AutomationProperties.GetLiveSetting(control));
        Assert.Equal(expectedLiveSetting, peer.GetLiveSetting());
    }

    [Theory]
    [InlineData("SelectAllButton", "Select every plugin, including plugins hidden by the filter.")]
    [InlineData("SelectNoneButton", "Clear every plugin selection, including plugins hidden by the filter.")]
    public void BulkSelectionButtons_TooltipAndHelpText_ExplainFilteredOutPluginsAreIncluded(
        string buttonName,
        string expectedDescription)
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var button = harness.GetRequiredControl<Button>(buttonName);
        var peer = ControlAutomationPeer.CreatePeerForElement(button);

        Assert.Equal(expectedDescription, ToolTip.GetTip(button));
        Assert.Equal(expectedDescription, AutomationProperties.GetHelpText(button));
        Assert.Equal(expectedDescription, peer.GetHelpText());
    }

    [Fact]
    public async Task PluginCheckBoxes_AutomationName_MatchesEachPluginName()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp", "Beta.esl");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.FilteredPlugins.Count == 2,
            TestContext.Current.CancellationToken);

        foreach (var pluginName in new[] { "Alpha.esp", "Beta.esl" })
        {
            var checkBox = harness.GetPluginCheckBox(pluginName);
            var peer = ControlAutomationPeer.CreatePeerForElement(checkBox);

            Assert.Equal(pluginName, AutomationProperties.GetName(checkBox));
            Assert.Equal(pluginName, peer.GetName());
            Assert.False(checkBox.IsTabStop);
        }
    }

    [Fact]
    public void MessageBanners_CloseButtonAutomationName_IncludesBannerTitleAndFallsBackWhenBlank()
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        harness.ViewModel.AddMessage(MessageList.Error, "Error detail");
        harness.ViewModel.AddMessage(MessageList.Warning, "Warning detail");
        harness.ViewModel.AddMessage(MessageList.Information, "Info detail");
        harness.FlushUi();

        var expectedNames = new (string BannerName, string ExpectedCloseName)[]
        {
            ("ErrorMessagesInfoBar", "Close Errors"),
            ("WarningMessagesInfoBar", "Close Warnings"),
            ("InformationMessagesInfoBar", "Close Information")
        };

        foreach (var (bannerName, expectedCloseName) in expectedNames)
        {
            var banner = harness.GetRequiredControl<MessageBanner>(bannerName);
            var closeButton = banner.FindControl<Button>("CloseButton");
            Assert.NotNull(closeButton);

            var peer = ControlAutomationPeer.CreatePeerForElement(closeButton);
            Assert.Equal(expectedCloseName, AutomationProperties.GetName(closeButton));
            Assert.Equal(expectedCloseName, peer.GetName());
        }

        // Verify blank/whitespace titles fall back to "Close" and update dynamically when Title changes.
        var standaloneBanner = new MessageBanner
        {
            Title = "   ",
            IsOpen = true,
            ItemsSource = new[] { "Message" }
        };
        var window = new Window { Width = 400, Height = 200, Content = standaloneBanner };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var closeButton = standaloneBanner.FindControl<Button>("CloseButton");
            Assert.NotNull(closeButton);
            var peer = ControlAutomationPeer.CreatePeerForElement(closeButton);

            Assert.Equal("Close", AutomationProperties.GetName(closeButton));
            Assert.Equal("Close", peer.GetName());

            standaloneBanner.Title = "Custom Notice";
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Close Custom Notice", AutomationProperties.GetName(closeButton));
            Assert.Equal("Close Custom Notice", peer.GetName());
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }

            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void MainWindow_InteractiveControls_PreserveExactTabIndexOrderZeroThroughFifteen()
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        string[] expectedTabOrder =
        [
            "GameComboBox",
            "GameDirectoryTextBox",
            "DirectoryComboBox",
            "BrowseDirectoryButton",
            "DatabasePathTextBox",
            "SelectDatabaseButton",
            "FormIdListPathTextBox",
            "SelectListFileButton",
            "PluginFilterTextBox",
            "PluginList",
            "SelectAllButton",
            "SelectNoneButton",
            "UpdateModeCheckBox",
            "DryRunCheckBox",
            "AdvancedModeCheckBox",
            "ProcessFormIdsButton"
        ];

        for (var expectedIndex = 0; expectedIndex < expectedTabOrder.Length; expectedIndex++)
        {
            var control = harness.GetRequiredControl<Control>(expectedTabOrder[expectedIndex]);
            Assert.Equal(expectedIndex, control.TabIndex);
            Assert.True(control.IsTabStop, $"Expected {expectedTabOrder[expectedIndex]} to be a tab stop.");
        }
    }

    [Theory]
    [InlineData("BrowseDirectoryButton", "_Browse...", "B")]
    [InlineData("SelectDatabaseButton", "Select _Database", "D")]
    [InlineData("SelectListFileButton", "Select _List File", "L")]
    [InlineData("SelectAllButton", "Select _All", "A")]
    [InlineData("SelectNoneButton", "Select _None", "N")]
    public void StaticCommandButtons_DeclareExpectedUnderscoreMnemonics(
        string buttonName,
        string expectedContent,
        string expectedAccessKey)
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var button = harness.GetRequiredControl<Button>(buttonName);
        Assert.Equal(expectedContent, button.Content);

        var accessText = Assert.Single(button.GetVisualDescendants().OfType<AccessText>());
        Assert.Equal(expectedAccessKey, accessText.AccessKey);
    }

    [Fact]
    public void ProcessFormIdsButton_DeclaresAltPHotKeyAndAccessKey()
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var processButton = harness.GetRequiredControl<Button>("ProcessFormIdsButton");
        var peer = ControlAutomationPeer.CreatePeerForElement(processButton);

        Assert.Equal(new KeyGesture(Key.P, KeyModifiers.Alt), processButton.HotKey);
        Assert.Equal("Alt+P", AutomationProperties.GetAccessKey(processButton));
        Assert.Equal("Alt+P", peer.GetAccessKey());
    }

    [Fact]
    public async Task PluginList_TabAndSpaceKeyboardInput_UsesSingleTabStopDelegatesFocusAndTogglesCheckBox()
    {
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed("Alpha.esp", "Beta.esp", "Gamma.esp");

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show();

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.FilteredPlugins.Count == 3,
            TestContext.Current.CancellationToken);

        var filterTextBox = harness.GetRequiredControl<TextBox>("PluginFilterTextBox");
        var pluginList = harness.GetRequiredControl<ListBox>("PluginList");
        var selectAllButton = harness.GetRequiredControl<Button>("SelectAllButton");
        var focusManager = TopLevel.GetTopLevel(harness.Window)?.FocusManager;
        Assert.NotNull(focusManager);
        Assert.Equal(KeyboardNavigationMode.Once, KeyboardNavigation.GetTabNavigation(pluginList));

        // Focus Filter Plugins (TabIndex 8), then Tab once into PluginList (TabIndex 9).
        Assert.True(filterTextBox.Focus(NavigationMethod.Tab));
        harness.FlushUi();

        harness.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        harness.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        harness.FlushUi();

        // PluginList_GotFocus must delegate focus directly to the inner plugin CheckBox.
        var focusedCheckBox = Assert.IsType<CheckBox>(focusManager.GetFocusedElement());
        var focusedPlugin = Assert.IsType<PluginListItem>(focusedCheckBox.DataContext);
        Assert.Equal("Alpha.esp", focusedPlugin.Name);
        Assert.False(focusedPlugin.IsSelected);

        // Pressing Space while focused on the delegated CheckBox toggles selection through PluginCheckBox_Click.
        harness.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        harness.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        harness.FlushUi();

        Assert.True(focusedPlugin.IsSelected);
        Assert.True(focusedCheckBox.IsChecked);

        harness.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        harness.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        harness.FlushUi();

        Assert.False(focusedPlugin.IsSelected);
        Assert.False(focusedCheckBox.IsChecked);

        // Pressing Tab again must exit PluginList in a single stop directly to SelectAllButton (TabIndex 10).
        harness.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        harness.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        harness.FlushUi();

        Assert.Same(selectAllButton, focusManager.GetFocusedElement());

        // Shift+Tab must re-enter PluginList onto the active plugin CheckBox rather than skipping the list.
        harness.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
        harness.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
        harness.FlushUi();

        var refocusedCheckBox = Assert.IsType<CheckBox>(focusManager.GetFocusedElement());
        Assert.Same(focusedCheckBox, refocusedCheckBox);
    }

    [Fact]
    public async Task ProcessFormIdsButton_AltPKeyboardShortcut_StartsAndCancelsProcessingRun()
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

        // Focus an unrelated control to confirm HotKey="Alt+P" activates ProcessFormIdsButton window-wide.
        var filterTextBox = harness.GetRequiredControl<TextBox>("PluginFilterTextBox");
        Assert.True(filterTextBox.Focus());
        harness.FlushUi();

        harness.Window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Alt);
        harness.Window.KeyReleaseQwerty(PhysicalKey.P, RawInputModifiers.Alt);

        await harness.WaitForAsync(
            () => executor.Requests.Count == 1 &&
                  string.Equals(harness.ViewModel.ProcessButtonText, "Cancel Processing", StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        Assert.Single(executor.ReceivedTokens);
        Assert.False(executor.ReceivedTokens[0].IsCancellationRequested);

        // Pressing Alt+P while the run is active cancels the in-flight run.
        harness.Window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Alt);
        harness.Window.KeyReleaseQwerty(PhysicalKey.P, RawInputModifiers.Alt);
        harness.FlushUi();

        Assert.True(executor.ReceivedTokens[0].IsCancellationRequested);

        runGate.TrySetResult();

        await harness.WaitForAsync(
            () => string.Equals(harness.ViewModel.ProcessButtonText, "Process FormIDs", StringComparison.Ordinal),
            TestContext.Current.CancellationToken);
    }
}
