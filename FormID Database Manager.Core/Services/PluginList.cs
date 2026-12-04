using System.Collections.Immutable;
using Mutagen.Bethesda;

namespace FormID_Database_Manager.Services;

/// <summary>
///     Owns immutable Plugin List source, membership, selection, and UI-neutral current state.
/// </summary>
internal sealed class PluginList : IDisposable
{
    private readonly IGameLoadOrders _gameLoadOrders;
    private readonly object _gate = new();
    private RefreshOperation? _activeRefresh;
    private long _activityRevision;
    private AdvancedMode _advancedMode = AdvancedMode.Off;
    private PluginListState _current = new PluginListNoSourceState(0, 0);
    private int _disposed;
    private long _membershipVersion;
    private long _refreshGeneration;
    // Deduplicated, discovery-ordered unfiltered Plugin names for the current Plugin List Source; retained 1:1 with
    // _current.Confirmed so Advanced Mode toggles re-project in memory without touching disk.
    private ImmutableArray<string>? _retainedDiscoveredNames;
    private long _stateRevision;

    /// <summary>
    ///     Creates a workflow-scoped Plugin List over the highest Game Load Orders seam.
    /// </summary>
    /// <param name="gameLoadOrders">The module that supplies ordered, available Plugin names.</param>
    /// <exception cref="ArgumentNullException"><paramref name="gameLoadOrders" /> is null.</exception>
    /// <remarks>
    ///     Base Plugin rules are not a dependency: they come from the <see cref="SupportedGameReleases" /> constant
    ///     table, so a change to game detection cannot affect Plugin List membership (ADR-0002, ADR-0003).
    /// </remarks>
    public PluginList(IGameLoadOrders gameLoadOrders)
    {
        _gameLoadOrders = gameLoadOrders ?? throw new ArgumentNullException(nameof(gameLoadOrders));
    }

    /// <summary>
    ///     Gets the latest immutable Plugin List state.
    /// </summary>
    public PluginListState Current => Volatile.Read(ref _current);

    /// <summary>
    ///     Releases this workflow-scoped Plugin List. Disposal is idempotent.
    /// </summary>
    /// <exception cref="AggregateException">A registered refresh cancellation callback throws.</exception>
    /// <remarks>Disposal prevents subsequent state publication but does not block waiting for synchronous discovery work.</remarks>
    public void Dispose()
    {
        RefreshOperation? retired;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            Volatile.Write(ref _disposed, 1);
            retired = _activeRefresh;
            _activeRefresh = null;
            _refreshGeneration++;
            _retainedDiscoveredNames = null;
        }

        // Disposal only retires work; it deliberately does not publish another state during workflow shutdown.
        retired?.Retire();
    }

    /// <summary>
    ///     Signals that consumers should read <see cref="Current" /> again.
    /// </summary>
    /// <remarks>Handlers run synchronously on the thread that publishes state; the event carries no state snapshot.</remarks>
    public event EventHandler? Changed;

    /// <summary>
    ///     Loads and confirms a Plugin List from a normalized source, projecting it with the current Advanced Mode.
    /// </summary>
    /// <param name="source">
    ///     The Plugin List Source whose GameRelease load order and base Plugin rules apply. The caller builds it with
    ///     <see cref="PluginListSource.Create" />, so the Plugin List never validates a directory itself.
    /// </param>
    /// <param name="cancellationToken">Cancels the caller's discovery request.</param>
    /// <returns>A task that completes when discovery reaches its terminal state.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source" /> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Discovery returns an unsupported result.</exception>
    /// <exception cref="OperationCanceledException">
    ///     <paramref name="cancellationToken" /> is cancelled, or discovery propagates an unexpected cancellation. Caller
    ///     cancellation activity is published only while this refresh is current.
    /// </exception>
    /// <exception cref="AggregateException">
    ///     A cancellation callback throws while retiring the previous active refresh.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The Plugin List has been disposed.</exception>
    /// <remarks>
    ///     Discovery may run off the caller thread. State signals are synchronous on whichever thread publishes each fact.
    ///     Programming and fatal discovery failures propagate unchanged. Changing Advanced Mode while discovery is in
    ///     flight does not cancel this refresh; completion projects with the latest mode held under the publication gate.
    /// </remarks>
    public async Task RefreshAsync(
        PluginListSource source,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        // Rejected before BeginRefresh: a null source would otherwise take over the active generation and then fail
        // inside the gate, silently orphaning the refresh it replaced.
        ArgumentNullException.ThrowIfNull(source);

        var operation = BeginRefresh(source);

        try
        {
            using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                operation.RetirementToken);
            var progress = new DiscoveryProgress(this, operation);
            var result = await _gameLoadOrders
                .DiscoverAvailablePluginsAsync(
                    source.GameRelease,
                    source.DataDirectory,
                    progress,
                    linkedCancellation.Token)
                .ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            // A non-cooperative discovery adapter can finish after retirement; its result is intentionally ignored.
            if (!IsCurrent(operation))
            {
                return;
            }

            switch (result)
            {
                case AvailablePluginsDiscovered completed:
                    PublishCompleted(operation, completed.PluginNames);
                    return;

                case GameLoadOrderLocalAccessFailure failed:
                    PublishFailure(operation, failed.ErrorMessage);
                    return;

                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(result),
                        result,
                        "Unsupported Plugin List discovery result.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            PublishCancellation(operation);
            // Caller cancellation always remains exceptional, but only a still-current refresh publishes its activity.
            throw;
        }
        catch (OperationCanceledException) when (!IsCurrent(operation))
        {
            // Supersession, invalidation, and disposal alone are routine retirement, not user-visible cancellation.
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            try
            {
                PublishFault(operation);
            }
            catch
            {
                // Discovery remains the primary failure; terminal notification is best-effort while unwinding.
            }

            // Unexpected failures remain exceptional; this terminal fact only releases source-aware presentation state.
            throw;
        }
        finally
        {
            FinishRefresh(operation);
            operation.Dispose();
        }
    }

    /// <summary>
    ///     Updates Advanced Mode synchronously, re-projecting any retained confirmed membership in memory without
    ///     cancelling or starting disk discovery.
    /// </summary>
    /// <param name="advancedMode">Whether Base Game Plugins are included in the projected Plugin List.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="advancedMode" /> is undefined.</exception>
    /// <exception cref="ObjectDisposedException">The Plugin List has been disposed.</exception>
    /// <remarks>
    ///     <para>
    ///         When a Confirmed Plugin List is present (in any sourced state variant), changing Advanced Mode projects
    ///         the retained unfiltered discovery against <see cref="SupportedGameReleases" />, advances
    ///         <see cref="ConfirmedPluginList.MembershipVersion" /> and <see cref="PluginListState.StateRevision" />,
    ///         and preserves <see cref="PluginListState.ActivityRevision" /> and the current state variant so
    ///         presentation updates silently with no scan activity or duplicate loaded message (ADR-0009).
    ///     </para>
    ///     <para>
    ///         Turning Advanced Mode off drops any selected Base Game Plugins while preserving non-base selections in
    ///         discovery order and casing, keeping <see cref="ConfirmedPluginList.SelectedPluginNames" /> the single
    ///         truth for selection. When no confirmed membership is present, the new mode is stored for future
    ///         completions without publishing a state revision.
    ///     </para>
    /// </remarks>
    public void SetAdvancedMode(AdvancedMode advancedMode)
    {
        ThrowIfDisposed();
        if (!Enum.IsDefined(advancedMode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(advancedMode),
                advancedMode,
                "Unsupported Advanced Mode value.");
        }

        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_advancedMode == advancedMode)
            {
                return;
            }

            _advancedMode = advancedMode;
            var confirmed = _current.Confirmed;
            if (confirmed is null)
            {
                return;
            }

            var retainedDiscoveredNames = _retainedDiscoveredNames
                ?? throw new InvalidOperationException(
                    "Confirmed Plugin List is missing its retained unfiltered discovery.");
            var projectedEntries = ProjectEntries(
                confirmed.Source.GameRelease,
                retainedDiscoveredNames,
                advancedMode);
            // Reconciling against the newly projected entries drops selected Base Game Plugins on Off while keeping
            // non-base selections in discovery order and casing.
            var previouslySelected = new HashSet<string>(
                confirmed.SelectedPluginNames,
                StringComparer.OrdinalIgnoreCase);
            var selectedNames = MaterializeSelectedPluginNames(projectedEntries, previouslySelected);
            var membershipVersion = ++_membershipVersion;
            var updatedConfirmed = new ConfirmedPluginList(
                membershipVersion,
                confirmed.Source,
                advancedMode,
                projectedEntries,
                selectedNames);
            changed = PublishConfirmedLocked(updatedConfirmed);
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Invalidates any confirmed membership and returns the module to no-source activity.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The Plugin List has been disposed.</exception>
    /// <exception cref="AggregateException">A registered refresh cancellation callback throws.</exception>
    /// <remarks>
    ///     No-source state is published before retirement, and its change signal is raised even when retirement throws, so
    ///     a failed transition cannot leave stale membership visible.
    /// </remarks>
    public void Invalidate()
    {
        ThrowIfDisposed();
        RefreshOperation? retired;
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            retired = _activeRefresh;
            _activeRefresh = null;
            _refreshGeneration++;
            _retainedDiscoveredNames = null;
            changed = PublishActivityLocked((stateRevision, activityRevision) =>
                new PluginListNoSourceState(stateRevision, activityRevision));
        }

        try
        {
            // Removing the active generation before cancellation prevents non-cooperative work from republishing stale facts.
            retired?.Retire();
        }
        catch
        {
            try
            {
                // No-source state is already authoritative, so presentation must be signalled even while a retirement
                // callback failure unwinds; otherwise the transition leaves stale membership and scanning state visible.
                changed?.Invoke(this, EventArgs.Empty);
            }
            catch
            {
                // The retirement failure remains primary; the invalidation signal is best-effort while unwinding.
            }

            throw;
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Accepts selection intent through the stable Plugin List boundary.
    /// </summary>
    /// <param name="intent">The desired individual or whole-list selection state.</param>
    /// <exception cref="ArgumentNullException"><paramref name="intent" /> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="intent" /> has an unsupported concrete type.</exception>
    /// <exception cref="ObjectDisposedException">The Plugin List has been disposed.</exception>
    /// <remarks>
    ///     Rejected and already-satisfied intent does not publish another state revision. Published selected names retain
    ///     confirmed Plugin List order and discovery casing.
    /// </remarks>
    public void Apply(PluginSelectionIntent intent)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(intent);

        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            var confirmed = _current.Confirmed;
            if (confirmed is null || confirmed.MembershipVersion != intent.MembershipVersion)
            {
                return;
            }

            if (intent is PluginSelectionForAllIntent)
            {
                var selectionIsSatisfied = intent.IsSelected
                    ? confirmed.SelectedPluginNames.Length == confirmed.Entries.Length
                    : confirmed.SelectedPluginNames.IsEmpty;
                if (selectionIsSatisfied)
                {
                    return;
                }

                var completeSelection = ImmutableArray<string>.Empty;
                if (intent.IsSelected)
                {
                    var completeSelectionBuilder = ImmutableArray.CreateBuilder<string>(confirmed.Entries.Length);
                    foreach (var entry in confirmed.Entries)
                    {
                        completeSelectionBuilder.Add(entry.Name);
                    }

                    completeSelection = completeSelectionBuilder.ToImmutable();
                }

                changed = PublishConfirmedLocked(
                    confirmed with { SelectedPluginNames = completeSelection });
            }
            else if (intent is PluginSelectionByNameIntent individualIntent)
            {
                string? confirmedName = null;
                foreach (var entry in confirmed.Entries)
                {
                    if (string.Equals(entry.Name, individualIntent.PluginName, StringComparison.OrdinalIgnoreCase))
                    {
                        confirmedName = entry.Name;
                        break;
                    }
                }

                if (confirmedName is null)
                {
                    return;
                }

                var selectedNames =
                    new HashSet<string>(confirmed.SelectedPluginNames, StringComparer.OrdinalIgnoreCase);
                if (selectedNames.Contains(confirmedName) == intent.IsSelected)
                {
                    return;
                }

                if (intent.IsSelected)
                {
                    selectedNames.Add(confirmedName);
                }
                else
                {
                    selectedNames.Remove(confirmedName);
                }

                changed = PublishConfirmedLocked(
                    confirmed with
                    {
                        SelectedPluginNames = MaterializeSelectedPluginNames(confirmed.Entries, selectedNames)
                    });
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(intent), intent, "Unsupported Plugin selection intent.");
            }
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Installs the next refresh generation and synchronously exposes its source-aware refreshing state.
    /// </summary>
    /// <param name="source">The normalized Plugin List Source being refreshed.</param>
    /// <returns>The operation identity and retirement lifetime for the new refresh.</returns>
    private RefreshOperation BeginRefresh(PluginListSource source)
    {
        RefreshOperation? retired;
        RefreshOperation operation;
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            operation = new RefreshOperation(++_refreshGeneration, source);
            retired = _activeRefresh;
            _activeRefresh = operation;

            var currentConfirmed = _current.Confirmed;
            // The last confirmed membership remains coherent only when the normalized Plugin List Source is unchanged.
            var retainedConfirmed = currentConfirmed?.Source == source ? currentConfirmed : null;
            if (retainedConfirmed is null)
            {
                _retainedDiscoveredNames = null;
            }
            changed = PublishActivityLocked((stateRevision, activityRevision) =>
                new PluginListRefreshingState(
                    stateRevision,
                    activityRevision,
                    source,
                    retainedConfirmed,
                    0,
                    0));
        }

        try
        {
            // The generation changes before cancellation so late callbacks cannot win even when discovery ignores its token.
            retired?.Retire();
            changed?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            try
            {
                PublishFault(operation);
            }
            catch
            {
                // The begin-refresh failure remains primary; terminal notification is best-effort while unwinding.
            }

            FinishRefresh(operation);
            // The replacement token has not escaped BeginRefresh, so this retirement cannot run discovery callbacks.
            operation.Retire();
            operation.Dispose();
            throw;
        }

        return operation;
    }

    /// <summary>
    ///     Validates and deduplicates discovered names, then retains them and projects a new immutable confirmed
    ///     membership under the latest Advanced Mode when still current.
    /// </summary>
    /// <param name="operation">The refresh generation that produced the discovery result.</param>
    /// <param name="discoveredNames">Ordered available names reported by discovery.</param>
    private void PublishCompleted(
        RefreshOperation operation,
        ImmutableArray<string> discoveredNames)
    {
        if (!IsCurrent(operation))
        {
            return;
        }

        // Validate and deduplicate outside the gate; Base Game Plugin projection runs inside the gate so it reads
        // _advancedMode atomically with any concurrent SetAdvancedMode call.
        var deduplicatedNames = DeduplicateDiscoveredNames(discoveredNames);

        EventHandler? changed;
        lock (_gate)
        {
            if (!IsCurrentLocked(operation))
            {
                return;
            }

            var advancedMode = _advancedMode;
            var confirmedEntries = ProjectEntries(operation.Source.GameRelease, deduplicatedNames, advancedMode);
            var selectedNames = ImmutableArray<string>.Empty;
            // Reconcile under the publication gate so selection applied during discovery participates in this commit.
            var previousConfirmed = _current.Confirmed;
            if (previousConfirmed?.Source == operation.Source)
            {
                var previouslySelected = new HashSet<string>(
                    previousConfirmed.SelectedPluginNames,
                    StringComparer.OrdinalIgnoreCase);
                selectedNames = MaterializeSelectedPluginNames(confirmedEntries, previouslySelected);
            }

            var membershipVersion = ++_membershipVersion;
            var confirmed = new ConfirmedPluginList(
                membershipVersion,
                operation.Source,
                advancedMode,
                confirmedEntries,
                selectedNames);
            _retainedDiscoveredNames = deduplicatedNames;
            _activeRefresh = null;
            changed = PublishActivityLocked((stateRevision, activityRevision) =>
                new PluginListReadyState(stateRevision, activityRevision, confirmed));
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Validates and deduplicates discovered Plugin names case-insensitively while preserving discovery order and
    ///     first-occurrence casing.
    /// </summary>
    /// <param name="discoveredNames">Ordered available names reported by discovery.</param>
    /// <returns>The unfiltered, deduplicated Plugin names for retention.</returns>
    private static ImmutableArray<string> DeduplicateDiscoveredNames(ImmutableArray<string> discoveredNames)
    {
        var addedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deduplicated = ImmutableArray.CreateBuilder<string>(discoveredNames.Length);

        foreach (var pluginName in discoveredNames)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);
            // Discovery order is authoritative; the first case-insensitive occurrence owns position and casing.
            if (addedNames.Add(pluginName))
            {
                deduplicated.Add(pluginName);
            }
        }

        return deduplicated.ToImmutable();
    }

    /// <summary>
    ///     Projects deduplicated discovered Plugin names into visible Plugin List entries for one Advanced Mode.
    /// </summary>
    /// <param name="gameRelease">The GameRelease whose Base Game Plugin set applies.</param>
    /// <param name="discoveredNames">The unfiltered, deduplicated discovered Plugin names.</param>
    /// <param name="advancedMode">Whether Base Game Plugins are included in the projected entries.</param>
    /// <returns>The ordered visible Plugin entries for the requested mode.</returns>
    private static ImmutableArray<PluginListEntry> ProjectEntries(
        GameRelease gameRelease,
        ImmutableArray<string> discoveredNames,
        AdvancedMode advancedMode)
    {
        // The constant table is already immutable and case-insensitive, so it is read directly rather than copied.
        var basePlugins = SupportedGameReleases.ForRelease(gameRelease).BasePlugins;
        var entries = ImmutableArray.CreateBuilder<PluginListEntry>(discoveredNames.Length);

        foreach (var pluginName in discoveredNames)
        {
            if (advancedMode == AdvancedMode.Off && basePlugins.Contains(pluginName))
            {
                continue;
            }

            entries.Add(new PluginListEntry(pluginName));
        }

        return entries.ToImmutable();
    }

    /// <summary>
    ///     Materializes selected Plugin names in confirmed membership order and casing.
    /// </summary>
    /// <param name="entries">The immutable confirmed membership whose order and casing are authoritative.</param>
    /// <param name="selectedNames">The case-insensitive set identifying selected membership.</param>
    /// <returns>An immutable ordered snapshot containing only selected confirmed Plugin names.</returns>
    private static ImmutableArray<string> MaterializeSelectedPluginNames(
        ImmutableArray<PluginListEntry> entries,
        IReadOnlySet<string> selectedNames)
    {
        var orderedSelection = ImmutableArray.CreateBuilder<string>(entries.Length);
        foreach (var entry in entries)
        {
            if (selectedNames.Contains(entry.Name))
            {
                orderedSelection.Add(entry.Name);
            }
        }

        return orderedSelection.ToImmutable();
    }

    /// <summary>
    ///     Publishes one expected local discovery failure when its refresh generation is still current.
    /// </summary>
    /// <param name="operation">The refresh generation that produced the failure.</param>
    /// <param name="errorMessage">The UI-neutral local failure detail.</param>
    private void PublishFailure(RefreshOperation operation, string errorMessage)
    {
        PublishTerminal(
            operation,
            (stateRevision, activityRevision, retainedConfirmed) =>
                new PluginListFailedState(
                    stateRevision,
                    activityRevision,
                    operation.Source,
                    retainedConfirmed,
                    errorMessage));
    }

    /// <summary>
    ///     Publishes caller-requested cancellation when its refresh generation is still current.
    /// </summary>
    /// <param name="operation">The refresh generation cancelled by its caller.</param>
    private void PublishCancellation(RefreshOperation operation)
    {
        PublishTerminal(
            operation,
            (stateRevision, activityRevision, retainedConfirmed) =>
                new PluginListCancelledState(
                    stateRevision,
                    activityRevision,
                    operation.Source,
                    retainedConfirmed));
    }

    /// <summary>
    ///     Publishes an unexpected refresh fault while retaining only coherent same-source confirmation.
    /// </summary>
    /// <param name="operation">The refresh generation that faulted.</param>
    private void PublishFault(RefreshOperation operation)
    {
        PublishTerminal(
            operation,
            (stateRevision, activityRevision, retainedConfirmed) =>
                new PluginListFaultedState(
                    stateRevision,
                    activityRevision,
                    operation.Source,
                    retainedConfirmed));
    }

    /// <summary>
    ///     Publishes a non-success terminal activity while retaining only coherent same-source confirmation.
    /// </summary>
    /// <param name="operation">The refresh generation that produced the terminal activity.</param>
    /// <param name="createState">Creates the concrete terminal state with its retained confirmation.</param>
    private void PublishTerminal(
        RefreshOperation operation,
        Func<long, long, ConfirmedPluginList?, PluginListState> createState)
    {
        EventHandler? changed;
        lock (_gate)
        {
            if (!IsCurrentLocked(operation))
            {
                return;
            }

            var retainedConfirmed = _current.Confirmed?.Source == operation.Source ? _current.Confirmed : null;
            if (retainedConfirmed is null)
            {
                _retainedDiscoveredNames = null;
            }
            _activeRefresh = null;
            changed = PublishActivityLocked((stateRevision, activityRevision) =>
                createState(stateRevision, activityRevision, retainedConfirmed));
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Publishes raw discovery counts only while their refresh generation remains current.
    /// </summary>
    /// <param name="operation">The refresh generation whose discovery emitted the counts.</param>
    /// <param name="progress">The scanned and total count facts.</param>
    private void PublishProgress(RefreshOperation operation, GameLoadOrderDiscoveryProgress progress)
    {
        EventHandler? changed;
        lock (_gate)
        {
            if (!IsCurrentLocked(operation))
            {
                return;
            }

            var retainedConfirmed = _current.Confirmed;
            changed = PublishActivityLocked((stateRevision, activityRevision) =>
                new PluginListRefreshingState(
                    stateRevision,
                    activityRevision,
                    operation.Source,
                    retainedConfirmed,
                    progress.ScannedCount,
                    progress.TotalCount));
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Publishes one activity occurrence while the caller holds the publication gate.
    /// </summary>
    /// <param name="createState">Creates the concrete state for the next state and activity revisions.</param>
    /// <returns>The signal-only change handlers to invoke after releasing the gate.</returns>
    private EventHandler? PublishActivityLocked(Func<long, long, PluginListState> createState)
    {
        var nextStateRevision = _stateRevision + 1;
        var nextActivityRevision = _activityRevision + 1;
        var state = createState(nextStateRevision, nextActivityRevision);
        _stateRevision = nextStateRevision;
        _activityRevision = nextActivityRevision;
        Volatile.Write(ref _current, state);
        return Changed;
    }

    /// <summary>
    ///     Publishes an updated confirmed membership (selection or Advanced Mode projection) while preserving the
    ///     current state variant and activity occurrence revision.
    /// </summary>
    /// <param name="confirmed">The updated confirmed membership to publish.</param>
    /// <returns>The signal-only change handlers to invoke after releasing the gate.</returns>
    private EventHandler? PublishConfirmedLocked(ConfirmedPluginList confirmed)
    {
        var nextStateRevision = _stateRevision + 1;
        var current = _current;
        PluginListState state = current switch
        {
            PluginListRefreshingState refreshing => new PluginListRefreshingState(
                nextStateRevision,
                current.ActivityRevision,
                refreshing.Source,
                confirmed,
                refreshing.ScannedCount,
                refreshing.TotalCount),
            PluginListReadyState => new PluginListReadyState(
                nextStateRevision,
                current.ActivityRevision,
                confirmed),
            PluginListFailedState failed => new PluginListFailedState(
                nextStateRevision,
                current.ActivityRevision,
                failed.Source,
                confirmed,
                failed.ErrorMessage),
            PluginListCancelledState cancelled => new PluginListCancelledState(
                nextStateRevision,
                current.ActivityRevision,
                cancelled.Source,
                confirmed),
            PluginListFaultedState faulted => new PluginListFaultedState(
                nextStateRevision,
                current.ActivityRevision,
                faulted.Source,
                confirmed),
            PluginListNoSourceState => throw new InvalidOperationException(
                "No-source Plugin List state cannot publish confirmed membership."),
            _ => throw new ArgumentOutOfRangeException(
                nameof(current),
                current,
                "Unsupported Plugin List state for confirmed membership publication.")
        };
        _stateRevision = nextStateRevision;
        Volatile.Write(ref _current, state);
        return Changed;
    }

    /// <summary>
    ///     Reports whether an operation owns the newest live refresh generation.
    /// </summary>
    /// <param name="operation">The refresh operation whose ownership is tested.</param>
    /// <returns><see langword="true" /> when the module is live and the operation is its active generation.</returns>
    private bool IsCurrent(RefreshOperation operation)
    {
        lock (_gate)
        {
            return IsCurrentLocked(operation);
        }
    }

    /// <summary>
    ///     Tests live generation ownership while the caller holds the publication gate.
    /// </summary>
    /// <param name="operation">The refresh operation whose ownership is tested.</param>
    /// <returns><see langword="true" /> when the operation can still publish state.</returns>
    private bool IsCurrentLocked(RefreshOperation operation)
    {
        return Volatile.Read(ref _disposed) == 0 &&
               _activeRefresh?.Generation == operation.Generation;
    }

    /// <summary>
    ///     Releases active ownership when a refresh exits exceptionally without publishing a terminal fact.
    /// </summary>
    /// <param name="operation">The exiting refresh operation.</param>
    private void FinishRefresh(RefreshOperation operation)
    {
        lock (_gate)
        {
            if (_activeRefresh?.Generation == operation.Generation)
            {
                _activeRefresh = null;
            }
        }
    }

    /// <summary>
    ///     Rejects operations and state publication after the workflow-scoped module is disposed.
    /// </summary>
    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    private sealed class DiscoveryProgress(PluginList owner, RefreshOperation operation)
        : IProgress<GameLoadOrderDiscoveryProgress>
    {
        public void Report(GameLoadOrderDiscoveryProgress value)
        {
            owner.PublishProgress(operation, value);
        }
    }

    private sealed class RefreshOperation(
        long generation,
        PluginListSource source) : IDisposable
    {
        private readonly object _lifetimeGate = new();
        private readonly CancellationTokenSource _retirement = new();
        private RefreshLifetimeState _lifetimeState;

        public long Generation { get; } = generation;

        public PluginListSource Source { get; } = source;

        public CancellationToken RetirementToken => _retirement.Token;

        /// <summary>
        ///     Releases the retirement source immediately or defers release until in-progress cancellation returns.
        /// </summary>
        public void Dispose()
        {
            lock (_lifetimeGate)
            {
                if (_lifetimeState == RefreshLifetimeState.Disposed)
                {
                    return;
                }

                if (_lifetimeState is RefreshLifetimeState.Retiring or RefreshLifetimeState.DisposeRequested)
                {
                    // Cancellation can run task continuations inline, so disposal must wait until Cancel has unwound.
                    _lifetimeState = RefreshLifetimeState.DisposeRequested;
                    return;
                }

                _lifetimeState = RefreshLifetimeState.Disposed;
            }

            _retirement.Dispose();
        }

        /// <summary>
        ///     Requests cooperative retirement while coordinating with completion that can dispose concurrently.
        /// </summary>
        /// <exception cref="AggregateException">One or more registered cancellation callbacks throw.</exception>
        public void Retire()
        {
            lock (_lifetimeGate)
            {
                if (_lifetimeState != RefreshLifetimeState.Active)
                {
                    return;
                }

                _lifetimeState = RefreshLifetimeState.Retiring;
            }

            var disposeAfterRetirement = false;
            try
            {
                _retirement.Cancel();
            }
            finally
            {
                lock (_lifetimeGate)
                {
                    if (_lifetimeState == RefreshLifetimeState.DisposeRequested)
                    {
                        _lifetimeState = RefreshLifetimeState.Disposed;
                        disposeAfterRetirement = true;
                    }
                    else
                    {
                        _lifetimeState = RefreshLifetimeState.Active;
                    }
                }

                if (disposeAfterRetirement)
                {
                    _retirement.Dispose();
                }
            }
        }

        private enum RefreshLifetimeState
        {
            Active,
            Retiring,
            DisposeRequested,
            Disposed
        }
    }
}
