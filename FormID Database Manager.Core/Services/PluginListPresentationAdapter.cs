using FormID_Database_Manager.ViewModels;

namespace FormID_Database_Manager.Services;

/// <summary>
///     Projects authoritative Plugin List facts into Main Window presentation state on the UI dispatcher.
/// </summary>
internal sealed class PluginListPresentationAdapter : IDisposable
{
    private readonly IThreadDispatcher _dispatcher;
    private readonly Action _drainAction;
    private readonly Lock _gate = new();
    private readonly PluginList _pluginList;
    private readonly MainWindowViewModel _viewModel;
    private bool _disposed;
    private bool _drainScheduled;
    private bool _isProjecting;
    private long _lastPresentedActivityRevision = -1;
    private long _lastPresentedStateRevision = -1;

    /// <summary>
    ///     Subscribes one Main Window projection to a workflow-scoped Plugin List.
    /// </summary>
    /// <param name="pluginList">The authoritative source of immutable Plugin List facts.</param>
    /// <param name="viewModel">The presentation state updated by this adapter.</param>
    /// <param name="dispatcher">The dispatcher that owns all ViewModel mutation.</param>
    /// <exception cref="ArgumentNullException">Any dependency is null.</exception>
    public PluginListPresentationAdapter(
        PluginList pluginList,
        MainWindowViewModel viewModel,
        IThreadDispatcher dispatcher)
    {
        _pluginList = pluginList ?? throw new ArgumentNullException(nameof(pluginList));
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _drainAction = DrainPostedProjection;

        _pluginList.Changed += OnPluginListChanged;
        try
        {
            ScheduleOrProject();
        }
        catch
        {
            // Detach and retire if initial projection or scheduling fails so a failed construction leaks no listener.
            Dispose();
            throw;
        }
    }

    /// <summary>
    ///     Unsubscribes this projection and prevents already-queued callbacks from changing presentation state.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pluginList.Changed -= OnPluginListChanged;
        }
    }

    private void OnPluginListChanged(object? sender, EventArgs eventArgs)
    {
        ScheduleOrProject();
    }

    /// <summary>
    ///     Projects immediately on the UI thread or coalesces off-thread signals into one posted UI drain.
    /// </summary>
    private void ScheduleOrProject()
    {
        if (_dispatcher.CheckAccess())
        {
            DrainOnUiThread(clearDrainScheduled: false);
            return;
        }

        lock (_gate)
        {
            if (_disposed || _drainScheduled)
            {
                return;
            }

            _drainScheduled = true;
        }

        try
        {
            // Coalesce off-thread bursts into one posted UI drain; Changed is signal-only so the drain reads
            // PluginList.Current when it runs on the UI thread.
            _dispatcher.Post(_drainAction);
        }
        catch
        {
            // Clear the scheduled-drain flag if Post fails so subsequent off-thread signals can retry; at worst an
            // already-queued drain runs as a harmless no-op because state revisions are monotonic.
            lock (_gate)
            {
                _drainScheduled = false;
            }

            throw;
        }
    }

    private void DrainPostedProjection()
    {
        DrainOnUiThread(clearDrainScheduled: true);
    }

    /// <summary>
    ///     Iteratively drains unpublished state revisions on the UI thread without holding <see cref="_gate" /> across
    ///     ViewModel writes.
    /// </summary>
    /// <param name="clearDrainScheduled">
    ///     <see langword="true" /> when invoked from a posted off-thread drain callback so a concurrent off-thread
    ///     update can schedule a follow-up drain; <see langword="false" /> for inline UI-thread calls.
    /// </param>
    private void DrainOnUiThread(bool clearDrainScheduled)
    {
        lock (_gate)
        {
            if (clearDrainScheduled)
            {
                // Clear before reading PluginList.Current so an off-thread Changed racing drain exit schedules a
                // fresh drain instead of being lost.
                _drainScheduled = false;
            }

            // Re-entrant UI-thread Changed notifications (or a posted drain landing during an inline drain) return
            // immediately and are picked up by the active outer loop after the current snapshot finishes.
            if (_disposed || _isProjecting)
            {
                return;
            }

            _isProjecting = true;
        }

        try
        {
            while (true)
            {
                PluginListState state;
                bool hasNewActivity;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    state = _pluginList.Current;
                    if (state.StateRevision <= _lastPresentedStateRevision)
                    {
                        return;
                    }

                    hasNewActivity = state.ActivityRevision > _lastPresentedActivityRevision;
                }

                // Release _gate before mutating the ViewModel so notifications cannot recurse under a re-entrant lock,
                // interleave membership/activity from different revisions, or regress presented revisions on unwind.
                _viewModel.ApplyPluginProjection(state.Confirmed);
                if (hasNewActivity)
                {
                    // Re-check disposal under _gate before writing scan Workflow Activity or Message Lists so a
                    // Dispose() triggered during membership projection halts presentation immediately.
                    if (IsDisposed())
                    {
                        return;
                    }

                    ProjectActivity(state);
                }

                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    // Commit presented revisions only after both membership and activity projection succeed.
                    _lastPresentedStateRevision = state.StateRevision;
                    if (hasNewActivity)
                    {
                        _lastPresentedActivityRevision = state.ActivityRevision;
                    }
                }
            }
        }
        finally
        {
            // Always clear the active-projection flag so a throwing ViewModel listener never wedges future drains.
            lock (_gate)
            {
                _isProjecting = false;
            }
        }
    }

    /// <summary>
    ///     Maps one new concrete Plugin List state occurrence to existing Main Window progress and terminal presentation.
    /// </summary>
    /// <param name="state">The concrete activity occurrence and its optional confirmation.</param>
    /// <remarks>
    ///     Scan activity is the one Workflow Activity fact this module writes, and it is the only module that writes it.
    ///     A Processing Run's activity is projected separately by the User Workflow, so a scan report can no longer
    ///     overwrite a run's progress; the ViewModel's precedence rule decides which of the two the user sees.
    /// </remarks>
    private void ProjectActivity(PluginListState state)
    {
        switch (state)
        {
            case PluginListNoSourceState:
            case PluginListCancelledState:
            case PluginListFaultedState:
                // Callers report unexpected exceptions; these message-free terminal facts only clear transient scanning UI.
                ClearScanningState();
                return;

            case PluginListRefreshingState refreshing:
                // This module renders its own scanning wording: the counts and their phrasing are Plugin List
                // detail that nothing outside here knows how to say.
                if (refreshing.ScannedCount == 0 || refreshing.TotalCount == 0)
                {
                    _viewModel.ApplyScanActivityProjection(new ActivityProjection(true, "Scanning plugins...", 0));
                    return;
                }

                _viewModel.ApplyScanActivityProjection(new ActivityProjection(
                    true,
                    $"Scanning plugins... ({refreshing.ScannedCount}/{refreshing.TotalCount})",
                    (double)refreshing.ScannedCount / refreshing.TotalCount * 100));
                return;

            case PluginListReadyState ready:
                ClearScanningState();
                if (IsDisposed())
                {
                    return;
                }

                var pluginLabel = ready.Confirmed.AdvancedMode == AdvancedMode.On
                    ? "plugins"
                    : "non-base game plugins";
                _viewModel.AddMessage(
                    MessageList.Information,
                    $"Loaded {ready.Confirmed.Entries.Length} {pluginLabel}");
                return;

            case PluginListFailedState failed:
                ClearScanningState();
                if (IsDisposed())
                {
                    return;
                }

                var message = string.IsNullOrWhiteSpace(failed.ErrorMessage)
                    ? "Unknown error"
                    : failed.ErrorMessage;
                _viewModel.AddMessage(MessageList.Error, $"Failed to load plugins: {message}");
                if (IsDisposed())
                {
                    return;
                }

                _viewModel.AddMessage(MessageList.Error, "Ensure you selected the correct game Data directory");
                return;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(state),
                    state,
                    "Unsupported Plugin List presentation state.");
        }
    }

    private bool IsDisposed()
    {
        lock (_gate)
        {
            return _disposed;
        }
    }

    private void ClearScanningState()
    {
        _viewModel.ApplyScanActivityProjection(ActivityProjection.None);
    }
}
