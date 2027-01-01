using FormID_Database_Manager.Services;
using FormID_Database_Manager.TestUtilities.Fakes;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Tests.Unit.Services;

/// <summary>
///     Drives a real Plugin List over the shared <see cref="ScriptedGameLoadOrders" /> fake into each of its states, so
///     tests that need a Plugin List state reach it through the Plugin List rather than by building snapshots (ADR-0009).
/// </summary>
public sealed class ScriptedGameLoadOrdersTests
{
    [Fact]
    public async Task RefreshAsync_FixedDiscovery_PublishesReadyStateWithThatPluginSet()
    {
        using var sut = new PluginList(ScriptedGameLoadOrders.Fixed("UserA.esp", "UserB.esp"));
        var source = CreateSource();

        await sut.RefreshAsync(source,
            TestContext.Current.CancellationToken);

        var ready = Assert.IsType<PluginListReadyState>(sut.Current);
        Assert.Equal(source, ready.Source);
        Assert.Equal(["UserA.esp", "UserB.esp"], EntryNames(ready.Confirmed));
    }

    [Fact]
    public async Task RefreshAsync_SequencedDiscoveries_PublishSuccessiveResults()
    {
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(
            ScriptedDiscovery.Completes("First.esp"),
            ScriptedDiscovery.Completes("Second.esp", "Third.esp")));
        var source = CreateSource();

        await sut.RefreshAsync(source,
            TestContext.Current.CancellationToken);
        var first = EntryNames(sut.Current.Confirmed);
        await sut.RefreshAsync(source,
            TestContext.Current.CancellationToken);

        Assert.Equal(["First.esp"], first);
        Assert.IsType<PluginListReadyState>(sut.Current);
        Assert.Equal(["Second.esp", "Third.esp"], EntryNames(sut.Current.Confirmed));
    }

    /// <summary>
    ///     Verifies a script that runs out of steps faults discovery with a message naming the test mistake, rather than
    ///     inventing a result.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_SequenceExhausted_FaultsWithInvalidOperation()
    {
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(ScriptedDiscovery.Completes("Only.esp")));
        var source = CreateSource();
        await sut.RefreshAsync(source,
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.RefreshAsync(source, TestContext.Current.CancellationToken));
    }

    /// <summary>
    ///     Verifies an unexpected-discovery fake faults with a clear message naming unexpected Game Load Order
    ///     discovery, publishes Faulted on the Plugin List, and still records the attempted source.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_UnexpectedDiscovery_FaultsWithInvalidOperationAndRecordsSource()
    {
        var loadOrders = ScriptedGameLoadOrders.Unexpected();
        using var sut = new PluginList(loadOrders);
        var source = CreateSource();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.RefreshAsync(source, TestContext.Current.CancellationToken));

        Assert.Contains("not expected", thrown.Message, StringComparison.OrdinalIgnoreCase);
        Assert.IsType<PluginListFaultedState>(sut.Current);
        Assert.Equal([source], loadOrders.DiscoveredSources);

        // Also pin that Unexpected() returns a faulted task rather than throwing synchronously.
        var directDiscovery = ((IGameLoadOrders)loadOrders).DiscoverAvailablePluginsAsync(
            source.GameRelease,
            source.DataDirectory,
            progress: null,
            TestContext.Current.CancellationToken);
        Assert.True(directDiscovery.IsFaulted);
        var directFault = await Assert.ThrowsAsync<InvalidOperationException>(() => directDiscovery);
        Assert.Contains("not expected", directFault.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([source, source], loadOrders.DiscoveredSources);
    }

    /// <summary>
    ///     Verifies the shared discovery fake rejects selected-Plugin preparation because Plugin List must depend only
    ///     on discovery (ADR-0008).
    /// </summary>
    [Fact]
    public void PrepareSelectedPlugins_CalledOnScriptedLoadOrders_ThrowsInvalidOperation()
    {
        IGameLoadOrders loadOrders = ScriptedGameLoadOrders.Fixed("User.esp");
        var source = CreateSource();

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            loadOrders.PrepareSelectedPlugins(
                source.GameRelease,
                source.DataDirectory,
                ["User.esp"],
                TestContext.Current.CancellationToken));

        Assert.Equal("Plugin List must not prepare selected Plugins.", thrown.Message);
    }

    /// <summary>
    ///     Verifies <see cref="ScriptedGameLoadOrders.DiscoveredSources" /> records started discoveries in order and
    ///     returns point-in-time snapshots unaffected by later discoveries.
    /// </summary>
    [Fact]
    public async Task DiscoveredSources_MultipleDiscoveries_ReturnsPointInTimeSnapshotsInStartOrder()
    {
        var loadOrders = ScriptedGameLoadOrders.Fixed("User.esp");
        using var sut = new PluginList(loadOrders);
        var firstSource = CreateSource();
        var secondSource = PluginListSource.Create(
            GameRelease.Fallout4,
            Path.Combine(Path.GetTempPath(), $"scripted-game-load-orders-{Guid.NewGuid():N}"));

        var beforeAnyDiscovery = loadOrders.DiscoveredSources;
        Assert.Empty(beforeAnyDiscovery);

        await sut.RefreshAsync(firstSource, TestContext.Current.CancellationToken);
        var afterFirstDiscovery = loadOrders.DiscoveredSources;

        await sut.RefreshAsync(secondSource, TestContext.Current.CancellationToken);
        var afterSecondDiscovery = loadOrders.DiscoveredSources;

        Assert.Empty(beforeAnyDiscovery);
        Assert.Equal([firstSource], afterFirstDiscovery);
        Assert.Equal([firstSource, secondSource], afterSecondDiscovery);
    }

    /// <summary>
    ///     Verifies null Plugin sets and blank local-access failure messages are rejected loudly across immediate and
    ///     held scripted steps.
    /// </summary>
    [Fact]
    public void ScriptedDiscovery_InvalidResultArguments_ThrowArgumentExceptions()
    {
        var held = ScriptedDiscovery.Held();

        Assert.Throws<ArgumentNullException>(() => ScriptedDiscovery.Completes(null!));
        Assert.Throws<ArgumentNullException>(() => held.Complete(null!));
        Assert.Throws<ArgumentNullException>(() => ScriptedDiscovery.Fails(null!));
        Assert.Throws<ArgumentException>(() => ScriptedDiscovery.Fails(string.Empty));
        Assert.Throws<ArgumentException>(() => ScriptedDiscovery.Fails("   "));
        Assert.Throws<ArgumentNullException>(() => held.Fail(null!));
        Assert.Throws<ArgumentException>(() => held.Fail(string.Empty));
        Assert.Throws<ArgumentException>(() => held.Fail("   "));
    }

    [Fact]
    public async Task RefreshAsync_HeldFirstDiscovery_StaysLoadingUntilCompleted()
    {
        var held = ScriptedDiscovery.Held();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(held));
        var source = CreateSource();

        var refresh = sut.RefreshAsync(source,
            TestContext.Current.CancellationToken);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        var loading = Assert.IsType<PluginListRefreshingState>(sut.Current);
        Assert.Null(loading.Confirmed);
        Assert.Equal(source, loading.Source);
        Assert.False(refresh.IsCompleted);

        held.Complete("Released.esp");
        await refresh;

        Assert.IsType<PluginListReadyState>(sut.Current);
        Assert.Equal(["Released.esp"], EntryNames(sut.Current.Confirmed));
    }

    [Fact]
    public async Task RefreshAsync_HeldSameSourceDiscovery_RefreshesWithConfirmedPluginListUntilCompleted()
    {
        var held = ScriptedDiscovery.Held();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(
            ScriptedDiscovery.Completes("Kept.esp"),
            held));
        var source = CreateSource();
        await sut.RefreshAsync(source,
            TestContext.Current.CancellationToken);
        var confirmed = Assert.IsType<ConfirmedPluginList>(sut.Current.Confirmed);

        var refresh = sut.RefreshAsync(source,
            TestContext.Current.CancellationToken);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        var refreshing = Assert.IsType<PluginListRefreshingState>(sut.Current);
        Assert.Same(confirmed, refreshing.Confirmed);
        Assert.Equal(confirmed.Source, refreshing.Source);

        held.Complete("Kept.esp", "Added.esp");
        await refresh;

        Assert.IsType<PluginListReadyState>(sut.Current);
        Assert.Equal(["Kept.esp", "Added.esp"], EntryNames(sut.Current.Confirmed));
    }

    /// <summary>
    ///     Verifies failing a held discovery with a custom detail publishes Failed with that detail.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_HeldDiscoveryFailed_PublishesFailedStateWithSuppliedDetail()
    {
        var held = ScriptedDiscovery.Held();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(held));
        var source = CreateSource();

        var refresh = sut.RefreshAsync(source, TestContext.Current.CancellationToken);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);
        Assert.IsType<PluginListRefreshingState>(sut.Current);

        held.Fail("plugins.txt could not be read.");
        await refresh;

        var failed = Assert.IsType<PluginListFailedState>(sut.Current);
        Assert.Null(failed.Confirmed);
        Assert.Equal("plugins.txt could not be read.", failed.ErrorMessage);
        Assert.Equal(source, failed.Source);
    }

    /// <summary>
    ///     Verifies failing a held discovery without an explicit message publishes Failed with a non-blank default
    ///     detail.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_HeldDiscoveryFailedWithDefaultMessage_PublishesFailedState()
    {
        var held = ScriptedDiscovery.Held();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(held));
        var source = CreateSource();

        var refresh = sut.RefreshAsync(source, TestContext.Current.CancellationToken);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        held.Fail();
        await refresh;

        var failed = Assert.IsType<PluginListFailedState>(sut.Current);
        Assert.False(string.IsNullOrWhiteSpace(failed.ErrorMessage));
    }

    /// <summary>
    ///     Verifies faulting a held discovery publishes Faulted and propagates the supplied exception.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_HeldDiscoveryFaulted_PublishesFaultedStateAndPropagates()
    {
        var held = ScriptedDiscovery.Held();
        var fault = new IOException("Held discovery faulted.");
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(held));
        var source = CreateSource();

        var refresh = sut.RefreshAsync(source, TestContext.Current.CancellationToken);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        held.Fault(fault);
        var thrown = await Assert.ThrowsAsync<IOException>(() => refresh);

        Assert.Same(fault, thrown);
        var faulted = Assert.IsType<PluginListFaultedState>(sut.Current);
        Assert.Null(faulted.Confirmed);
        Assert.Equal(source, faulted.Source);
    }

    /// <summary>
    ///     Verifies reusing the same single-use held discovery across a second refresh faults loudly with
    ///     <see cref="InvalidOperationException" /> for both cooperative and non-cooperative holds.
    /// </summary>
    /// <param name="ignoreCancellation">Whether to test a non-cooperative held discovery.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshAsync_ReusedHeldDiscovery_ThrowsInvalidOperation(bool ignoreCancellation)
    {
        var held = CreateHeldDiscovery(ignoreCancellation);
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(held, held));
        var source = CreateSource();

        var firstRefresh = sut.RefreshAsync(source, TestContext.Current.CancellationToken);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);
        held.Complete("First.esp");
        await firstRefresh;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.RefreshAsync(source, TestContext.Current.CancellationToken));
    }

    /// <summary>
    ///     Verifies captured invocation properties, progress reporting, and Cancel fail loudly before the held
    ///     discovery starts, so test synchronization bugs cannot read defaults, drop progress, or cancel with an
    ///     uncaptured token.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeldDiscovery_BeforeStart_ThrowsInvalidOperationForCapturedArgumentsReportProgressAndCancel(
        bool ignoreCancellation)
    {
        var held = CreateHeldDiscovery(ignoreCancellation);

        Assert.False(held.Started.IsCompleted);
        Assert.Throws<InvalidOperationException>(() => _ = held.GameRelease);
        Assert.Throws<InvalidOperationException>(() => _ = held.CanonicalDataDirectory);
        Assert.Throws<InvalidOperationException>(() => _ = held.Progress);
        Assert.Throws<InvalidOperationException>(() => _ = held.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => held.ReportProgress(1, 2));
        Assert.Throws<InvalidOperationException>(() => held.Cancel());
    }

    /// <summary>
    ///     Verifies a started held discovery signals Started, exposes the captured discovery arguments, and forwards
    ///     progress updates to the Plugin List while the discovery remains in flight.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_HeldDiscoveryStarted_CapturesArgumentsAndReportsProgress()
    {
        var held = ScriptedDiscovery.Held();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(held));
        using var callerCancellation = new CancellationTokenSource();
        var source = CreateSource();

        var refresh = sut.RefreshAsync(source, callerCancellation.Token);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(source.GameRelease, held.GameRelease);
        Assert.Equal(source.DataDirectory, held.CanonicalDataDirectory);
        Assert.NotNull(held.Progress);
        Assert.True(held.CancellationToken.CanBeCanceled);
        Assert.False(held.CancellationToken.IsCancellationRequested);
        Assert.NotEqual(callerCancellation.Token, held.CancellationToken);

        held.ReportProgress(2, 5);
        var refreshing = Assert.IsType<PluginListRefreshingState>(sut.Current);
        Assert.Equal(2, refreshing.ScannedCount);
        Assert.Equal(5, refreshing.TotalCount);

        held.Complete("User.esp");
        await refresh;

        Assert.IsType<PluginListReadyState>(sut.Current);
        Assert.Equal(["User.esp"], EntryNames(sut.Current.Confirmed));
    }

    /// <summary>
    ///     Verifies an opt-in non-cooperative held discovery ignores retirement cancellation so a test can verify
    ///     late progress and late completion after a newer refresh has already published.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_HeldIgnoringCancellationSuperseded_RemainsInFlightForLateProgressAndCompletion()
    {
        var older = ScriptedDiscovery.HeldIgnoringCancellation();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(
            older,
            ScriptedDiscovery.Completes("Newer.esp")));

        var olderRefresh = sut.RefreshAsync(CreateSource(), TestContext.Current.CancellationToken);
        await older.Started.WaitAsync(TestContext.Current.CancellationToken);

        await sut.RefreshAsync(CreateSource(), TestContext.Current.CancellationToken);

        Assert.True(older.CancellationToken.IsCancellationRequested);
        Assert.False(olderRefresh.IsCompleted);

        older.ReportProgress(99, 100);
        older.Complete("Older.esp");
        await olderRefresh;

        Assert.IsType<PluginListReadyState>(sut.Current);
        Assert.Equal(["Newer.esp"], EntryNames(sut.Current.Confirmed));
    }

    /// <summary>
    ///     Verifies an opt-in non-cooperative held discovery ignores caller cancellation until explicitly cancelled,
    ///     and that Cancel cancels the discovery with its captured token.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_HeldIgnoringCancellationCallerCancels_StaysInFlightUntilExplicitCancel()
    {
        var held = ScriptedDiscovery.HeldIgnoringCancellation();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(held));
        using var callerCancellation = new CancellationTokenSource();
        var source = CreateSource();

        var refresh = sut.RefreshAsync(source, callerCancellation.Token);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        await callerCancellation.CancelAsync();

        Assert.True(held.CancellationToken.IsCancellationRequested);
        Assert.False(refresh.IsCompleted);

        held.Cancel();

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        Assert.Equal(held.CancellationToken, thrown.CancellationToken);
        var cancelled = Assert.IsType<PluginListCancelledState>(sut.Current);
        Assert.Equal(source, cancelled.Source);
    }

    /// <summary>
    ///     Verifies explicit cancellation of a started cooperative held discovery cancels with the captured token.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_HeldDiscoveryCancelledExplicitly_CancelsWithCapturedToken()
    {
        var held = ScriptedDiscovery.Held();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(held));

        var refresh = sut.RefreshAsync(CreateSource(), TestContext.Current.CancellationToken);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        held.Cancel();

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        Assert.Equal(held.CancellationToken, thrown.CancellationToken);
    }

    /// <summary>
    ///     Verifies resolving a held discovery more than once fails loudly with InvalidOperationException for every
    ///     first/second resolution method combination.
    /// </summary>
    /// <param name="firstResolution">The resolution method applied first to the started held discovery.</param>
    [Theory]
    [InlineData(HeldResolutionKind.Complete)]
    [InlineData(HeldResolutionKind.Fail)]
    [InlineData(HeldResolutionKind.Cancel)]
    [InlineData(HeldResolutionKind.Fault)]
    public async Task HeldDiscovery_SecondResolutionAfterFirst_ThrowsInvalidOperation(
        HeldResolutionKind firstResolution)
    {
        var held = ScriptedDiscovery.Held();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(held));
        var refresh = sut.RefreshAsync(CreateSource(), TestContext.Current.CancellationToken);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        switch (firstResolution)
        {
            case HeldResolutionKind.Complete:
                held.Complete("First.esp");
                break;
            case HeldResolutionKind.Fail:
                held.Fail("first failure");
                break;
            case HeldResolutionKind.Cancel:
                held.Cancel();
                break;
            case HeldResolutionKind.Fault:
                held.Fault(new IOException("first fault"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(firstResolution), firstResolution, null);
        }

        try
        {
            await refresh;
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // Cancel and Fault propagate by contract; this test verifies strict double-resolution guards.
        }

        Assert.Throws<InvalidOperationException>(() => held.Complete("Second.esp"));
        Assert.Throws<InvalidOperationException>(() => held.Fail("second failure"));
        Assert.Throws<InvalidOperationException>(() => held.Cancel());
        Assert.Throws<InvalidOperationException>(() => held.Fault(new IOException("second fault")));
    }

    /// <summary>
    ///     Verifies a cooperative held discovery that was auto-cancelled by retirement or caller cancellation rejects
    ///     any later resolution attempt loudly with InvalidOperationException.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeldDiscovery_ResolvedAfterCooperativeAutoCancellation_ThrowsInvalidOperation(
        bool cancelBySupersession)
    {
        var held = ScriptedDiscovery.Held();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(
            held,
            ScriptedDiscovery.Completes("Newer.esp")));
        using var callerCancellation = new CancellationTokenSource();

        var refresh = sut.RefreshAsync(CreateSource(), callerCancellation.Token);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        if (cancelBySupersession)
        {
            await sut.RefreshAsync(CreateSource(), TestContext.Current.CancellationToken);
            await refresh;
        }
        else
        {
            await callerCancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        }

        Assert.Throws<InvalidOperationException>(() => held.Complete("Late.esp"));
        Assert.Throws<InvalidOperationException>(() => held.Fail("late failure"));
        Assert.Throws<InvalidOperationException>(() => held.Cancel());
        Assert.Throws<InvalidOperationException>(() => held.Fault(new IOException("late fault")));
    }

    /// <summary>
    ///     Verifies cancelling the discovery token after a cooperative held discovery has already been resolved does
    ///     not throw inside CancellationTokenSource.Cancel because internal cooperative cancellation uses
    ///     TrySetCanceled.
    /// </summary>
    [Fact]
    public async Task HeldDiscovery_CallerCancelsAfterCompletion_DoesNotThrowInCancellationCallback()
    {
        var held = ScriptedDiscovery.Held();
        IGameLoadOrders loadOrders = ScriptedGameLoadOrders.Sequenced(held);
        using var cancellation = new CancellationTokenSource();
        var source = CreateSource();

        var discovery = loadOrders.DiscoverAvailablePluginsAsync(
            source.GameRelease,
            source.DataDirectory,
            progress: null,
            cancellation.Token);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        held.Complete("Done.esp");
        // Cancel immediately while the cancellation registration may still be attached; TrySetCanceled must not throw.
        cancellation.Cancel();

        var result = await discovery;
        var discovered = Assert.IsType<AvailablePluginsDiscovered>(result);
        Assert.Equal(["Done.esp"], discovered.PluginNames);
    }

    /// <summary>
    ///     Verifies null progress updates or Plugin sets passed to
    ///     <see cref="ScriptedDiscovery.ReportsProgressThenCompletes" /> are rejected with
    ///     <see cref="ArgumentNullException" />.
    /// </summary>
    [Fact]
    public void ReportsProgressThenCompletes_NullArguments_ThrowsArgumentNull()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ScriptedDiscovery.ReportsProgressThenCompletes(null!, "User.esp"));
        Assert.Throws<ArgumentNullException>(() =>
            ScriptedDiscovery.ReportsProgressThenCompletes([(1, 1)], null!));
    }

    /// <summary>
    ///     Verifies ReportsProgressThenCompletes snapshots its updates on construction, yields asynchronously, emits
    ///     each progress update in order inside DiscoverAvailablePluginsAsync, and completes with the supplied Plugins.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_ReportsProgressThenCompletes_EmitsUpdatesInOrderThenCompletes()
    {
        var updates = new List<(int Scanned, int Total)> { (1, 3), (3, 3) };
        var step = ScriptedDiscovery.ReportsProgressThenCompletes(updates, "First.esp", "Second.esp");
        // Mutating the caller's list after construction must not alter the immutable scripted step.
        updates.Add((99, 100));

        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(step));
        var observedProgress = new List<(int Scanned, int Total)>();
        sut.Changed += (_, _) =>
        {
            if (sut.Current is PluginListRefreshingState { ScannedCount: > 0 } refreshing)
            {
                observedProgress.Add((refreshing.ScannedCount, refreshing.TotalCount));
            }
        };

        await sut.RefreshAsync(CreateSource(), TestContext.Current.CancellationToken);

        Assert.Equal([(1, 3), (3, 3)], observedProgress);
        Assert.IsType<PluginListReadyState>(sut.Current);
        Assert.Equal(["First.esp", "Second.esp"], EntryNames(sut.Current.Confirmed));
    }

    /// <summary>
    ///     Verifies progress updates are emitted inside DiscoverAvailablePluginsAsync so a throwing PluginList.Changed
    ///     observer faults the discovery task, publishes Faulted, and propagates the observer exception.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_ReportsProgressThenCompletesObserverThrows_PublishesFaultedAndPropagates()
    {
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(
            ScriptedDiscovery.ReportsProgressThenCompletes([(1, 1)], "User.esp")));
        var observerFailure = new InvalidOperationException("Observer failed during discovery progress.");
        sut.Changed += (_, _) =>
        {
            if (sut.Current is PluginListRefreshingState { ScannedCount: 1 })
            {
                throw observerFailure;
            }
        };

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.RefreshAsync(CreateSource(), TestContext.Current.CancellationToken));

        Assert.Same(observerFailure, thrown);
        Assert.IsType<PluginListFaultedState>(sut.Current);
    }

    /// <summary>
    ///     Verifies ReportsProgressThenCompletes checks cancellation both before emitting updates and between updates.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_ReportsProgressThenCompletesCancelled_StopsBeforeRemainingUpdates()
    {
        var step = ScriptedDiscovery.ReportsProgressThenCompletes([(1, 2), (2, 2)], "User.esp");
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(step, step));
        var observedBeforeStart = new List<(int Scanned, int Total)>();
        EventHandler preCancelledObserver = (_, _) =>
        {
            if (sut.Current is PluginListRefreshingState { ScannedCount: > 0 } refreshing)
            {
                observedBeforeStart.Add((refreshing.ScannedCount, refreshing.TotalCount));
            }
        };
        sut.Changed += preCancelledObserver;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.RefreshAsync(CreateSource(), new CancellationToken(true)));

        Assert.Empty(observedBeforeStart);
        Assert.IsType<PluginListCancelledState>(sut.Current);
        sut.Changed -= preCancelledObserver;

        using var callerCancellation = new CancellationTokenSource();
        var observedMidStream = new List<(int Scanned, int Total)>();
        sut.Changed += (_, _) =>
        {
            if (sut.Current is PluginListRefreshingState { ScannedCount: > 0 } refreshing)
            {
                observedMidStream.Add((refreshing.ScannedCount, refreshing.TotalCount));
                callerCancellation.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.RefreshAsync(CreateSource(), callerCancellation.Token));

        Assert.Equal([(1, 2)], observedMidStream);
        Assert.IsType<PluginListCancelledState>(sut.Current);
    }

    /// <summary>
    ///     Verifies a held discovery is cooperative like the production adapter: a newer refresh retires it, so the older
    ///     refresh ends as routine retirement without the test having to resolve it.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_HeldDiscoverySuperseded_EndsWithoutPublishing()
    {
        var held = ScriptedDiscovery.Held();
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(
            held,
            ScriptedDiscovery.Completes("Newer.esp")));
        var olderRefresh = sut.RefreshAsync(CreateSource(),
            TestContext.Current.CancellationToken);
        await held.Started.WaitAsync(TestContext.Current.CancellationToken);

        await sut.RefreshAsync(CreateSource(),
            TestContext.Current.CancellationToken);
        await olderRefresh;

        Assert.IsType<PluginListReadyState>(sut.Current);
        Assert.Equal(["Newer.esp"], EntryNames(sut.Current.Confirmed));
    }

    /// <summary>
    ///     Verifies No Source is reachable both before any discovery and by invalidating a Confirmed Plugin List.
    /// </summary>
    [Fact]
    public async Task Invalidate_AfterFixedDiscovery_PublishesNoSourceState()
    {
        using var sut = new PluginList(ScriptedGameLoadOrders.Fixed("User.esp"));
        Assert.IsType<PluginListNoSourceState>(sut.Current);
        await sut.RefreshAsync(CreateSource(),
            TestContext.Current.CancellationToken);

        sut.Invalidate();

        Assert.IsType<PluginListNoSourceState>(sut.Current);
        Assert.Null(sut.Current.Confirmed);
    }

    [Fact]
    public async Task RefreshAsync_FailingDiscovery_PublishesFailedState()
    {
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(
            ScriptedDiscovery.Fails("plugins.txt could not be read.")));
        var source = CreateSource();

        await sut.RefreshAsync(source,
            TestContext.Current.CancellationToken);

        var failed = Assert.IsType<PluginListFailedState>(sut.Current);
        Assert.Null(failed.Confirmed);
        Assert.Equal("plugins.txt could not be read.", failed.ErrorMessage);
        Assert.Equal(source, failed.Source);
    }

    /// <summary>
    ///     Verifies a cancelling discovery stays in flight until the caller cancels, because the Plugin List publishes
    ///     Cancelled only for caller cancellation.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_CancellingDiscoveryCallerCancels_PublishesCancelledStateAndPropagates()
    {
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(ScriptedDiscovery.Cancels()));
        using var callerCancellation = new CancellationTokenSource();
        var source = CreateSource();
        var refresh = sut.RefreshAsync(source,
            callerCancellation.Token);
        Assert.IsType<PluginListRefreshingState>(sut.Current);

        await callerCancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        var cancelled = Assert.IsType<PluginListCancelledState>(sut.Current);
        Assert.Null(cancelled.Confirmed);
        Assert.Equal(source, cancelled.Source);
    }

    [Fact]
    public async Task RefreshAsync_CancellingDiscoveryPreCancelledCaller_PublishesCancelledState()
    {
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(ScriptedDiscovery.Cancels()));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.RefreshAsync(CreateSource(), new CancellationToken(true)));

        Assert.IsType<PluginListCancelledState>(sut.Current);
    }

    [Fact]
    public async Task RefreshAsync_FaultingDiscovery_PublishesFaultedStateAndPropagates()
    {
        var fault = new IOException("Unexpected discovery failure.");
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(ScriptedDiscovery.Faults(fault)));
        var source = CreateSource();

        var thrown = await Assert.ThrowsAsync<IOException>(() =>
            sut.RefreshAsync(source, TestContext.Current.CancellationToken));

        Assert.Same(fault, thrown);
        var faulted = Assert.IsType<PluginListFaultedState>(sut.Current);
        Assert.Null(faulted.Confirmed);
        Assert.Equal(source, faulted.Source);
    }

    /// <summary>
    ///     Verifies each unsuccessful terminal step, scripted after a same-source completion, leaves the Plugin List in
    ///     that terminal state while it retains the Confirmed Plugin List.
    /// </summary>
    [Theory]
    [InlineData(nameof(PluginListFailedState))]
    [InlineData(nameof(PluginListCancelledState))]
    [InlineData(nameof(PluginListFaultedState))]
    public async Task RefreshAsync_SameSourceTerminalDiscovery_RetainsConfirmedPluginList(string terminalState)
    {
        var terminalStep = terminalState switch
        {
            nameof(PluginListFailedState) => ScriptedDiscovery.Fails("plugins.txt could not be read."),
            nameof(PluginListCancelledState) => ScriptedDiscovery.Cancels(),
            _ => ScriptedDiscovery.Faults(new IOException("Unexpected discovery failure."))
        };
        using var sut = new PluginList(ScriptedGameLoadOrders.Sequenced(
            ScriptedDiscovery.Completes("Retained.esp"),
            terminalStep));
        var source = CreateSource();
        await sut.RefreshAsync(source,
            TestContext.Current.CancellationToken);
        var confirmed = Assert.IsType<ConfirmedPluginList>(sut.Current.Confirmed);

        try
        {
            // Cancelled is published only for caller cancellation, so that case refreshes with a cancelled token.
            await sut.RefreshAsync(source,
                new CancellationToken(terminalState == nameof(PluginListCancelledState)));
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // Cancelled and Faulted refreshes propagate by contract; only the published state is under test here.
        }

        Assert.Equal(terminalState, sut.Current.GetType().Name);
        Assert.Same(confirmed, sut.Current.Confirmed);
    }

    /// <summary>
    ///     The resolution method used to end a <see cref="HeldDiscovery" />.
    /// </summary>
    public enum HeldResolutionKind
    {
        /// <summary>Resolves the held discovery with a Plugin set via <see cref="HeldDiscovery.Complete" />.</summary>
        Complete,

        /// <summary>Resolves the held discovery with an expected local-access failure via <see cref="HeldDiscovery.Fail" />.</summary>
        Fail,

        /// <summary>Cancels the held discovery with its captured token via <see cref="HeldDiscovery.Cancel" />.</summary>
        Cancel,

        /// <summary>Faults the held discovery with an exception via <see cref="HeldDiscovery.Fault" />.</summary>
        Fault
    }

    /// <summary>
    ///     Returns a SkyrimSE Plugin List Source over a game directory under the temporary directory that is never
    ///     created, so no test reads an installed game or touches disk.
    /// </summary>
    private static PluginListSource CreateSource()
    {
        return PluginListSource.Create(
            GameRelease.SkyrimSE,
            Path.Combine(Path.GetTempPath(), $"scripted-game-load-orders-{Guid.NewGuid():N}"));
    }

    private static HeldDiscovery CreateHeldDiscovery(bool ignoreCancellation)
    {
        return ignoreCancellation
            ? ScriptedDiscovery.HeldIgnoringCancellation()
            : ScriptedDiscovery.Held();
    }

    private static string[] EntryNames(ConfirmedPluginList? confirmed)
    {
        return Assert.IsType<ConfirmedPluginList>(confirmed).Entries.Select(entry => entry.Name).ToArray();
    }
}
