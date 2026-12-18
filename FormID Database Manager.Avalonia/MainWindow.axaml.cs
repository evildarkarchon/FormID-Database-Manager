using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FormID_Database_Manager.Avalonia.Services;
using FormID_Database_Manager.Models;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.ViewModels;
using Mutagen.Bethesda;

namespace FormID_Database_Manager.Avalonia;

/// <summary>
///     Main Avalonia desktop window hosting the FormID Database Manager workflow.
/// </summary>
public partial class MainWindow : Window, IDisposable
{
    private readonly UserWorkflow _userWorkflow;
    private bool _disposed;
    private bool _isSyncingDirectoryComboBox;
    private bool _isSyncingGameComboBox;

    /// <summary>
    ///     Creates the production main window and composes its <see cref="UserWorkflow" /> through Core's public seam.
    /// </summary>
    /// <remarks>
    ///     The shell supplies only platform pieces — the dispatcher, the ViewModel, and the file dialog adapter — and
    ///     the User Workflow factory builds every Core collaborator. <see cref="DataContext" /> and
    ///     <see cref="Window.Closed" /> are attached after <see cref="_userWorkflow" /> is assigned so neither an
    ///     initial binding echo nor a construction failure can touch an uninitialized workflow.
    /// </remarks>
    public MainWindow()
    {
        var dispatcher = new AvaloniaThreadDispatcher(Dispatcher.UIThread);
        ViewModel = new MainWindowViewModel(dispatcher);

        InitializeComponent();

        _userWorkflow = UserWorkflow.Create(
            ViewModel,
            dispatcher,
            new AvaloniaFileDialogService(StorageProvider));
        DataContext = ViewModel;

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
    ///     Cancels in-flight processing and releases the owned <see cref="UserWorkflow" /> idempotently.
    /// </summary>
    /// <remarks>
    ///     The User Workflow owns the teardown order of every Core collaborator, including detaching Plugin List
    ///     presentation first, and retires all of them even when one step fails. A failure it surfaces, such as a
    ///     cancellation callback failure from the run being cancelled, propagates unchanged.
    /// </remarks>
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

    /// <summary>
    ///     Delegates focus from a focused <see cref="ListBoxItem" /> container to its inner plugin <see cref="CheckBox" />.
    /// </summary>
    /// <remarks>
    ///     Keeping <see cref="InputElement.IsTabStopProperty" /> false on the inner CheckBox and handling focus here lets
    ///     <see cref="PluginList" /> act as a single Tab/Shift+Tab stop while arrow, Page, Home, and End navigation
    ///     land directly on the CheckBox for native Space toggling and screen-reader announcements. Restoring
    ///     <see cref="KeyboardNavigation.TabOnceActiveElementProperty" /> to the <see cref="ListBoxItem" /> prevents
    ///     Avalonia's TabNavigation="Once" from skipping the list when re-entered after focusing a non-tab-stop CheckBox.
    /// </remarks>
    private void PluginList_GotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is ListBoxItem listBoxItem)
        {
            var checkBox = listBoxItem.FindDescendantOfType<CheckBox>();
            checkBox?.Focus(e.NavigationMethod);
            KeyboardNavigation.SetTabOnceActiveElement(PluginList, listBoxItem);
            return;
        }

        if (e.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>() is { } ancestorItem)
        {
            KeyboardNavigation.SetTabOnceActiveElement(PluginList, ancestorItem);
        }
    }

    /// <summary>
    ///     Forwards the explicit GameRelease selection to the authoritative User Workflow and re-syncs the ComboBox on
    ///     refusal or failure.
    /// </summary>
    /// <param name="sender">The ComboBox whose typed selected value is forwarded.</param>
    /// <param name="e">The selection-change event details.</param>
    private async void GameComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingGameComboBox || sender is not ComboBox comboBox)
        {
            return;
        }

        var selectedGameRelease = comboBox.SelectedItem is GameRelease gameRelease
            ? gameRelease
            : (GameRelease?)null;
        if (selectedGameRelease == ViewModel.SelectedGame)
        {
            return;
        }

        try
        {
            await _userWorkflow.SelectGameReleaseAsync(selectedGameRelease);
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
        finally
        {
            if (!_disposed)
            {
                var projectedGame = ViewModel.SelectedGame;
                if (!Equals(comboBox.SelectedItem, projectedGame))
                {
                    // SetCurrentValue preserves the Mode=OneWay binding while snapping refused selections back.
                    _isSyncingGameComboBox = true;
                    try
                    {
                        comboBox.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, projectedGame);
                    }
                    finally
                    {
                        _isSyncingGameComboBox = false;
                    }
                }
            }
        }
    }

    /// <summary>
    ///     Forwards detected-directory control changes to the authoritative User Workflow boundary and re-syncs on
    ///     refusal, failure, or custom browsed directories outside detected directories.
    /// </summary>
    /// <param name="sender">The ComboBox whose selected directory value is forwarded.</param>
    /// <param name="e">The selection-change event details.</param>
    private async void DirectoryComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingDirectoryComboBox || sender is not ComboBox { SelectedItem: string selectedDirectory } comboBox)
        {
            return;
        }

        if (string.Equals(selectedDirectory, GetProjectedDetectedDirectory(), StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await _userWorkflow.SelectDetectedDirectoryAsync(selectedDirectory);
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
        finally
        {
            if (!_disposed)
            {
                var projectedDirectory = GetProjectedDetectedDirectory();
                if (!Equals(comboBox.SelectedItem, projectedDirectory))
                {
                    // SetCurrentValue preserves the Mode=OneWay binding while restoring the projected selection or
                    // clearing back to null (placeholder) when GameDirectory is a custom browsed path.
                    _isSyncingDirectoryComboBox = true;
                    try
                    {
                        comboBox.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, projectedDirectory);
                    }
                    finally
                    {
                        _isSyncingDirectoryComboBox = false;
                    }
                }
            }
        }
    }

    /// <summary>
    ///     Forwards the explicit Advanced Mode value synchronously to the authoritative User Workflow and re-syncs on
    ///     refusal or failure.
    /// </summary>
    /// <param name="sender">The CheckBox whose selected mode is forwarded.</param>
    /// <param name="e">The click event details.</param>
    private void AdvancedModeCheckBox_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox)
        {
            return;
        }

        try
        {
            _userWorkflow.SetAdvancedMode(checkBox.IsChecked == true);
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
        finally
        {
            if (!_disposed)
            {
                var projectedValue = ViewModel.AdvancedMode;
                if (checkBox.IsChecked != projectedValue)
                {
                    // SetCurrentValue preserves Mode=OneWay and snaps failed/refused toggles back without re-firing Click.
                    checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, projectedValue);
                }
            }
        }
    }

    /// <summary>
    ///     Handles Browse button clicks through the Avalonia folder picker.
    /// </summary>
    private async void BrowseDirectory_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _userWorkflow.BrowseGameDirectoryAsync();
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
    }

    /// <summary>
    ///     Handles database picker button clicks.
    /// </summary>
    private async void OnSelectDatabase_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _userWorkflow.SelectDatabaseAsync();
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
    }

    /// <summary>
    ///     Handles FormID list picker button clicks.
    /// </summary>
    private async void OnSelectFormIdList_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _userWorkflow.SelectFormIdListAsync();
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
    }

    /// <summary>
    ///     Selects every currently loaded plugin.
    /// </summary>
    private void SelectAll_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            _userWorkflow.SelectAllPlugins();
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
    }

    /// <summary>
    ///     Clears selection for every currently loaded plugin.
    /// </summary>
    private void SelectNone_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            _userWorkflow.SelectNoPlugins();
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
    }

    /// <summary>
    ///     Sends checkbox intent only for user activation, using the membership identity projected with the item, and
    ///     re-syncs the CheckBox if the click is stale or fails.
    /// </summary>
    private void PluginCheckBox_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: PluginListItem plugin } checkBox)
        {
            return;
        }

        try
        {
            _userWorkflow.SetPluginSelection(
                plugin.MembershipVersion,
                plugin.Name,
                checkBox.IsChecked == true);
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
        finally
        {
            if (!_disposed)
            {
                var projectedValue = plugin.IsSelected;
                if (checkBox.IsChecked != projectedValue)
                {
                    // SetCurrentValue preserves Mode=OneWay and snaps stale-MembershipVersion or failed clicks back.
                    checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, projectedValue);
                }
            }
        }
    }

    /// <summary>
    ///     Handles process button clicks by starting processing or cancelling the active run.
    /// </summary>
    private async void ProcessFormIds_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _userWorkflow.ProcessFormIdsAsync();
        }
        catch (Exception ex)
        {
            _userWorkflow.ReportUnexpectedError(ex);
        }
    }

    private string? GetProjectedDetectedDirectory()
    {
        return ViewModel.DetectedDirectories.Contains(ViewModel.GameDirectory, StringComparer.Ordinal)
            ? ViewModel.GameDirectory
            : null;
    }
}
