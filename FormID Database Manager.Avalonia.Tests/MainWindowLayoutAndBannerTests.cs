using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FormID_Database_Manager.Avalonia.Controls;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.TestUtilities.Fakes;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Avalonia.Tests;

public sealed class MainWindowLayoutAndBannerTests
{
    private const string SkyrimRoot = @"C:\Games\Skyrim Special Edition";

    [Fact]
    public void ProgressControls_WhenIdleAndActive_CollapseIndependentlyWhileProcessButtonStaysVisible()
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var progressStatus = harness.GetRequiredControl<TextBlock>("ProgressStatusTextBlock");
        var progressBar = harness.GetRequiredControl<ProgressBar>("ProcessingProgressBar");
        var processButton = harness.GetRequiredControl<Button>("ProcessFormIdsButton");
        var footerGrid = Assert.IsType<Grid>(processButton.Parent);

        // Idle state: both progress controls collapse while their shared Grid and ProcessFormIdsButton stay visible.
        Assert.True(footerGrid.IsVisible);
        Assert.False(progressStatus.IsVisible);
        Assert.False(progressBar.IsVisible);
        Assert.Equal(0, progressStatus.DesiredSize.Height);
        Assert.Equal(0, progressBar.DesiredSize.Height);
        Assert.True(processButton.IsVisible);
        Assert.True(processButton.Bounds.Width > 0);
        Assert.True(processButton.Bounds.Height > 0);
        var idleFooterHeight = footerGrid.Bounds.Height;

        // Active state: both progress controls appear with projected text and value alongside the button.
        harness.ViewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Processing Alpha.esp...", 42));
        harness.FlushUi();

        Assert.True(progressStatus.IsVisible);
        Assert.True(progressBar.IsVisible);
        Assert.Equal("Processing Alpha.esp...", progressStatus.Text);
        Assert.Equal(42, progressBar.Value);
        Assert.True(progressStatus.Bounds.Height > 0);
        Assert.True(progressBar.Bounds.Height > 0);
        Assert.True(processButton.IsVisible);
        Assert.True(processButton.Bounds.Height > 0);

        // Returning to idle collapses both progress controls (DesiredSize returns to 0 and footer shrinks back)
        // without hiding ProcessFormIdsButton.
        harness.ViewModel.ApplyRunActivityProjection(ActivityProjection.None);
        harness.FlushUi();

        Assert.False(progressStatus.IsVisible);
        Assert.False(progressBar.IsVisible);
        Assert.Equal(0, progressStatus.DesiredSize.Height);
        Assert.Equal(0, progressBar.DesiredSize.Height);
        Assert.True(footerGrid.Bounds.Height <= idleFooterHeight + 0.5);
        Assert.True(processButton.IsVisible);
        Assert.True(processButton.Bounds.Height > 0);
    }

    [Fact]
    public void ProcessFormIdsButton_WithOpenNotificationBanners_IsPositionedAboveNotificationStack()
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        harness.ViewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Running workflow...", 50));
        harness.ViewModel.AddMessage(MessageList.Error, "An error occurred.");
        harness.ViewModel.AddMessage(MessageList.Warning, "A warning was raised.");
        harness.ViewModel.AddMessage(MessageList.Information, "Run information.");
        harness.FlushUi();

        var processButton = harness.GetRequiredControl<Button>("ProcessFormIdsButton");
        var errorBanner = harness.GetRequiredControl<MessageBanner>("ErrorMessagesInfoBar");
        var warningBanner = harness.GetRequiredControl<MessageBanner>("WarningMessagesInfoBar");
        var infoBanner = harness.GetRequiredControl<MessageBanner>("InformationMessagesInfoBar");
        var footerGrid = Assert.IsType<Grid>(processButton.Parent);
        var notificationStack = Assert.IsType<StackPanel>(errorBanner.Parent);

        Assert.True(Grid.GetRow(footerGrid) < Grid.GetRow(notificationStack));
        Assert.True(errorBanner.IsVisible);
        Assert.True(warningBanner.IsVisible);
        Assert.True(infoBanner.IsVisible);

        var buttonRect = GetBoundsInWindow(processButton, harness.Window);
        var notificationRect = GetBoundsInWindow(notificationStack, harness.Window);
        var errorRect = GetBoundsInWindow(errorBanner, harness.Window);
        var warningRect = GetBoundsInWindow(warningBanner, harness.Window);
        var infoRect = GetBoundsInWindow(infoBanner, harness.Window);

        Assert.True(buttonRect.Height > 0);
        Assert.True(errorRect.Height > 0);
        Assert.True(warningRect.Height > 0);
        Assert.True(infoRect.Height > 0);
        Assert.True(buttonRect.Bottom <= notificationRect.Top + 0.5);
        Assert.True(buttonRect.Bottom <= errorRect.Top + 0.5);
        Assert.True(errorRect.Bottom <= warningRect.Top + 0.5);
        Assert.True(warningRect.Bottom <= infoRect.Top + 0.5);
    }

    [Fact]
    public void MessageBanner_CloseAndReopenViaCollectionAddOrIsOpenTransition_PreservesCoreMessageLists()
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var errorBanner = harness.GetRequiredControl<MessageBanner>("ErrorMessagesInfoBar");
        var warningBanner = harness.GetRequiredControl<MessageBanner>("WarningMessagesInfoBar");
        var infoBanner = harness.GetRequiredControl<MessageBanner>("InformationMessagesInfoBar");

        Assert.False(errorBanner.IsVisible);
        Assert.False(warningBanner.IsVisible);
        Assert.False(infoBanner.IsVisible);
        Assert.Contains(":error", errorBanner.Classes);
        Assert.Contains(":warning", warningBanner.Classes);
        Assert.Contains(":informational", infoBanner.Classes);

        harness.ViewModel.AddMessage(MessageList.Error, "First error");
        harness.ViewModel.AddMessage(MessageList.Warning, "First warning");
        harness.ViewModel.AddMessage(MessageList.Information, "First info");
        harness.FlushUi();

        Assert.True(errorBanner.IsVisible);
        Assert.True(warningBanner.IsVisible);
        Assert.True(infoBanner.IsVisible);

        // Dismissing Error banner hides only the view without mutating Core's read-only Message List or HasErrorMessages.
        InvokeBannerCloseButton(errorBanner, harness);

        Assert.False(errorBanner.IsVisible);
        Assert.True(errorBanner.IsOpen);
        Assert.True(harness.ViewModel.HasErrorMessages);
        Assert.Equal(["First error"], harness.ViewModel.ErrorMessages.ToArray());
        Assert.True(warningBanner.IsVisible);
        Assert.True(infoBanner.IsVisible);

        // Appending a new error raises NotifyCollectionChangedAction.Add while HasErrorMessages stays true (no IsOpen edge).
        harness.ViewModel.AddMessage(MessageList.Error, "Second error");
        harness.FlushUi();

        Assert.True(errorBanner.IsVisible);
        Assert.Equal(["First error", "Second error"], harness.ViewModel.ErrorMessages.ToArray());

        // Dismissing Warning banner, clearing lists (IsOpen true -> false), and adding a new warning (false -> true) reopens it.
        InvokeBannerCloseButton(warningBanner, harness);
        Assert.False(warningBanner.IsVisible);
        Assert.True(harness.ViewModel.HasWarningMessages);

        harness.ViewModel.ClearMessageLists();
        harness.FlushUi();
        Assert.False(warningBanner.IsOpen);
        Assert.False(warningBanner.IsVisible);

        harness.ViewModel.AddMessage(MessageList.Warning, "Fresh warning after reset");
        harness.FlushUi();
        Assert.True(warningBanner.IsOpen);
        Assert.True(warningBanner.IsVisible);
    }

    [Fact]
    public void MessageBanner_StandaloneIsOpenFalseToTrueAndCollectionReset_ReopenDismissedBanner()
    {
        // Verify IsOpen false -> true without an INotifyCollectionChanged source.
        var staticBanner = new MessageBanner
        {
            Severity = MessageBannerSeverity.Informational,
            Title = "Status",
            IsOpen = true,
            ItemsSource = new[] { "Initial status" }
        };

        // Verify NotifyCollectionChangedAction.Reset while IsOpen remains true.
        var resettableMessages = new ResettableObservableCollection<string>(["Initial error"]);
        var resetBanner = new MessageBanner
        {
            Severity = MessageBannerSeverity.Error,
            Title = "Errors",
            IsOpen = true,
            ItemsSource = resettableMessages
        };

        // Verify IsClosable = false hides the close button.
        var nonClosableBanner = new MessageBanner
        {
            Severity = MessageBannerSeverity.Warning,
            Title = "Persistent Warning",
            IsOpen = true,
            IsClosable = false,
            ItemsSource = new[] { "Cannot dismiss" }
        };

        var hostPanel = new StackPanel
        {
            Children = { staticBanner, resetBanner, nonClosableBanner }
        };
        var window = new Window
        {
            Width = 600,
            Height = 400,
            Content = hostPanel
        };

        try
        {
            window.Show();
            FlushWindow(window);

            Assert.True(staticBanner.IsVisible);
            Assert.True(resetBanner.IsVisible);
            Assert.True(nonClosableBanner.IsVisible);

            var nonClosableCloseButton = nonClosableBanner.FindControl<Button>("CloseButton");
            Assert.NotNull(nonClosableCloseButton);
            Assert.False(nonClosableCloseButton.IsVisible);

            // Dismiss staticBanner, then flip IsOpen false -> true to confirm reopening independent of collection events.
            InvokeCloseButton(staticBanner, window);
            Assert.False(staticBanner.IsVisible);
            Assert.True(staticBanner.IsOpen);

            staticBanner.IsOpen = false;
            FlushWindow(window);
            Assert.False(staticBanner.IsVisible);

            staticBanner.IsOpen = true;
            FlushWindow(window);
            Assert.True(staticBanner.IsVisible);

            // Dismiss resetBanner, then fire NotifyCollectionChangedAction.Reset while IsOpen stays true.
            InvokeCloseButton(resetBanner, window);
            Assert.False(resetBanner.IsVisible);
            Assert.True(resetBanner.IsOpen);

            resettableMessages.ReplaceAll(["Refreshed error"]);
            FlushWindow(window);
            Assert.True(resetBanner.IsOpen);
            Assert.True(resetBanner.IsVisible);

            // Detaching from the visual tree unsubscribes from CollectionChanged; reattaching restores observation.
            InvokeCloseButton(resetBanner, window);
            Assert.False(resetBanner.IsVisible);

            hostPanel.Children.Remove(resetBanner);
            FlushWindow(window);
            resettableMessages.Add("Ignored while detached");
            FlushWindow(window);
            Assert.False(resetBanner.IsVisible);

            hostPanel.Children.Add(resetBanner);
            FlushWindow(window);
            resettableMessages.Add("Observed after reattach");
            FlushWindow(window);
            Assert.True(resetBanner.IsVisible);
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
    public void MainWindow_VisualTree_HasNoOuterScrollViewerAroundFormOrPluginList()
    {
        using var harness = new MainWindowTestHarness();
        harness.Show();

        var root = harness.GetRequiredControl<Border>("Root");
        var pluginList = harness.GetRequiredControl<ListBox>("PluginList");

        Assert.IsType<Grid>(root.Child);
        Assert.Empty(pluginList.GetVisualAncestors().OfType<ScrollViewer>());

        // Every ScrollViewer in the window must belong inside a leaf control (ListBox, TextBox, etc.), never wrap Root's Grid.
        var allScrollViewers = harness.Window.GetVisualDescendants().OfType<ScrollViewer>().ToArray();
        Assert.DoesNotContain(
            allScrollViewers,
            scrollViewer => scrollViewer.GetVisualDescendants().Any(descendant => ReferenceEquals(descendant, pluginList)));
    }

    [Theory]
    [InlineData(1100, 760)]
    [InlineData(640, 480)]
    public async Task MainWindow_WithLargePluginListAtSupportedWindowSizes_BoundsPluginListAndAvoidsFooterClipping(
        double width,
        double height)
    {
        var pluginNames = CreatePluginNames(250);
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed(pluginNames);

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show(width, height);

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.FilteredPlugins.Count == pluginNames.Length,
            TestContext.Current.CancellationToken);

        harness.ViewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Processing plugins...", 60));
        harness.FlushUi();

        var pluginList = harness.GetRequiredControl<ListBox>("PluginList");
        var updateModeCheckBox = harness.GetRequiredControl<CheckBox>("UpdateModeCheckBox");
        var dryRunCheckBox = harness.GetRequiredControl<CheckBox>("DryRunCheckBox");
        var advancedModeCheckBox = harness.GetRequiredControl<CheckBox>("AdvancedModeCheckBox");
        var optionsPanel = Assert.IsType<WrapPanel>(updateModeCheckBox.Parent);
        var processButton = harness.GetRequiredControl<Button>("ProcessFormIdsButton");
        var clientSize = harness.Window.ClientSize;

        var pluginListRect = GetBoundsInWindow(pluginList, harness.Window);
        var optionsRect = GetBoundsInWindow(optionsPanel, harness.Window);
        var updateRect = GetBoundsInWindow(updateModeCheckBox, harness.Window);
        var dryRunRect = GetBoundsInWindow(dryRunCheckBox, harness.Window);
        var advancedRect = GetBoundsInWindow(advancedModeCheckBox, harness.Window);
        var processButtonRect = GetBoundsInWindow(processButton, harness.Window);

        // PluginList stays strictly bounded within the viewport rather than expanding for 250 items.
        Assert.True(pluginListRect.Height > 0);
        Assert.True(pluginListRect.Height < clientSize.Height);
        // At 640x480 the spec-pinned PluginListMinHeight="120" exceeds the remaining '*' row height,
        // so full non-overlap is asserted at 1100x760 while 640x480 verifies bounded sizing, wrapped options, and an unclipped footer.
        if (height >= 760)
        {
            Assert.True(pluginListRect.Bottom <= optionsRect.Top + 0.5);
        }

        // WrapPanel keeps every option checkbox inside the window width and above the footer without horizontal clipping.
        Assert.True(updateRect.Right <= clientSize.Width + 0.5);
        Assert.True(dryRunRect.Right <= clientSize.Width + 0.5);
        Assert.True(advancedRect.Right <= clientSize.Width + 0.5);
        Assert.True(optionsRect.Bottom <= processButtonRect.Top + 0.5);

        // At 640px minimum width, the WrapPanel wraps at least one option onto a second line instead of clipping.
        if (width <= 640)
        {
            Assert.True(advancedRect.Top > updateRect.Top + 1);
        }

        // The ProcessFormIdsButton footer stays completely inside the window bounds without clipping.
        Assert.True(processButtonRect.Height > 0);
        Assert.True(processButtonRect.Right <= clientSize.Width + 0.5);
        Assert.True(processButtonRect.Bottom <= clientSize.Height + 0.5);
    }

    [Fact]
    public async Task PluginList_WithOverTwoHundredPlugins_VirtualizesItemContainers()
    {
        var pluginNames = CreatePluginNames(250);
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed(pluginNames);

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show(1100, 760);

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.FilteredPlugins.Count == pluginNames.Length,
            TestContext.Current.CancellationToken);
        harness.FlushUi();

        var pluginList = harness.GetRequiredControl<ListBox>("PluginList");
        var realizedContainers = pluginList.GetVisualDescendants().OfType<ListBoxItem>().ToArray();

        Assert.Equal(250, pluginList.ItemCount);
        Assert.IsType<VirtualizingStackPanel>(pluginList.ItemsPanelRoot);
        Assert.NotEmpty(realizedContainers);
        Assert.True(
            realizedContainers.Length < pluginList.ItemCount,
            $"Expected virtualized PluginList to realize fewer than {pluginList.ItemCount} containers, but realized {realizedContainers.Length}.");
    }

    [Fact]
    public async Task MainWindow_HeadersStatusBannersAndPlugins_ApplyExpectedTextWrappingTrimmingAndScrolling()
    {
        const string longPluginName =
            "VeryLongPluginFileNameThatExceedsNarrowViewportWidthAndMustEllipsizeWithoutWrapping.esp";
        var probe = new InMemoryGameInstallationProbe()
            .WithInstalledDirectories(GameRelease.SkyrimSE, SkyrimRoot);
        var loadOrders = ScriptedGameLoadOrders.Fixed(longPluginName);

        using var harness = new MainWindowTestHarness(probe: probe, loadOrders: loadOrders);
        harness.Show(640, 480);

        await harness.UserWorkflow.SelectGameReleaseAsync(GameRelease.SkyrimSE);
        await harness.WaitForAsync(
            () => harness.ViewModel.FilteredPlugins.Count == 1,
            TestContext.Current.CancellationToken);

        harness.ViewModel.ApplyRunActivityProjection(
            new ActivityProjection(true, "Processing a very long status line that should wrap cleanly.", 30));
        harness.ViewModel.AddMessage(
            MessageList.Error,
            "A long error message that should wrap across lines inside the MessageBanner.");
        harness.FlushUi();

        // Header title and subtitle wrap.
        var titleTextBlock = harness.Window
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Single(static tb => tb.Text == "FormID Database Manager");
        var subtitleTextBlock = harness.Window
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Single(static tb => tb.Text == "Build SQLite FormID lookup databases from Bethesda plugin data.");
        Assert.Equal(TextWrapping.Wrap, titleTextBlock.TextWrapping);
        Assert.Equal(TextWrapping.Wrap, subtitleTextBlock.TextWrapping);

        // Field labels and progress status wrap.
        foreach (var labelName in new[]
                 {
                     "GameLabel",
                     "GameDirectoryLabel",
                     "DatabasePathLabel",
                     "FormIdListPathLabel",
                     "PluginFilterLabel"
                 })
        {
            Assert.Equal(TextWrapping.Wrap, harness.GetRequiredControl<TextBlock>(labelName).TextWrapping);
        }

        var pluginsHeaderLabel = harness.Window
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Single(static tb => tb.Text == "Plugins");
        Assert.Equal(TextWrapping.Wrap, pluginsHeaderLabel.TextWrapping);

        var progressStatus = harness.GetRequiredControl<TextBlock>("ProgressStatusTextBlock");
        Assert.Equal(TextWrapping.Wrap, progressStatus.TextWrapping);

        // MessageBanner title and rendered message items wrap.
        var errorBanner = harness.GetRequiredControl<MessageBanner>("ErrorMessagesInfoBar");
        var bannerTitle = errorBanner.FindControl<TextBlock>("TitleTextBlock");
        Assert.NotNull(bannerTitle);
        Assert.Equal(TextWrapping.Wrap, bannerTitle.TextWrapping);

        var bannerItemsControl = errorBanner.FindControl<ItemsControl>("MessagesItemsControl");
        Assert.NotNull(bannerItemsControl);
        var renderedBannerMessage = Assert.Single(bannerItemsControl.GetVisualDescendants().OfType<TextBlock>());
        Assert.Equal(TextWrapping.Wrap, renderedBannerMessage.TextWrapping);

        // Per-plugin CheckBox text trims with CharacterEllipsis and does not wrap.
        var pluginCheckBox = harness.GetPluginCheckBox(longPluginName);
        var pluginTextBlock = Assert.Single(
            pluginCheckBox.GetVisualDescendants().OfType<TextBlock>(),
            tb => string.Equals(tb.Text, longPluginName, StringComparison.Ordinal));
        Assert.Equal(TextTrimming.CharacterEllipsis, pluginTextBlock.TextTrimming);
        Assert.Equal(TextWrapping.NoWrap, pluginTextBlock.TextWrapping);

        // Read-only path TextBoxes allow horizontal scrolling rather than forcing horizontal overflow.
        foreach (var textBoxName in new[] { "GameDirectoryTextBox", "DatabasePathTextBox", "FormIdListPathTextBox" })
        {
            var textBox = harness.GetRequiredControl<TextBox>(textBoxName);
            Assert.Equal(0, textBox.MinWidth);
            Assert.Equal(ScrollBarVisibility.Auto, ScrollViewer.GetHorizontalScrollBarVisibility(textBox));
        }
    }

    private static string[] CreatePluginNames(int count)
    {
        return Enumerable.Range(1, count)
            .Select(index => $"Plugin_{index:D3}.esp")
            .ToArray();
    }

    private static Rect GetBoundsInWindow(Visual control, Window window)
    {
        var origin = control.TranslatePoint(new Point(0, 0), window);
        Assert.True(origin.HasValue, $"Expected {control.GetType().Name} to be attached to the visual tree.");
        return new Rect(origin.Value, control.Bounds.Size);
    }

    private static void InvokeBannerCloseButton(MessageBanner banner, MainWindowTestHarness harness)
    {
        var closeButton = banner.FindControl<Button>("CloseButton");
        Assert.NotNull(closeButton);
        harness.ClickButton(closeButton);
    }

    private static void InvokeCloseButton(MessageBanner banner, Window window)
    {
        var closeButton = banner.FindControl<Button>("CloseButton");
        Assert.NotNull(closeButton);
        var peer = ControlAutomationPeer.CreatePeerForElement(closeButton);
        var invokeProvider = Assert.IsAssignableFrom<IInvokeProvider>(peer);
        invokeProvider.Invoke();
        FlushWindow(window);
    }

    private static void FlushWindow(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    ///     Observable collection helper that raises <see cref="NotifyCollectionChangedAction.Reset" /> while leaving
    ///     non-empty content intact, exercising <see cref="MessageBanner" />'s Reset reopen branch directly.
    /// </summary>
    private sealed class ResettableObservableCollection<T>(IEnumerable<T> initialItems)
        : ObservableCollection<T>(initialItems)
    {
        public void ReplaceAll(IEnumerable<T> items)
        {
            Items.Clear();
            foreach (var item in items)
            {
                Items.Add(item);
            }

            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
