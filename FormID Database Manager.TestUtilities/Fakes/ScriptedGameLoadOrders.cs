using System.Collections.Immutable;
using FormID_Database_Manager.Services;
using Mutagen.Bethesda;

namespace FormID_Database_Manager.TestUtilities.Fakes;

/// <summary>
///     A scripted Game Load Orders fake that lets a test drive a real Plugin List into any of its states, because only
///     the Plugin List may construct its states (ADR-0009).
/// </summary>
/// <remarks>
///     Each discovery consumes the next scripted step: completes, reports progress then completes, held (cooperative
///     or non-cooperative), fails, cancels, or faults (see <see cref="ScriptedDiscovery" />). A <see cref="Fixed" />
///     script repeats one completed result for every discovery, while <see cref="Unexpected" /> faults any discovery
///     that must not occur. Selected-Plugin preparation is rejected so Plugin List tests never cross into the Plugin
///     Ingestion role (ADR-0008). Shared in <c>TestUtilities</c> via Core's test-only <c>InternalsVisibleTo</c>
///     allowlist (ADR-0017) so both Core and desktop shell test suites reuse it.
/// </remarks>
internal sealed class ScriptedGameLoadOrders : IGameLoadOrders
{
    private readonly List<PluginListSource> _discoveredSources = [];
    private readonly object _gate = new();
    private readonly ScriptedDiscovery? _repeating;
    private readonly Queue<ScriptedDiscovery> _sequence;

    private ScriptedGameLoadOrders(IEnumerable<ScriptedDiscovery> sequence, ScriptedDiscovery? repeating)
    {
        _sequence = new Queue<ScriptedDiscovery>(sequence);
        _repeating = repeating;
    }

    /// <summary>
    ///     Gets the Plugin List Source of every discovery started so far, in the order they started.
    /// </summary>
    /// <remarks>
    ///     A snapshot, so a test can tell which source a caller refreshed, and how often, without reaching into the
    ///     Plugin List. Each source is rebuilt from the GameRelease and canonical Data directory the Plugin List passed.
    /// </remarks>
    public IReadOnlyList<PluginListSource> DiscoveredSources
    {
        get
        {
            lock (_gate)
            {
                return _discoveredSources.ToArray();
            }
        }
    }

    /// <summary>
    ///     Creates a fake whose every discovery completes with the same ordered Plugin set.
    /// </summary>
    /// <param name="pluginNames">The ordered Plugin names every discovery returns.</param>
    /// <returns>A fake that never runs out of discoveries.</returns>
    public static ScriptedGameLoadOrders Fixed(params string[] pluginNames)
    {
        return new ScriptedGameLoadOrders([], ScriptedDiscovery.Completes(pluginNames));
    }

    /// <summary>
    ///     Creates a fake whose successive discoveries run successive steps, one step per discovery.
    /// </summary>
    /// <param name="steps">The steps in the order discoveries consume them.</param>
    /// <returns>A fake whose discovery faults with <see cref="InvalidOperationException" /> once the steps run out.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="steps" /> or one of its steps is null.</exception>
    public static ScriptedGameLoadOrders Sequenced(params ScriptedDiscovery[] steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        foreach (var step in steps)
        {
            ArgumentNullException.ThrowIfNull(step, nameof(steps));
        }

        return new ScriptedGameLoadOrders(steps, null);
    }

    /// <summary>
    ///     Creates a fake for tests where Game Load Order discovery must never occur.
    /// </summary>
    /// <returns>
    ///     A fake whose every discovery faults with <see cref="InvalidOperationException" /> stating that Game Load
    ///     Order discovery was not expected.
    /// </returns>
    public static ScriptedGameLoadOrders Unexpected()
    {
        return new ScriptedGameLoadOrders([], new UnexpectedDiscovery());
    }

    /// <summary>
    ///     Runs the next scripted step for one Plugin List discovery.
    /// </summary>
    /// <inheritdoc />
    public Task<AvailablePluginsDiscoveryResult> DiscoverAvailablePluginsAsync(
        GameRelease gameRelease,
        string canonicalDataDirectory,
        IProgress<GameLoadOrderDiscoveryProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ScriptedDiscovery? step;
        lock (_gate)
        {
            _discoveredSources.Add(PluginListSource.Create(gameRelease, canonicalDataDirectory));
            if (!_sequence.TryDequeue(out step))
            {
                step = _repeating;
            }
        }

        // Running out of script is a test mistake; faulting makes it loud instead of inventing a Plugin set.
        return step is null
            ? Task.FromException<AvailablePluginsDiscoveryResult>(new InvalidOperationException(
                "The scripted Game Load Orders ran out of discovery steps."))
            : step.Discover(gameRelease, canonicalDataDirectory, progress, cancellationToken);
    }

    /// <summary>
    ///     Rejects the selected-Plugin preparation role because Plugin List must depend only on discovery.
    /// </summary>
    /// <param name="gameRelease">The unexpected GameRelease supplied by the caller.</param>
    /// <param name="canonicalDataDirectory">The unexpected canonical Data directory supplied by the caller.</param>
    /// <param name="selectedPluginNames">The unexpected ordered selection supplied by the caller.</param>
    /// <param name="cancellationToken">The unexpected preparation lifetime supplied by the caller.</param>
    /// <exception cref="InvalidOperationException">Always thrown when Plugin List crosses into preparation.</exception>
    public ImmutableArray<PreparedSelectedPlugin> PrepareSelectedPlugins(
        GameRelease gameRelease,
        string canonicalDataDirectory,
        IReadOnlyList<string> selectedPluginNames,
        CancellationToken cancellationToken = default)
    {
        throw new InvalidOperationException("Plugin List must not prepare selected Plugins.");
    }

    private sealed class UnexpectedDiscovery : ScriptedDiscovery
    {
        internal override Task<AvailablePluginsDiscoveryResult> Discover(
            GameRelease gameRelease,
            string canonicalDataDirectory,
            IProgress<GameLoadOrderDiscoveryProgress>? progress,
            CancellationToken cancellationToken)
        {
            return Task.FromException<AvailablePluginsDiscoveryResult>(
                new InvalidOperationException("Game Load Order discovery was not expected."));
        }
    }
}

/// <summary>
///     One scripted Game Load Orders discovery step consumed by <see cref="ScriptedGameLoadOrders" />.
/// </summary>
internal abstract class ScriptedDiscovery
{
    internal const string DefaultFailureMessage = "The scripted Game Load Order could not be read.";

    /// <summary>
    ///     Creates a step that completes with the given ordered Plugin set.
    /// </summary>
    /// <param name="pluginNames">The ordered Plugin names discovery returns.</param>
    /// <returns>A reusable completing step.</returns>
    public static ScriptedDiscovery Completes(params string[] pluginNames)
    {
        return new ResultDiscovery(Discovered(pluginNames));
    }

    /// <summary>
    ///     Creates a single-use cooperative held step whose discovery stays in flight until resolved or cancelled.
    /// </summary>
    /// <returns>A single-use cooperative held step.</returns>
    public static HeldDiscovery Held()
    {
        return new HeldDiscovery(ignoreCancellation: false);
    }

    /// <summary>
    ///     Creates an opt-in single-use non-cooperative held step that deliberately ignores discovery token
    ///     cancellation until the test resolves it explicitly.
    /// </summary>
    /// <returns>A single-use non-cooperative held step.</returns>
    public static HeldDiscovery HeldIgnoringCancellation()
    {
        return new HeldDiscovery(ignoreCancellation: true);
    }

    /// <summary>
    ///     Creates a step that returns an expected local-access failure, which the Plugin List publishes as Failed.
    /// </summary>
    /// <param name="errorMessage">The UI-neutral failure detail discovery returns.</param>
    /// <returns>A reusable failing step.</returns>
    public static ScriptedDiscovery Fails(string errorMessage = DefaultFailureMessage)
    {
        return new ResultDiscovery(LocalAccessFailure(errorMessage));
    }

    /// <summary>
    ///     Creates a step whose discovery ends only through cancellation of its discovery token.
    /// </summary>
    /// <returns>A reusable cancelling step.</returns>
    /// <remarks>
    ///     The Plugin List publishes Cancelled only for caller cancellation, so refresh with a caller token that is
    ///     already cancelled or that the test cancels while the discovery is in flight. The refresh rethrows
    ///     <see cref="OperationCanceledException" />.
    /// </remarks>
    public static ScriptedDiscovery Cancels()
    {
        return new CancellingDiscovery();
    }

    /// <summary>
    ///     Creates a step whose discovery faults, which the Plugin List publishes as Faulted before rethrowing.
    /// </summary>
    /// <param name="exception">The unexpected failure; defaults to an <see cref="IOException" />.</param>
    /// <returns>A reusable faulting step.</returns>
    public static ScriptedDiscovery Faults(Exception? exception = null)
    {
        return new FaultingDiscovery(exception ?? new IOException("The scripted Game Load Order discovery faulted."));
    }

    /// <summary>
    ///     Creates a step that yields asynchronously, emits each configured raw discovery progress update inside
    ///     <see cref="IGameLoadOrders.DiscoverAvailablePluginsAsync" />, and then completes with the supplied Plugin
    ///     set.
    /// </summary>
    /// <param name="updates">The ordered raw progress counts to emit before completion.</param>
    /// <param name="pluginNames">The ordered Plugin names discovery returns after reporting progress.</param>
    /// <returns>A reusable progress-reporting discovery step.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="updates" /> or <paramref name="pluginNames" /> is null.
    /// </exception>
    public static ScriptedDiscovery ReportsProgressThenCompletes(
        IReadOnlyList<(int Scanned, int Total)> updates,
        params string[] pluginNames)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(pluginNames);
        var copiedUpdates = updates
            .Select(static update => new GameLoadOrderDiscoveryProgress(update.Scanned, update.Total))
            .ToImmutableArray();
        return new ProgressReportingDiscovery(copiedUpdates, Discovered(pluginNames));
    }

    /// <summary>
    ///     Creates one immutable successful discovery fact from configured Plugin names.
    /// </summary>
    /// <param name="pluginNames">The ordered Plugin names the fake should return.</param>
    /// <returns>A successful immutable Game Load Order discovery fact.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pluginNames" /> is null.</exception>
    private protected static AvailablePluginsDiscoveryResult Discovered(IEnumerable<string> pluginNames)
    {
        ArgumentNullException.ThrowIfNull(pluginNames);
        return new AvailablePluginsDiscovered(pluginNames.ToImmutableArray());
    }

    /// <summary>
    ///     Creates one expected local-access failure fact for caller behavior tests.
    /// </summary>
    /// <param name="errorMessage">The UI-neutral failure detail the fake should return.</param>
    /// <returns>An expected local-access failure fact.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="errorMessage" /> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="errorMessage" /> is empty or whitespace.</exception>
    private protected static AvailablePluginsDiscoveryResult LocalAccessFailure(string errorMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);
        return new GameLoadOrderLocalAccessFailure(errorMessage);
    }

    /// <summary>
    ///     Runs this step for one discovery.
    /// </summary>
    /// <param name="gameRelease">The Supported GameRelease passed to discovery.</param>
    /// <param name="canonicalDataDirectory">The canonical Data directory passed to discovery.</param>
    /// <param name="progress">The optional raw progress observer passed to discovery.</param>
    /// <param name="cancellationToken">The Plugin List's linked caller and retirement token.</param>
    /// <returns>The discovery task the Plugin List awaits.</returns>
    internal abstract Task<AvailablePluginsDiscoveryResult> Discover(
        GameRelease gameRelease,
        string canonicalDataDirectory,
        IProgress<GameLoadOrderDiscoveryProgress>? progress,
        CancellationToken cancellationToken);

    private sealed class ResultDiscovery(AvailablePluginsDiscoveryResult result) : ScriptedDiscovery
    {
        internal override Task<AvailablePluginsDiscoveryResult> Discover(
            GameRelease gameRelease,
            string canonicalDataDirectory,
            IProgress<GameLoadOrderDiscoveryProgress>? progress,
            CancellationToken cancellationToken)
        {
            // Cooperative like the production adapter: an already-cancelled discovery never returns a result.
            return cancellationToken.IsCancellationRequested
                ? Task.FromCanceled<AvailablePluginsDiscoveryResult>(cancellationToken)
                : Task.FromResult(result);
        }
    }

    private sealed class CancellingDiscovery : ScriptedDiscovery
    {
        internal override async Task<AvailablePluginsDiscoveryResult> Discover(
            GameRelease gameRelease,
            string canonicalDataDirectory,
            IProgress<GameLoadOrderDiscoveryProgress>? progress,
            CancellationToken cancellationToken)
        {
            // The infinite delay ends only by throwing OperationCanceledException for this token, which is what a
            // cooperative production discovery raises when its caller cancels.
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("A cancelling discovery cannot complete.");
        }
    }

    private sealed class FaultingDiscovery(Exception exception) : ScriptedDiscovery
    {
        internal override Task<AvailablePluginsDiscoveryResult> Discover(
            GameRelease gameRelease,
            string canonicalDataDirectory,
            IProgress<GameLoadOrderDiscoveryProgress>? progress,
            CancellationToken cancellationToken)
        {
            return Task.FromException<AvailablePluginsDiscoveryResult>(exception);
        }
    }

    private sealed class ProgressReportingDiscovery(
        ImmutableArray<GameLoadOrderDiscoveryProgress> updates,
        AvailablePluginsDiscoveryResult result) : ScriptedDiscovery
    {
        internal override async Task<AvailablePluginsDiscoveryResult> Discover(
            GameRelease gameRelease,
            string canonicalDataDirectory,
            IProgress<GameLoadOrderDiscoveryProgress>? progress,
            CancellationToken cancellationToken)
        {
            // Yield asynchronously before emitting progress so observer exceptions fault the returned discovery task
            // asynchronously, matching production off-thread discovery.
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var update in updates)
            {
                progress?.Report(update);
                cancellationToken.ThrowIfCancellationRequested();
            }

            return result;
        }
    }
}

/// <summary>
///     A single-use scripted discovery that stays in flight until explicitly resolved or cancelled.
/// </summary>
internal sealed class HeldDiscovery : ScriptedDiscovery
{
    private readonly bool _ignoreCancellation;

    // Continuations run asynchronously so resolving never runs Plugin List publication inline on the test's thread.
    private readonly TaskCompletionSource<AvailablePluginsDiscoveryResult> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Continuations run asynchronously so tests awaiting Started never run inline inside DiscoverAvailablePluginsAsync.
    private readonly TaskCompletionSource _started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private StartedInvocation? _invocation;

    /// <summary>
    ///     Creates a held discovery step with cooperative or non-cooperative cancellation handling.
    /// </summary>
    /// <param name="ignoreCancellation">
    ///     <see langword="true" /> to leave the discovery in flight when its cancellation token fires;
    ///     <see langword="false" /> to cancel automatically via <c>TrySetCanceled</c>.
    /// </param>
    internal HeldDiscovery(bool ignoreCancellation)
    {
        _ignoreCancellation = ignoreCancellation;
    }

    /// <summary>
    ///     Gets a task that completes asynchronously once <see cref="IGameLoadOrders.DiscoverAvailablePluginsAsync" />
    ///     starts this step and captures its call arguments.
    /// </summary>
    public Task Started => _started.Task;

    /// <summary>
    ///     Gets the GameRelease captured when this discovery started.
    /// </summary>
    /// <exception cref="InvalidOperationException">The held discovery has not started yet.</exception>
    public GameRelease GameRelease => RequireStarted().GameRelease;

    /// <summary>
    ///     Gets the canonical Data directory captured when this discovery started.
    /// </summary>
    /// <exception cref="InvalidOperationException">The held discovery has not started yet.</exception>
    public string CanonicalDataDirectory => RequireStarted().CanonicalDataDirectory;

    /// <summary>
    ///     Gets the progress observer captured when this discovery started.
    /// </summary>
    /// <exception cref="InvalidOperationException">The held discovery has not started yet.</exception>
    public IProgress<GameLoadOrderDiscoveryProgress>? Progress => RequireStarted().Progress;

    /// <summary>
    ///     Gets the discovery cancellation token captured when this discovery started.
    /// </summary>
    /// <exception cref="InvalidOperationException">The held discovery has not started yet.</exception>
    public CancellationToken CancellationToken => RequireStarted().CancellationToken;

    /// <summary>
    ///     Forwards one raw discovery progress update to the captured progress observer.
    /// </summary>
    /// <param name="scannedCount">The number of ordered listings scanned so far.</param>
    /// <param name="totalCount">The total number of ordered listings.</param>
    /// <exception cref="InvalidOperationException">The held discovery has not started yet.</exception>
    public void ReportProgress(int scannedCount, int totalCount)
    {
        RequireStarted().Progress?.Report(new GameLoadOrderDiscoveryProgress(scannedCount, totalCount));
    }

    /// <summary>
    ///     Completes the held discovery with the given ordered Plugin set.
    /// </summary>
    /// <param name="pluginNames">The ordered Plugin names discovery completes with.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pluginNames" /> is null.</exception>
    /// <exception cref="InvalidOperationException">The held discovery has already been resolved or cancelled.</exception>
    public void Complete(params string[] pluginNames)
    {
        _completion.SetResult(Discovered(pluginNames));
    }

    /// <summary>
    ///     Completes the held discovery with an expected local-access failure.
    /// </summary>
    /// <param name="errorMessage">The UI-neutral failure detail discovery returns.</param>
    /// <exception cref="ArgumentNullException"><paramref name="errorMessage" /> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="errorMessage" /> is empty or whitespace.</exception>
    /// <exception cref="InvalidOperationException">The held discovery has already been resolved or cancelled.</exception>
    public void Fail(string errorMessage = DefaultFailureMessage)
    {
        _completion.SetResult(LocalAccessFailure(errorMessage));
    }

    /// <summary>
    ///     Cancels the held discovery using the cancellation token captured when discovery started.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     The held discovery has not started yet, or has already been resolved or cancelled.
    /// </exception>
    public void Cancel()
    {
        _completion.SetCanceled(RequireStarted().CancellationToken);
    }

    /// <summary>
    ///     Faults the held discovery with the given exception.
    /// </summary>
    /// <param name="exception">The unexpected failure to surface from discovery.</param>
    /// <exception cref="ArgumentNullException"><paramref name="exception" /> is null.</exception>
    /// <exception cref="InvalidOperationException">The held discovery has already been resolved or cancelled.</exception>
    public void Fault(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        _completion.SetException(exception);
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The same held step is scripted for more than one discovery.</exception>
    internal override Task<AvailablePluginsDiscoveryResult> Discover(
        GameRelease gameRelease,
        string canonicalDataDirectory,
        IProgress<GameLoadOrderDiscoveryProgress>? progress,
        CancellationToken cancellationToken)
    {
        var invocation = new StartedInvocation(
            gameRelease,
            canonicalDataDirectory,
            progress,
            cancellationToken);
        if (Interlocked.CompareExchange(ref _invocation, invocation, null) is not null)
        {
            throw new InvalidOperationException("A held discovery step can serve only one discovery.");
        }

        if (!_ignoreCancellation)
        {
            // Cooperative like the production adapter: a superseding refresh, disposal, or caller cancellation ends the
            // held discovery via TrySetCanceled so cancellation racing with resolution never throws in callbacks.
            var registration = cancellationToken.Register(
                () => _completion.TrySetCanceled(cancellationToken));
            _ = _completion.Task.ContinueWith(
                _ => registration.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        // Signal Started after capturing invocation and wiring cooperative cancellation so awaiting Started guarantees
        // callers observe the fully initialized step.
        _started.TrySetResult();
        return _completion.Task;
    }

    private StartedInvocation RequireStarted()
    {
        return Volatile.Read(ref _invocation)
               ?? throw new InvalidOperationException("The held discovery has not been started yet.");
    }

    private sealed record StartedInvocation(
        GameRelease GameRelease,
        string CanonicalDataDirectory,
        IProgress<GameLoadOrderDiscoveryProgress>? Progress,
        CancellationToken CancellationToken);
}
