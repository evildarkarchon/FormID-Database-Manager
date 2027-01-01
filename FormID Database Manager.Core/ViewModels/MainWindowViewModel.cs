using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using FormID_Database_Manager.Models;
using FormID_Database_Manager.Services;
using Mutagen.Bethesda;

namespace FormID_Database_Manager.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    /// <summary>How many of its most recent messages each Message List keeps.</summary>
    private const int MaxMessagesPerList = 10;

    private readonly ObservableCollection<string> _detectedDirectories = [];
    private readonly IThreadDispatcher _dispatcher;

    private readonly ObservableCollection<PluginListItem> _filteredPlugins = [];

    private readonly List<PluginListItem> _plugins = [];
    private readonly ActivityProjectionChannel _runActivityChannel;
    private readonly ActivityProjectionChannel _scanActivityChannel;

    private string _databasePath = string.Empty;

    /// <summary>
    ///     Whether the next Processing Run should report what it would do instead of doing it.
    /// </summary>
    /// <remarks>
    ///     Editable by the user like <see cref="UpdateMode" /> rather than projected like the Game Context values: it is
    ///     an input to the next run, not a fact the User Workflow publishes about the current one.
    /// </remarks>
    [ObservableProperty] private bool _dryRun;

    /// <summary>
    ///     The Error Message List, written only through <see cref="AddMessage" /> and
    ///     <see cref="ClearMessageLists" /> (ADR-0014).
    /// </summary>
    private readonly ObservableCollection<string> _errorMessages = [];

    private bool _filterDirty;

    private string _formIdListPath = string.Empty;

    /// <summary>
    ///     The Information Message List, written only through <see cref="AddMessage" /> and
    ///     <see cref="ClearMessageLists" /> (ADR-0014).
    /// </summary>
    private readonly ObservableCollection<string> _informationMessages = [];

    private bool _isApplyingFilter;

    [ObservableProperty] private string _pluginFilter = string.Empty;

    /// <summary>The Processing Run's Workflow Activity, written only by the User Workflow.</summary>
    private ActivityProjection _runActivity = ActivityProjection.None;

    /// <summary>The Plugin List refresh's Workflow Activity, written only by the Plugin List Presentation Adapter.</summary>
    private ActivityProjection _scanActivity = ActivityProjection.None;

    [ObservableProperty] private bool _updateMode;

    /// <summary>
    ///     The Warning Message List, written only through <see cref="AddMessage" /> and
    ///     <see cref="ClearMessageLists" /> (ADR-0014).
    /// </summary>
    private readonly ObservableCollection<string> _warningMessages = [];

    /// <summary>
    ///     Initializes the ViewModel around the dispatcher that owns every projection it publishes.
    /// </summary>
    /// <param name="dispatcher">
    ///     The dispatcher every projection marshals through. Required: a caller that could omit it would silently opt out
    ///     of the UI-thread marshalling invariant the projections depend on.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="dispatcher" /> is null.</exception>
    public MainWindowViewModel(IThreadDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
        _runActivityChannel = new ActivityProjectionChannel(_dispatcher, ApplyRunActivityProjectionCore);
        _scanActivityChannel = new ActivityProjectionChannel(_dispatcher, ApplyScanActivityProjectionCore);
        DetectedDirectories = new ReadOnlyObservableCollection<string>(_detectedDirectories);
        Plugins = _plugins.AsReadOnly();
        FilteredPlugins = new ReadOnlyObservableCollection<PluginListItem>(_filteredPlugins);
        ErrorMessages = new ReadOnlyObservableCollection<string>(_errorMessages);
        WarningMessages = new ReadOnlyObservableCollection<string>(_warningMessages);
        InformationMessages = new ReadOnlyObservableCollection<string>(_informationMessages);

        // Sourced from the Supported GameRelease table, which owns both the content and the display order, so a
        // release added there appears in the dropdown without a second list to remember (ADR-0003).
        AvailableGames = SupportedGameReleases.All
            .Select(static supported => supported.Release)
            .ToList()
            .AsReadOnly();

        // The Message List collections are readonly and never replaced, so one subscription for the ViewModel's
        // lifetime keeps each Has*Messages flag current; no replacement hook has to move it (ADR-0014).
        _errorMessages.CollectionChanged += OnErrorMessagesCollectionChanged;
        _informationMessages.CollectionChanged += OnInformationMessagesCollectionChanged;
        _warningMessages.CollectionChanged += OnWarningMessagesCollectionChanged;
    }

    public IReadOnlyList<GameRelease> AvailableGames { get; }

    /// <summary>
    ///     Gets the read-only ordered projection of directories available for the current Game Context.
    /// </summary>
    /// <remarks>The observable collection identity is stable for the lifetime of this ViewModel.</remarks>
    public ReadOnlyObservableCollection<string> DetectedDirectories { get; }

    /// <summary>
    ///     Gets the projected Advanced Mode value.
    /// </summary>
    public bool AdvancedMode { get; private set; }

    /// <summary>
    ///     Gets the projected game-directory presentation value.
    /// </summary>
    public string GameDirectory { get; private set; } = string.Empty;

    /// <summary>
    ///     Gets the projected directory from <see cref="DetectedDirectories" /> that matches the active game directory
    ///     verbatim (<see cref="StringComparison.Ordinal" />), or <see langword="null" /> when no directory is selected
    ///     or the active directory is a custom path outside <see cref="DetectedDirectories" />.
    /// </summary>
    public string? SelectedDetectedDirectory { get; private set; }

    /// <summary>
    ///     Gets the projected GameRelease.
    /// </summary>
    public GameRelease? SelectedGame { get; private set; }

    /// <summary>
    ///     Gets the SQLite database file path chosen for the next Processing Run.
    /// </summary>
    /// <remarks>
    ///     Set internally by Core (<see cref="UserWorkflow" /> file pickers and
    ///     <see cref="ViewModelProcessingRunControlSink" /> default-path publication under ADR-0014); desktop shells
    ///     can only read and bind it one-way (ADR-0017).
    /// </remarks>
    public string DatabasePath
    {
        get => _databasePath;
        internal set => SetProperty(ref _databasePath, value);
    }

    /// <summary>
    ///     Gets the optional FormID text file path chosen for the next Processing Run.
    /// </summary>
    /// <remarks>
    ///     Set internally by Core (<see cref="UserWorkflow" /> file pickers); desktop shells can only read and bind it
    ///     one-way (ADR-0017).
    /// </remarks>
    public string FormIdListPath
    {
        get => _formIdListPath;
        internal set => SetProperty(ref _formIdListPath, value);
    }

    /// <summary>
    ///     Gets the read-only Error Message List. Writers append through <see cref="AddMessage" /> and start over through
    ///     <see cref="ClearMessageLists" /> (ADR-0014).
    /// </summary>
    /// <remarks>The observable collection identity is stable for the lifetime of this ViewModel.</remarks>
    public ReadOnlyObservableCollection<string> ErrorMessages { get; }

    /// <summary>
    ///     Gets the read-only Warning Message List. Writers append through <see cref="AddMessage" /> and start over
    ///     through <see cref="ClearMessageLists" /> (ADR-0014).
    /// </summary>
    /// <remarks>The observable collection identity is stable for the lifetime of this ViewModel.</remarks>
    public ReadOnlyObservableCollection<string> WarningMessages { get; }

    /// <summary>
    ///     Gets the read-only Information Message List. Writers append through <see cref="AddMessage" /> and start over
    ///     through <see cref="ClearMessageLists" /> (ADR-0014).
    /// </summary>
    /// <remarks>The observable collection identity is stable for the lifetime of this ViewModel.</remarks>
    public ReadOnlyObservableCollection<string> InformationMessages { get; }

    public bool HasErrorMessages => ErrorMessages.Count > 0;

    public bool HasInformationMessages => InformationMessages.Count > 0;

    public bool HasWarningMessages => WarningMessages.Count > 0;

    /// <summary>
    ///     Gets the Workflow Activity that currently owns the progress channel.
    /// </summary>
    /// <remarks>
    ///     This is the precedence rule, and the only place it is stated: run activity owns the channel while it is active,
    ///     scan activity shows otherwise, and neither active shows nothing. Everything the channel presents is derived
    ///     from here, so changing which activity wins is one edit. The end-of-run fallback needs no special case — a run
    ///     clearing its activity simply stops winning, and a still-scanning refresh takes the channel back.
    /// </remarks>
    private ActivityProjection CurrentActivity => _runActivity.IsActive
        ? _runActivity
        : _scanActivity.IsActive
            ? _scanActivity
            : ActivityProjection.None;

    /// <summary>
    ///     Gets the status text of the Workflow Activity that owns the progress channel.
    /// </summary>
    public string ProgressStatus => CurrentActivity.Status;

    /// <summary>
    ///     Gets the progress percentage of the Workflow Activity that owns the progress channel.
    /// </summary>
    public double ProgressValue => CurrentActivity.Value;

    /// <summary>
    ///     Gets whether any Workflow Activity is currently reporting, so the progress row has something to show.
    /// </summary>
    public bool IsProgressVisible => CurrentActivity.IsActive;

    /// <summary>
    ///     Gets the process button caption for what pressing it will do.
    /// </summary>
    /// <remarks>
    ///     Derived here rather than rendered by the reporting module because it comes from a single boolean. Status text
    ///     encodes domain detail such as phase and Plugin counts, which is why that stays with the module reporting it.
    /// </remarks>
    public string ProcessButtonText => _runActivity.IsActive ? "Cancel Processing" : "Process FormIDs";

    /// <summary>
    ///     Gets the read-only unfiltered projection of the current Confirmed Plugin List.
    /// </summary>
    /// <remarks>
    ///     Internal to Core and test assemblies; desktop shells bind exclusively to <see cref="FilteredPlugins" />
    ///     (ADR-0017). The read-only list wrapper identity is stable for the lifetime of this ViewModel.
    /// </remarks>
    internal IReadOnlyList<PluginListItem> Plugins { get; }

    /// <summary>
    ///     Gets the membership version of the Confirmed Plugin List currently displayed, or <see langword="null" /> when
    ///     none is displayed.
    /// </summary>
    /// <remarks>
    ///     Set only by <see cref="ApplyPluginProjection" />. It lags the Plugin List's own confirmed version while a
    ///     newer membership's projection is still queued on the dispatcher, which is what lets a whole-list selection
    ///     carry the version the user actually saw.
    /// </remarks>
    internal long? ProjectedMembershipVersion { get; private set; }

    /// <summary>
    ///     Gets the read-only filtered view of the current Plugin List projection.
    /// </summary>
    public ReadOnlyObservableCollection<PluginListItem> FilteredPlugins { get; }

    /// <summary>
    ///     Projects the Processing Run's Workflow Activity through the dispatcher that owns this ViewModel.
    /// </summary>
    /// <param name="runActivity">The User Workflow's complete already-rendered run report.</param>
    /// <remarks>
    ///     The User Workflow is the only writer of this fact; nothing else may call this. Updates pass through a
    ///     monotonic latest-state coalescing channel so an earlier off-thread progress post can never overwrite a newer
    ///     UI-thread write such as cancellation or idle hand-back (#60).
    /// </remarks>
    internal void ApplyRunActivityProjection(ActivityProjection runActivity)
    {
        _runActivityChannel.Project(runActivity);
    }

    /// <summary>
    ///     Projects the Plugin List refresh's Workflow Activity through the dispatcher that owns this ViewModel.
    /// </summary>
    /// <param name="scanActivity">The Plugin List Presentation Adapter's complete already-rendered scan report.</param>
    /// <remarks>
    ///     The Plugin List Presentation Adapter is the only writer of this fact; nothing else may call this. Updates
    ///     pass through a monotonic latest-state coalescing channel so rapid off-thread bursts collapse to the latest
    ///     snapshot and a stale post can never overwrite a newer UI-thread write (#60).
    /// </remarks>
    internal void ApplyScanActivityProjection(ActivityProjection scanActivity)
    {
        _scanActivityChannel.Project(scanActivity);
    }

    /// <summary>
    ///     Applies one run report and raises notifications only after the backing fact is current.
    /// </summary>
    /// <param name="runActivity">The complete run report to make authoritative.</param>
    private void ApplyRunActivityProjectionCore(ActivityProjection runActivity)
    {
        var previousChannel = CurrentActivity;
        var previousRunActive = _runActivity.IsActive;

        // The backing field is written before any notification so observers always read one complete snapshot.
        _runActivity = runActivity;

        RaiseChannelNotifications(previousChannel);
        if (previousRunActive != runActivity.IsActive)
        {
            OnPropertyChanged(nameof(ProcessButtonText));
        }
    }

    /// <summary>
    ///     Applies one scan report and raises notifications only after the backing fact is current.
    /// </summary>
    /// <param name="scanActivity">The complete scan report to make authoritative.</param>
    private void ApplyScanActivityProjectionCore(ActivityProjection scanActivity)
    {
        var previousChannel = CurrentActivity;

        // The backing field is written before any notification so observers always read one complete snapshot.
        _scanActivity = scanActivity;

        RaiseChannelNotifications(previousChannel);
    }

    /// <summary>
    ///     Raises a notification for each channel value the precedence rule now resolves differently.
    /// </summary>
    /// <param name="previousChannel">The activity that owned the channel before the applied projection.</param>
    /// <remarks>
    ///     Comparing resolved channel values rather than the projected fact is what makes the losing activity silent:
    ///     a refresh reporting underneath an active run changes no bound value, so no notification is raised at all.
    /// </remarks>
    private void RaiseChannelNotifications(ActivityProjection previousChannel)
    {
        var currentChannel = CurrentActivity;

        if (!string.Equals(previousChannel.Status, currentChannel.Status, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(ProgressStatus));
        }

        // Exact comparison is right here: these values are carried through unchanged rather than computed, so an
        // equal projection is the same double, and a tolerance would only suppress a genuinely tiny change.
        if (previousChannel.Value != currentChannel.Value)
        {
            OnPropertyChanged(nameof(ProgressValue));
        }

        if (previousChannel.IsActive != currentChannel.IsActive)
        {
            OnPropertyChanged(nameof(IsProgressVisible));
        }
    }

    /// <summary>
    ///     Projects one complete Game Context through the dispatcher that owns this ViewModel.
    /// </summary>
    /// <param name="selectedGame">The selected GameRelease, or null when no release is selected.</param>
    /// <param name="gameDirectory">The selected domain directory, or null when the context is incomplete.</param>
    /// <param name="availableDirectories">The complete ordered available-directory snapshot.</param>
    /// <param name="advancedMode">The authoritative Advanced Mode value.</param>
    /// <exception cref="ArgumentNullException"><paramref name="availableDirectories" /> is null.</exception>
    internal void ApplyGameContextProjection(
        GameRelease? selectedGame,
        string? gameDirectory,
        IReadOnlyList<string> availableDirectories,
        AdvancedMode advancedMode)
    {
        ArgumentNullException.ThrowIfNull(availableDirectories);
        var directorySnapshot = availableDirectories.ToArray();

        if (!_dispatcher.CheckAccess())
        {
            // A single posted action prevents observers from seeing fields from different Game Context snapshots.
            _dispatcher.Post(() => ApplyGameContextProjectionCore(
                selectedGame,
                gameDirectory,
                directorySnapshot,
                advancedMode));
            return;
        }

        ApplyGameContextProjectionCore(selectedGame, gameDirectory, directorySnapshot, advancedMode);
    }

    /// <summary>
    ///     Applies a materialized Game Context snapshot and raises notifications only after every field is current.
    /// </summary>
    /// <param name="selectedGame">The selected GameRelease, or null when no release is selected.</param>
    /// <param name="gameDirectory">The selected domain directory, or null when the context is incomplete.</param>
    /// <param name="availableDirectories">The complete ordered available-directory snapshot.</param>
    /// <param name="advancedMode">The authoritative Advanced Mode value.</param>
    private void ApplyGameContextProjectionCore(
        GameRelease? selectedGame,
        string? gameDirectory,
        IReadOnlyList<string> availableDirectories,
        AdvancedMode advancedMode)
    {
        var presentationDirectory = gameDirectory ?? string.Empty;
        var presentationSelectedDetectedDirectory =
            !string.IsNullOrEmpty(gameDirectory) &&
            availableDirectories.Contains(gameDirectory, StringComparer.Ordinal)
                ? gameDirectory
                : null;
        var presentationAdvancedMode = advancedMode == Services.AdvancedMode.On;
        var selectedGameChanged = SelectedGame != selectedGame;
        var gameDirectoryChanged = !string.Equals(GameDirectory, presentationDirectory, StringComparison.Ordinal);
        var selectedDetectedDirectoryChanged = !string.Equals(
            SelectedDetectedDirectory,
            presentationSelectedDetectedDirectory,
            StringComparison.Ordinal);
        var availableDirectoriesChanged = !_detectedDirectories.SequenceEqual(availableDirectories);
        var advancedModeChanged = AdvancedMode != presentationAdvancedMode;

        // Update every backing value before mutating DetectedDirectories or raising notifications so both
        // CollectionChanged and PropertyChanged observers always read one complete snapshot.
        SelectedGame = selectedGame;
        GameDirectory = presentationDirectory;
        SelectedDetectedDirectory = presentationSelectedDetectedDirectory;
        AdvancedMode = presentationAdvancedMode;

        if (availableDirectoriesChanged)
        {
            _detectedDirectories.Clear();
            foreach (var availableDirectory in availableDirectories)
            {
                _detectedDirectories.Add(availableDirectory);
            }
        }

        if (selectedGameChanged)
        {
            OnPropertyChanged(nameof(SelectedGame));
        }

        if (gameDirectoryChanged)
        {
            OnPropertyChanged(nameof(GameDirectory));
        }

        // Re-notify after repopulation when a non-null selection survived so bound dropdowns (such as Avalonia's
        // ComboBox) restore SelectedItem after the ItemsSource Reset clears it.
        if (selectedDetectedDirectoryChanged || (availableDirectoriesChanged && SelectedDetectedDirectory is not null))
        {
            OnPropertyChanged(nameof(SelectedDetectedDirectory));
        }

        if (advancedModeChanged)
        {
            OnPropertyChanged(nameof(AdvancedMode));
        }
    }

    /// <summary>
    ///     Projects a Confirmed Plugin List snapshot through the dispatcher that owns this ViewModel.
    /// </summary>
    /// <param name="confirmed">
    ///     The immutable Confirmed Plugin List to project, or <see langword="null" /> when no Confirmed Plugin List is
    ///     displayed.
    /// </param>
    /// <remarks>
    ///     When the projected membership version and ordered Plugin names already match <paramref name="confirmed" />,
    ///     selection changes update existing <see cref="PluginListItem" /> instances in place without rebuilding
    ///     <see cref="FilteredPlugins" />. Otherwise, projected items are rebuilt,
    ///     <see cref="ProjectedMembershipVersion" /> is updated, and the active <see cref="PluginFilter" /> is
    ///     reapplied.
    /// </remarks>
    internal void ApplyPluginProjection(ConfirmedPluginList? confirmed)
    {
        if (!_dispatcher.CheckAccess())
        {
            // ConfirmedPluginList is immutable, so posting it directly requires no defensive copy.
            _dispatcher.Post(() => ApplyPluginProjectionCore(confirmed));
            return;
        }

        ApplyPluginProjectionCore(confirmed);
    }

    /// <summary>
    ///     Applies one Confirmed Plugin List snapshot on the UI thread, mutating selection in place when membership
    ///     and version match or rebuilding projected items and reapplying the active filter otherwise.
    /// </summary>
    /// <param name="confirmed">
    ///     The immutable Confirmed Plugin List to project, or <see langword="null" /> when no Confirmed Plugin List is
    ///     displayed.
    /// </param>
    private void ApplyPluginProjectionCore(ConfirmedPluginList? confirmed)
    {
        if (confirmed is null)
        {
            ProjectedMembershipVersion = null;
            _plugins.Clear();
            ApplyFilter();
            return;
        }

        var selectedNames = new HashSet<string>(confirmed.SelectedPluginNames, StringComparer.OrdinalIgnoreCase);
        if (ProjectionMatches(confirmed))
        {
            foreach (var projected in _plugins)
            {
                projected.IsSelected = selectedNames.Contains(projected.Name);
            }

            return;
        }

        ProjectedMembershipVersion = confirmed.MembershipVersion;
        _plugins.Clear();
        _plugins.EnsureCapacity(confirmed.Entries.Length);
        foreach (var entry in confirmed.Entries)
        {
            _plugins.Add(new PluginListItem
            {
                Name = entry.Name,
                IsSelected = selectedNames.Contains(entry.Name),
                MembershipVersion = confirmed.MembershipVersion
            });
        }

        ApplyFilter();
    }

    /// <summary>
    ///     Tests whether the current projection represents the same ordered membership and version.
    /// </summary>
    /// <param name="confirmed">The confirmed membership being projected.</param>
    /// <returns>
    ///     <see langword="true" /> when <see cref="ProjectedMembershipVersion" /> matches
    ///     <paramref name="confirmed" />'s version and the current items match its entries in order, so only projected
    ///     selection can differ.
    /// </returns>
    /// <remarks>
    ///     The recorded version is compared first because the items alone cannot identify an empty membership: with zero
    ///     items the per-item check never runs, and an empty-to-empty refresh would otherwise leave the recorded version
    ///     stale.
    /// </remarks>
    private bool ProjectionMatches(ConfirmedPluginList confirmed)
    {
        if (ProjectedMembershipVersion != confirmed.MembershipVersion ||
            _plugins.Count != confirmed.Entries.Length)
        {
            return false;
        }

        for (var index = 0; index < confirmed.Entries.Length; index++)
        {
            var projected = _plugins[index];
            if (projected.MembershipVersion != confirmed.MembershipVersion ||
                !string.Equals(projected.Name, confirmed.Entries[index].Name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private void OnErrorMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasErrorMessages));
    }

    private void OnInformationMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasInformationMessages));
    }

    private void OnWarningMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasWarningMessages));
    }

    partial void OnPluginFilterChanged(string value)
    {
        // Applied on every keystroke with no delay path behind it: ApplyFilter reconciles the existing collection in
        // place rather than rebuilding it, so the per-change cost does not justify a timer and the cancellation source
        // one would own.
        ApplyFilter();
    }

    /// <summary>
    ///     Reconciles visible Plugin items in authoritative projection order without replacing surviving item instances,
    ///     re-running if <see cref="PluginFilter" /> or projected membership changes re-entrantly during notification.
    /// </summary>
    private void ApplyFilter()
    {
        // Ensure filter reconciliation and its dirty flags remain strictly UI-thread-affine.
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.Post(ApplyFilter);
            return;
        }

        // Mark dirty before checking re-entry so a re-entrant filter or projection update while reconciling triggers
        // another pass against the latest PluginFilter and projected items instead of being dropped.
        _filterDirty = true;
        if (_isApplyingFilter)
        {
            return;
        }

        _isApplyingFilter = true;
        try
        {
            while (_filterDirty)
            {
                _filterDirty = false;
                ReconcileFilteredPlugins(PluginFilter);
            }
        }
        finally
        {
            _filterDirty = false;
            _isApplyingFilter = false;
        }
    }

    /// <summary>
    ///     Reconciles <see cref="_filteredPlugins" /> in place against <see cref="_plugins" /> and
    ///     <paramref name="pluginFilter" /> without replacing surviving item instances.
    /// </summary>
    /// <param name="pluginFilter">The case-insensitive Plugin-name fragment to display.</param>
    private void ReconcileFilteredPlugins(string pluginFilter)
    {
        // Reconcile the existing collection in Plugin List order so filtering preserves item identity and selection.
        var filtered = string.IsNullOrWhiteSpace(pluginFilter)
            ? _plugins.ToList()
            : _plugins.Where(p => p.Name.Contains(pluginFilter, StringComparison.OrdinalIgnoreCase)).ToList();

        var filteredSet = new HashSet<PluginListItem>(filtered);
        for (var index = _filteredPlugins.Count - 1; index >= 0; index--)
        {
            if (!filteredSet.Contains(_filteredPlugins[index]))
            {
                _filteredPlugins.RemoveAt(index);
                if (_filterDirty)
                {
                    return;
                }
            }
        }

        for (var index = 0; index < filtered.Count; index++)
        {
            var item = filtered[index];
            if (index < _filteredPlugins.Count && ReferenceEquals(_filteredPlugins[index], item))
            {
                continue;
            }

            // Insertions also repair order changes; any displaced duplicate is trimmed from the tail below.
            _filteredPlugins.Insert(index, item);
            if (_filterDirty)
            {
                return;
            }
        }

        while (_filteredPlugins.Count > filtered.Count)
        {
            _filteredPlugins.RemoveAt(_filteredPlugins.Count - 1);
            if (_filterDirty)
            {
                return;
            }
        }
    }

    /// <summary>
    ///     Appends one message to a Message List, keeping only the most recent <see cref="MaxMessagesPerList" />.
    /// </summary>
    /// <param name="list">The Message List the message belongs to.</param>
    /// <param name="message">The text the user reads.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="list" /> is not a defined Message List.</exception>
    /// <remarks>
    ///     <para>
    ///         Every writer appends through here, so appending has one dispatch rule and one cap (ADR-0014). A call made
    ///         off the dispatcher's thread is posted to it rather than applied in place.
    ///     </para>
    ///     <para>
    ///         There is deliberately no lock. Every Message List mutation, this one and
    ///         <see cref="ClearMessageLists" />, is posted to the dispatcher before it touches a list, so all
    ///         of them run on the dispatcher's one thread, one after another. A lock taken after that post could never
    ///         be contended, and would only suggest a threading model the lists do not have.
    ///     </para>
    /// </remarks>
    internal void AddMessage(MessageList list, string message)
    {
        // Validated before dispatch so an off-thread caller is refused where it made the mistake, not by a posted
        // action failing later on the UI thread.
        if (!Enum.IsDefined(list))
        {
            throw new ArgumentOutOfRangeException(nameof(list), list, "Unsupported Message List.");
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.Post(() => AddMessage(list, message));
            return;
        }

        var messages = MessagesFor(list);
        messages.Add(message);

        if (messages.Count > MaxMessagesPerList)
        {
            messages.RemoveAt(0);
        }
    }

    /// <summary>
    ///     Starts the Message Lists over: clears errors, warnings, and information.
    /// </summary>
    /// <remarks>
    ///     This names what happens, not when. Processing Run Control decides when: on every press of the run button
    ///     that does not cancel a run, including a refused one (ADR-0012, ADR-0014). Information is cleared with the
    ///     other two lists so the user reads only what the new press produced, and earlier runs' completion lines,
    ///     plans, and Game Context notices cannot pile up (#95). It follows the same dispatch rule as
    ///     <see cref="AddMessage" />, so a clear and an append can never interleave on two threads.
    /// </remarks>
    internal void ClearMessageLists()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.Post(ClearMessageLists);
            return;
        }

        _errorMessages.Clear();
        _warningMessages.Clear();
        _informationMessages.Clear();
    }

    /// <summary>
    ///     Resolves a Message List to the collection that shows it.
    /// </summary>
    /// <param name="list">A defined Message List; <see cref="AddMessage" /> has already refused any other value.</param>
    /// <returns>The private, writable collection behind that list.</returns>
    private ObservableCollection<string> MessagesFor(MessageList list)
    {
        return list switch
        {
            MessageList.Error => _errorMessages,
            MessageList.Warning => _warningMessages,
            MessageList.Information => _informationMessages,
            _ => throw new UnreachableException($"AddMessage admitted an undefined Message List: {list}.")
        };
    }

    /// <summary>
    ///     Orders and coalesces mixed-thread updates for one Workflow Activity projection onto the UI dispatcher.
    /// </summary>
    /// <remarks>
    ///     Posting a captured projection per off-thread call lets an older worker post run after a newer inline
    ///     UI-thread write such as cancellation or idle hand-back, overwriting it (#60). Assigning a monotonic sequence
    ///     under one lock and draining only the latest unapplied snapshot preserves strict recency across threads while
    ///     collapsing rapid off-thread bursts into a single posted UI update.
    /// </remarks>
    private sealed class ActivityProjectionChannel
    {
        private readonly Action<ActivityProjection> _apply;
        private readonly IThreadDispatcher _dispatcher;
        private readonly Action _drainAction;
        private readonly Lock _lock = new();
        private long _appliedSequence;
        private bool _drainScheduled;
        private ActivityProjection _latestProjection = ActivityProjection.None;
        private long _latestSequence;

        /// <summary>
        ///     Creates a monotonic latest-state channel for one Workflow Activity slot.
        /// </summary>
        /// <param name="dispatcher">The dispatcher that owns the ViewModel's UI thread.</param>
        /// <param name="apply">Applies one complete projection snapshot on the UI thread.</param>
        public ActivityProjectionChannel(
            IThreadDispatcher dispatcher,
            Action<ActivityProjection> apply)
        {
            _dispatcher = dispatcher;
            _apply = apply;
            _drainAction = Drain;
        }

        /// <summary>
        ///     Records <paramref name="projection" /> as the latest value and either applies it immediately on the UI
        ///     thread or ensures one drain is queued on <see cref="_dispatcher" />.
        /// </summary>
        /// <param name="projection">The complete rendered activity snapshot to project.</param>
        public void Project(ActivityProjection projection)
        {
            if (_dispatcher.CheckAccess())
            {
                // Advance both latest and applied sequences before raising notifications, so a re-entrant UI-thread
                // update sees this sequence and advances past it, and any earlier queued worker drain becomes a no-op.
                lock (_lock)
                {
                    _latestSequence++;
                    _latestProjection = projection;
                    _appliedSequence = _latestSequence;
                }

                _apply(projection);
                return;
            }

            bool shouldPost;
            lock (_lock)
            {
                _latestSequence++;
                _latestProjection = projection;
                shouldPost = !_drainScheduled;
                if (shouldPost)
                {
                    _drainScheduled = true;
                }
            }

            if (shouldPost)
            {
                try
                {
                    // One posted action per burst, reading the latest snapshot when the UI thread runs it: an observer
                    // never pairs one activity's status with another's value, nor sees a superseded worker update.
                    _dispatcher.Post(_drainAction);
                }
                catch
                {
                    // Release the pending-drain flag if the dispatcher rejects the post so a later update can retry;
                    // at worst an already-queued drain runs as a harmless no-op because sequences are monotonic.
                    lock (_lock)
                    {
                        _drainScheduled = false;
                    }

                    throw;
                }
            }
        }

        /// <summary>
        ///     Applies the latest recorded projection on the UI thread unless a newer update has already been applied.
        /// </summary>
        private void Drain()
        {
            ActivityProjection projectionToApply;
            lock (_lock)
            {
                _drainScheduled = false;
                if (_latestSequence <= _appliedSequence)
                {
                    return;
                }

                _appliedSequence = _latestSequence;
                projectionToApply = _latestProjection;
            }

            _apply(projectionToApply);
        }
    }
}
