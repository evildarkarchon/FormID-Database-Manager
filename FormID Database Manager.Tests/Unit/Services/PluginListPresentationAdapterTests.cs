#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.TestUtilities.Fakes;
using FormID_Database_Manager.TestUtilities.Mocks;
using FormID_Database_Manager.ViewModels;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Tests.Unit.Services;

public sealed class PluginListPresentationAdapterTests
{
    /// <summary>
    ///     Verifies the presentation seam remains one internal concrete adapter rather than a replacement interface.
    /// </summary>
    [Fact]
    public void TypeShape_NewPresentationAdapter_IsInternalConcreteAndSealed()
    {
        var adapterType = typeof(PluginListPresentationAdapter);

        Assert.True(adapterType.IsNotPublic);
        Assert.True(adapterType.IsSealed);
        Assert.False(adapterType.IsAbstract);
        Assert.Contains(typeof(IDisposable), adapterType.GetInterfaces());
    }

    /// <summary>
    ///     Verifies a failed source transition cannot retain or display the previous source's Plugin projection.
    /// </summary>
    [Fact]
    public async Task Projection_FailedDifferentSource_ClearsItemsAndReportsErrors()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["Old.esp"]),
            PluginListGameLoadOrdersStub.LocalAccessFailure("new source unavailable"));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);

        await pluginList.RefreshAsync(
            PluginListSource.Create(
                GameRelease.SkyrimSE,
                Path.Combine(Path.GetTempPath(), $"different-plugin-source-{Guid.NewGuid():N}")),
            TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.Plugins);
        Assert.Empty(viewModel.FilteredPlugins);
        Assert.Equal(
            ["Failed to load plugins: new source unavailable", "Ensure you selected the correct game Data directory"],
            viewModel.ErrorMessages);
    }

    /// <summary>
    ///     Verifies obsolete queued progress cannot restore scanning after the authoritative state reaches newer Ready.
    /// </summary>
    [Fact]
    public async Task Projection_QueuedOlderProgressAfterNewerReady_UsesLatestStateOnly()
    {
        var discovery = new OvertakingPluginListGameLoadOrders();
        using var pluginList = new PluginList(discovery);
        pluginList.SetAdvancedMode(AdvancedMode.On);
        var dispatcher = new RecordingThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        Assert.True(dispatcher.RunNext());

        var olderRefresh = pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        await discovery.OlderStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        discovery.ReportOlderProgress(4, 8);

        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        discovery.CompleteOlder("Older.esp");
        await olderRefresh;

        Assert.True(dispatcher.RunNext());

        Assert.False(viewModel.IsProgressVisible);
        Assert.Equal(string.Empty, viewModel.ProgressStatus);
        Assert.Equal("Newer.esp", Assert.Single(viewModel.Plugins).Name);

        dispatcher.Drain();
        Assert.Single(viewModel.InformationMessages);
        Assert.Equal("Loaded 1 plugins", viewModel.InformationMessages[0]);
        Assert.Empty(viewModel.ErrorMessages);
    }

    /// <summary>
    ///     Verifies disposal neutralizes already-queued projection work and unsubscribes future change signals.
    /// </summary>
    [Fact]
    public async Task Dispose_QueuedAndSubsequentSignals_PreventsViewModelMutation()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["Ignored.esp"]));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new RecordingThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        // Standing scan activity from before this adapter existed, so a projection surviving disposal would show.
        viewModel.ApplyScanActivityProjection(new ActivityProjection(true, "Unchanged", 42));
        dispatcher.Drain();
        var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        Assert.Equal(1, dispatcher.PendingCount);

        sut.Dispose();
        dispatcher.Drain();

        Assert.True(viewModel.IsProgressVisible);
        Assert.Equal(42, viewModel.ProgressValue);
        Assert.Equal("Unchanged", viewModel.ProgressStatus);
        var postCountAfterDispose = dispatcher.PostCount;

        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);

        Assert.Equal(postCountAfterDispose, dispatcher.PostCount);
        Assert.Empty(viewModel.Plugins);
        Assert.Empty(viewModel.InformationMessages);
    }

    /// <summary>
    ///     Verifies current caller cancellation clears scanning while preserving the legacy silent terminal behavior.
    /// </summary>
    [Fact]
    public async Task Projection_CurrentCallerCancellation_ClearsScanningWithoutTerminalMessage()
    {
        var discovery = new ControlledPluginListGameLoadOrders();
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        using var cancellation = new CancellationTokenSource();
        var refresh = pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            cancellation.Token);
        await discovery.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        discovery.ReportProgress(1, 4);
        Assert.True(viewModel.IsProgressVisible);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        Assert.False(viewModel.IsProgressVisible);
        Assert.Equal(0, viewModel.ProgressValue);
        Assert.Equal(string.Empty, viewModel.ProgressStatus);
        Assert.Empty(viewModel.InformationMessages);
        Assert.Empty(viewModel.ErrorMessages);
    }

    /// <summary>
    ///     Verifies propagated discovery faults publish a silent terminal fact that clears transient scanning state.
    /// </summary>
    [Fact]
    public async Task Projection_CurrentDiscoveryFault_ClearsScanningWithoutTerminalMessage()
    {
        var discovery = new ControlledPluginListGameLoadOrders();
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        var refresh = pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        await discovery.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        discovery.ReportProgress(1, 4);
        Assert.True(viewModel.IsProgressVisible);
        var exception = new InvalidOperationException("Synthetic discovery fault.");

        discovery.Fault(exception);

        var propagated = await Record.ExceptionAsync(() => refresh);
        Assert.Same(exception, propagated);
        Assert.False(viewModel.IsProgressVisible);
        Assert.Equal(0, viewModel.ProgressValue);
        Assert.Equal(string.Empty, viewModel.ProgressStatus);
        Assert.Empty(viewModel.InformationMessages);
        Assert.Empty(viewModel.ErrorMessages);
    }

    /// <summary>
    ///     Verifies same-source failure retains confirmed membership and reports its terminal errors only once.
    /// </summary>
    [Fact]
    public async Task Projection_FailedSameSource_RetainsItemsAndReportsErrorsOnce()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["Selected.esp"]),
            PluginListGameLoadOrdersStub.LocalAccessFailure("load order failure"));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        var membershipVersion = pluginList.Current.Confirmed!.MembershipVersion;
        pluginList.Apply(new PluginSelectionByNameIntent(membershipVersion, "Selected.esp", true));

        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);

        var projected = Assert.Single(viewModel.Plugins);
        Assert.Equal("Selected.esp", projected.Name);
        Assert.True(projected.IsSelected);
        Assert.False(viewModel.IsProgressVisible);
        Assert.Equal(
            ["Failed to load plugins: load order failure", "Ensure you selected the correct game Data directory"],
            viewModel.ErrorMessages);

        pluginList.Apply(new PluginSelectionByNameIntent(membershipVersion, "Selected.esp", false));

        Assert.Equal(2, viewModel.ErrorMessages.Count);
    }

    /// <summary>
    ///     Verifies structurally equal failures remain distinct presentation occurrences.
    /// </summary>
    [Fact]
    public async Task Projection_StructurallyEqualFailures_PresentsEachActivityOccurrence()
    {
        var failure = PluginListGameLoadOrdersStub.LocalAccessFailure("load order failure");
        var discovery = new SequencedPluginListGameLoadOrders(failure, failure);
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);

        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        var firstFailure = pluginList.Current;
        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        var secondFailure = pluginList.Current;

        var firstFailed = Assert.IsType<PluginListFailedState>(firstFailure);
        var secondFailed = Assert.IsType<PluginListFailedState>(secondFailure);
        Assert.Equal(firstFailed.Source, secondFailed.Source);
        Assert.Equal(firstFailed.ErrorMessage, secondFailed.ErrorMessage);
        Assert.True(secondFailure.ActivityRevision > firstFailure.ActivityRevision);
        Assert.Equal(
            [
                "Failed to load plugins: load order failure",
                "Ensure you selected the correct game Data directory",
                "Failed to load plugins: load order failure",
                "Ensure you selected the correct game Data directory"
            ],
            viewModel.ErrorMessages);
    }

    /// <summary>
    ///     Verifies versioned selection facts update projected items without rebuilding membership or echoing Ready.
    /// </summary>
    [Fact]
    public async Task Projection_SelectionOnlyRevision_UpdatesItemsWithoutDuplicatingReadyMessage()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["First.esp", "Second.esp"]));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        var membershipVersion = pluginList.Current.Confirmed!.MembershipVersion;
        var projectedSecond = viewModel.Plugins[1];

        pluginList.Apply(new PluginSelectionByNameIntent(membershipVersion, "second.ESP", true));

        Assert.Same(projectedSecond, viewModel.Plugins[1]);
        Assert.True(projectedSecond.IsSelected);
        Assert.Equal(membershipVersion, projectedSecond.MembershipVersion);
        Assert.Single(viewModel.InformationMessages);
        Assert.Equal("Loaded 2 non-base game plugins", viewModel.InformationMessages[0]);
    }

    /// <summary>
    ///     Verifies the ViewModel's projected membership version follows each projected membership, survives a
    ///     selection-only revision, and returns to null once no Confirmed Plugin List remains.
    /// </summary>
    [Fact]
    public async Task Projection_EachMembership_RecordsProjectedMembershipVersion()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["First.esp"]),
            PluginListGameLoadOrdersStub.Discovered(["First.esp", "Second.esp"]),
            PluginListGameLoadOrdersStub.LocalAccessFailure("new source unavailable"));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        var source = PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory);
        await pluginList.RefreshAsync(source, TestContext.Current.CancellationToken);
        var firstVersion = pluginList.Current.Confirmed!.MembershipVersion;

        Assert.Equal(firstVersion, viewModel.ProjectedMembershipVersion);

        pluginList.Apply(new PluginSelectionByNameIntent(firstVersion, "First.esp", true));

        Assert.Equal(firstVersion, viewModel.ProjectedMembershipVersion);

        await pluginList.RefreshAsync(source, TestContext.Current.CancellationToken);
        var secondVersion = pluginList.Current.Confirmed!.MembershipVersion;

        Assert.NotEqual(firstVersion, secondVersion);
        Assert.Equal(secondVersion, viewModel.ProjectedMembershipVersion);

        await pluginList.RefreshAsync(
            PluginListSource.Create(
                GameRelease.SkyrimSE,
                Path.Combine(Path.GetTempPath(), $"different-plugin-source-{Guid.NewGuid():N}")),
            TestContext.Current.CancellationToken);

        Assert.Null(pluginList.Current.Confirmed);
        Assert.Null(viewModel.ProjectedMembershipVersion);
    }

    /// <summary>
    ///     Verifies an empty first membership is recorded even though the ViewModel already shows no items, so an empty
    ///     displayed list is distinguishable from no Confirmed Plugin List.
    /// </summary>
    [Fact]
    public async Task Projection_EmptyMembershipAfterNoList_RecordsProjectedMembershipVersion()
    {
        var discovery = new SequencedPluginListGameLoadOrders(PluginListGameLoadOrdersStub.Discovered([]));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        Assert.Null(viewModel.ProjectedMembershipVersion);

        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);

        var confirmed = Assert.IsType<ConfirmedPluginList>(pluginList.Current.Confirmed);
        Assert.Empty(confirmed.Entries);
        Assert.Empty(viewModel.Plugins);
        Assert.Equal(confirmed.MembershipVersion, viewModel.ProjectedMembershipVersion);
    }

    /// <summary>
    ///     Verifies a newer empty membership replaces an older empty one's recorded version, even though both project
    ///     the same zero items.
    /// </summary>
    [Fact]
    public async Task Projection_EmptyMembershipAfterEmptyMembership_RecordsNewerProjectedMembershipVersion()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered([]),
            PluginListGameLoadOrdersStub.Discovered([]));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        var source = PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory);
        await pluginList.RefreshAsync(source, TestContext.Current.CancellationToken);
        var firstVersion = Assert.IsType<ConfirmedPluginList>(pluginList.Current.Confirmed).MembershipVersion;

        await pluginList.RefreshAsync(source, TestContext.Current.CancellationToken);

        var second = Assert.IsType<ConfirmedPluginList>(pluginList.Current.Confirmed);
        Assert.Empty(second.Entries);
        Assert.NotEqual(firstVersion, second.MembershipVersion);
        Assert.Equal(second.MembershipVersion, viewModel.ProjectedMembershipVersion);
    }

    /// <summary>
    ///     Verifies raw refresh counts map to legacy scanning wording and Ready clears transient progress.
    /// </summary>
    [Fact]
    public async Task Projection_RefreshingState_MapsCountsAndReadyClearsProgress()
    {
        var discovery = new ControlledPluginListGameLoadOrders();
        using var pluginList = new PluginList(discovery);
        pluginList.SetAdvancedMode(AdvancedMode.On);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);

        var refresh = pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsProgressVisible);
        Assert.Equal("Scanning plugins...", viewModel.ProgressStatus);
        Assert.Equal(0, viewModel.ProgressValue);
        await discovery.Started.Task.WaitAsync(TestContext.Current.CancellationToken);

        discovery.ReportProgress(3, 12);

        Assert.True(viewModel.IsProgressVisible);
        Assert.Equal("Scanning plugins... (3/12)", viewModel.ProgressStatus);
        Assert.Equal(25, viewModel.ProgressValue);

        var membershipWasVisibleBeforeReadyMessage = false;
        ((INotifyCollectionChanged)viewModel.InformationMessages).CollectionChanged += (_, _) =>
        {
            Assert.Equal("User.esp", Assert.Single(viewModel.Plugins).Name);
            membershipWasVisibleBeforeReadyMessage = true;
        };

        discovery.Complete("User.esp");
        await refresh;

        Assert.True(membershipWasVisibleBeforeReadyMessage);
        Assert.False(viewModel.IsProgressVisible);
        Assert.Equal(string.Empty, viewModel.ProgressStatus);
        Assert.Equal(0, viewModel.ProgressValue);
    }

    /// <summary>
    ///     Verifies queued change signals read authoritative state on the dispatcher instead of carrying obsolete snapshots.
    /// </summary>
    [Fact]
    public async Task Changed_QueuedProjection_ReadsLatestCurrentStateWhenCallbackExecutes()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["Older.esp"]),
            PluginListGameLoadOrdersStub.Discovered(["Newer.esp"]));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new RecordingThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        Assert.True(dispatcher.RunNext());

        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.Plugins);

        Assert.True(dispatcher.RunNext());

        var projected = Assert.Single(viewModel.Plugins);
        Assert.Equal("Newer.esp", projected.Name);
        Assert.False(projected.IsSelected);
        Assert.Equal(pluginList.Current.Confirmed!.MembershipVersion, projected.MembershipVersion);

        dispatcher.Drain();
        Assert.Single(viewModel.InformationMessages);
        Assert.Equal("Loaded 1 non-base game plugins", viewModel.InformationMessages[0]);
    }

    /// <summary>
    ///     Verifies that toggling Advanced Mode updates displayed Plugin membership and selection silently, with no
    ///     scanning Workflow Activity flicker and no duplicate "Loaded N ..." Information Message List entry (ADR-0009).
    /// </summary>
    [Fact]
    public async Task Projection_AdvancedModeToggle_UpdatesMembershipSilentlyWithoutScanFlickerOrLoadedMessage()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["Skyrim.esm", "User.esp"]));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new SynchronousThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        var initialVersion = pluginList.Current.Confirmed!.MembershipVersion;
        pluginList.Apply(new PluginSelectionByNameIntent(initialVersion, "User.esp", true));
        Assert.Single(viewModel.InformationMessages);
        Assert.Equal("Loaded 1 non-base game plugins", viewModel.InformationMessages[0]);

        var progressChanges = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainWindowViewModel.IsProgressVisible)
                or nameof(MainWindowViewModel.ProgressStatus)
                or nameof(MainWindowViewModel.ProgressValue))
            {
                progressChanges.Add(args.PropertyName);
            }
        };

        pluginList.SetAdvancedMode(AdvancedMode.On);

        Assert.Equal(["Skyrim.esm", "User.esp"], viewModel.Plugins.Select(static item => item.Name).ToArray());
        Assert.False(viewModel.Plugins[0].IsSelected);
        Assert.True(viewModel.Plugins[1].IsSelected);
        Assert.Equal(pluginList.Current.Confirmed!.MembershipVersion, viewModel.ProjectedMembershipVersion);
        Assert.NotEqual(initialVersion, viewModel.ProjectedMembershipVersion);
        Assert.Empty(progressChanges);
        Assert.Single(viewModel.InformationMessages);

        pluginList.Apply(new PluginSelectionByNameIntent(
            pluginList.Current.Confirmed!.MembershipVersion,
            "Skyrim.esm",
            true));
        Assert.True(viewModel.Plugins[0].IsSelected);

        pluginList.SetAdvancedMode(AdvancedMode.Off);

        var onlyVisible = Assert.Single(viewModel.Plugins);
        Assert.Equal("User.esp", onlyVisible.Name);
        Assert.True(onlyVisible.IsSelected);
        Assert.Equal(pluginList.Current.Confirmed!.MembershipVersion, viewModel.ProjectedMembershipVersion);
        Assert.Empty(progressChanges);
        Assert.Single(viewModel.InformationMessages);

        pluginList.SetAdvancedMode(AdvancedMode.On);

        Assert.Equal(["Skyrim.esm", "User.esp"], viewModel.Plugins.Select(static item => item.Name).ToArray());
        Assert.False(viewModel.Plugins[0].IsSelected);
        Assert.True(viewModel.Plugins[1].IsSelected);
        Assert.Empty(progressChanges);
        Assert.Single(viewModel.InformationMessages);
    }

    /// <summary>
    ///     Verifies UI-thread construction, refresh, selection, Advanced Mode, and invalidation project inline with
    ///     zero dispatcher posts.
    /// </summary>
    [Fact]
    public async Task Projection_UiThreadChanges_ProjectsInlineWithoutPosting()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["Skyrim.esm", "User.esp"]));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new RecordingThreadDispatcher(hasAccess: true);
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);

        Assert.Equal(0, dispatcher.PostCount);
        Assert.Equal(0, dispatcher.PendingCount);
        Assert.Null(viewModel.ProjectedMembershipVersion);

        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);

        Assert.Equal(0, dispatcher.PostCount);
        Assert.Equal(["User.esp"], viewModel.Plugins.Select(static item => item.Name).ToArray());
        Assert.Single(viewModel.InformationMessages);

        var initialVersion = pluginList.Current.Confirmed!.MembershipVersion;
        pluginList.Apply(new PluginSelectionByNameIntent(initialVersion, "User.esp", true));

        Assert.Equal(0, dispatcher.PostCount);
        Assert.True(Assert.Single(viewModel.Plugins).IsSelected);

        pluginList.SetAdvancedMode(AdvancedMode.On);

        Assert.Equal(0, dispatcher.PostCount);
        Assert.Equal(["Skyrim.esm", "User.esp"], viewModel.Plugins.Select(static item => item.Name).ToArray());

        pluginList.Invalidate();

        Assert.Equal(0, dispatcher.PostCount);
        Assert.Empty(viewModel.Plugins);
        Assert.Null(viewModel.ProjectedMembershipVersion);
    }

    /// <summary>
    ///     Verifies rapid off-thread discovery bursts coalesce into a single scheduled dispatcher drain that projects
    ///     the latest authoritative state.
    /// </summary>
    [Fact]
    public async Task Changed_OffThreadBurst_CoalescesIntoSinglePostedDrain()
    {
        var discovery = new ControlledPluginListGameLoadOrders();
        using var pluginList = new PluginList(discovery);
        var dispatcher = new RecordingThreadDispatcher(hasAccess: false);
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        Assert.Equal(1, dispatcher.PostCount);
        Assert.True(dispatcher.RunNext());

        var postCountBeforeBurst = dispatcher.PostCount;
        var refresh = pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        await discovery.Started.Task.WaitAsync(TestContext.Current.CancellationToken);

        // Emit multiple progress signals and completion before any UI drain runs.
        discovery.ReportProgress(1, 10);
        discovery.ReportProgress(5, 10);
        discovery.ReportProgress(9, 10);
        discovery.Complete("Alpha.esp", "Beta.esp");
        await refresh;

        Assert.Equal(postCountBeforeBurst + 1, dispatcher.PostCount);
        Assert.Equal(1, dispatcher.PendingCount);
        Assert.Empty(viewModel.Plugins);

        Assert.True(dispatcher.RunNext());
        Assert.Equal(0, dispatcher.PendingCount);
        Assert.Equal(["Alpha.esp", "Beta.esp"], viewModel.Plugins.Select(static item => item.Name).ToArray());
        Assert.False(viewModel.IsProgressVisible);
        Assert.Equal(["Loaded 2 non-base game plugins"], viewModel.InformationMessages);

        // A subsequent off-thread signal after the drain completes must schedule a fresh drain.
        var version = pluginList.Current.Confirmed!.MembershipVersion;
        pluginList.Apply(new PluginSelectionByNameIntent(version, "Beta.esp", true));
        Assert.Equal(postCountBeforeBurst + 2, dispatcher.PostCount);
        Assert.True(dispatcher.RunNext());
        Assert.True(viewModel.Plugins[1].IsSelected);
    }

    /// <summary>
    ///     Verifies a failing off-thread dispatcher post clears the scheduled-drain flag before rethrowing so a
    ///     subsequent signal can schedule a drain and project the latest state.
    /// </summary>
    [Fact]
    public async Task Changed_WhenOffThreadPostThrows_ClearsScheduledFlagAndRetriesOnNextSignal()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["Alpha.esp", "Beta.esp"]));
        using var pluginList = new PluginList(discovery);
        var innerDispatcher = new RecordingThreadDispatcher(hasAccess: true);
        var dispatcher = new FaultingThreadDispatcher(innerDispatcher);
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        await pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        var version = pluginList.Current.Confirmed!.MembershipVersion;

        innerDispatcher.HasAccess = false;
        var expectedException = new InvalidOperationException("Transient dispatcher post failure.");
        dispatcher.NextPostException = expectedException;

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            pluginList.Apply(new PluginSelectionByNameIntent(version, "Alpha.esp", true)));

        Assert.Same(expectedException, thrown);
        Assert.Equal(0, innerDispatcher.PendingCount);
        Assert.False(viewModel.Plugins[0].IsSelected);

        // Next off-thread signal must be able to schedule a drain and catch up both authoritative selections.
        pluginList.Apply(new PluginSelectionByNameIntent(version, "Beta.esp", true));

        Assert.Equal(1, innerDispatcher.PendingCount);
        Assert.True(innerDispatcher.RunNext());
        Assert.True(viewModel.Plugins[0].IsSelected);
        Assert.True(viewModel.Plugins[1].IsSelected);
    }

    /// <summary>
    ///     Verifies a re-entrant UI-thread Changed raised during a ViewModel notification drains iteratively after
    ///     the current snapshot finishes, preserving membership-before-activity ordering without regressing revisions.
    /// </summary>
    [Fact]
    public async Task Projection_ReentrantUiThreadChangedDuringNotification_DrainsIterativelyWithoutRevisionRegression()
    {
        var discovery = new SequencedPluginListGameLoadOrders(
            PluginListGameLoadOrdersStub.Discovered(["Alpha.esp"]),
            PluginListGameLoadOrdersStub.LocalAccessFailure("same-source failure"));
        using var pluginList = new PluginList(discovery);
        var dispatcher = new RecordingThreadDispatcher(hasAccess: true);
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        var source = PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory);

        var timeline = new List<string>();
        var reentered = false;
        Task? nestedRefresh = null;

        ((INotifyCollectionChanged)viewModel.FilteredPlugins).CollectionChanged += (_, _) =>
        {
            if (reentered || viewModel.FilteredPlugins.Count != 1)
            {
                return;
            }

            reentered = true;
            timeline.Add($"membership:{viewModel.FilteredPlugins[0].Name}");
            // Sequenced discovery completes synchronously on this thread, publishing Refreshing and Failed re-entrantly.
            nestedRefresh = pluginList.RefreshAsync(source, TestContext.Current.CancellationToken);
        };

        ((INotifyCollectionChanged)viewModel.InformationMessages).CollectionChanged += (_, _) =>
        {
            timeline.Add($"info:{viewModel.InformationMessages[^1]}|errors:{viewModel.ErrorMessages.Count}");
        };

        ((INotifyCollectionChanged)viewModel.ErrorMessages).CollectionChanged += (_, _) =>
        {
            timeline.Add($"error:{viewModel.ErrorMessages[^1]}|info:{viewModel.InformationMessages.Count}");
        };

        await pluginList.RefreshAsync(source, TestContext.Current.CancellationToken);
        Assert.NotNull(nestedRefresh);
        await nestedRefresh;

        Assert.Equal(0, dispatcher.PostCount);
        Assert.Equal(
            [
                "membership:Alpha.esp",
                "info:Loaded 1 non-base game plugins|errors:0",
                "error:Failed to load plugins: same-source failure|info:1",
                "error:Ensure you selected the correct game Data directory|info:1"
            ],
            timeline);

        // Selection-only update preserves ActivityRevision; if the outer call had regressed presented revisions back
        // to the Ready snapshot, this would replay the Failed error messages a second time.
        var version = pluginList.Current.Confirmed!.MembershipVersion;
        pluginList.Apply(new PluginSelectionByNameIntent(version, "Alpha.esp", true));

        Assert.Equal(0, dispatcher.PostCount);
        Assert.True(Assert.Single(viewModel.Plugins).IsSelected);
        Assert.Equal(2, viewModel.ErrorMessages.Count);
        Assert.Single(viewModel.InformationMessages);
    }

    /// <summary>
    ///     Verifies disposing the adapter during membership projection immediately prevents activity and Message List
    ///     writes and terminates the drain loop.
    /// </summary>
    [Fact]
    public async Task Dispose_CalledDuringMembershipProjection_PreventsActivityAndMessageWritesAndExitsLoop()
    {
        var discovery = new ControlledPluginListGameLoadOrders();
        using var pluginList = new PluginList(discovery);
        var dispatcher = new RecordingThreadDispatcher(hasAccess: true);
        var viewModel = new MainWindowViewModel(dispatcher);
        var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        var refresh = pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        await discovery.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        discovery.ReportProgress(1, 4);
        Assert.True(viewModel.IsProgressVisible);
        Assert.Equal("Scanning plugins... (1/4)", viewModel.ProgressStatus);
        Assert.Equal(25, viewModel.ProgressValue);

        var disposedDuringMembership = false;
        ((INotifyCollectionChanged)viewModel.FilteredPlugins).CollectionChanged += (_, _) =>
        {
            if (disposedDuringMembership || viewModel.FilteredPlugins.Count != 1)
            {
                return;
            }

            disposedDuringMembership = true;
            sut.Dispose();
            // Advance PluginList revision right after Dispose so a non-exiting drain loop would apply it.
            pluginList.Apply(new PluginSelectionByNameIntent(
                pluginList.Current.Confirmed!.MembershipVersion,
                "Alpha.esp",
                true));
        };

        discovery.Complete("Alpha.esp");
        await refresh;

        Assert.True(disposedDuringMembership);
        Assert.True(viewModel.IsProgressVisible);
        Assert.Equal("Scanning plugins... (1/4)", viewModel.ProgressStatus);
        Assert.Equal(25, viewModel.ProgressValue);
        Assert.Empty(viewModel.InformationMessages);
        Assert.False(Assert.Single(viewModel.Plugins).IsSelected);

        pluginList.Invalidate();
        Assert.Single(viewModel.Plugins);
    }

    /// <summary>
    ///     Verifies an exception thrown during activity projection prevents premature revision commit and resets
    ///     active-projection state so subsequent signals recover cleanly.
    /// </summary>
    [Fact]
    public async Task Projection_WhenActivityProjectionThrows_DoesNotCommitRevisionsAndAllowsSubsequentDrain()
    {
        var discovery = new ControlledPluginListGameLoadOrders();
        using var pluginList = new PluginList(discovery);
        var dispatcher = new RecordingThreadDispatcher(hasAccess: false);
        var viewModel = new MainWindowViewModel(dispatcher);
        using var sut = new PluginListPresentationAdapter(pluginList, viewModel, dispatcher);
        Assert.True(dispatcher.RunNext());

        var refresh = pluginList.RefreshAsync(
            PluginListSource.Create(GameRelease.SkyrimSE, discovery.GameDirectory),
            TestContext.Current.CancellationToken);
        await discovery.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(dispatcher.RunNext());
        Assert.True(viewModel.IsProgressVisible);

        discovery.Complete("Alpha.esp");
        await refresh;
        Assert.Equal(1, dispatcher.PendingCount);

        var throwOnce = true;
        var expectedException = new InvalidOperationException("Simulated listener failure during activity clear.");
        viewModel.PropertyChanged += (_, args) =>
        {
            if (throwOnce && args.PropertyName == nameof(MainWindowViewModel.IsProgressVisible))
            {
                throwOnce = false;
                throw expectedException;
            }
        };

        var thrown = Assert.Throws<InvalidOperationException>(() => dispatcher.RunNext());
        Assert.Same(expectedException, thrown);
        Assert.Equal(["Alpha.esp"], viewModel.Plugins.Select(static item => item.Name).ToArray());
        Assert.Empty(viewModel.InformationMessages);

        // Selection-only update preserves Ready's ActivityRevision: because Ready's revisions did not commit when
        // ClearScanningState threw and the active-projection flag reset in finally, the next UI-thread signal applies
        // both the selection and the uncommitted Ready activity.
        dispatcher.HasAccess = true;
        var version = pluginList.Current.Confirmed!.MembershipVersion;
        pluginList.Apply(new PluginSelectionByNameIntent(version, "Alpha.esp", true));

        Assert.True(Assert.Single(viewModel.Plugins).IsSelected);
        Assert.False(viewModel.IsProgressVisible);
        Assert.Equal(["Loaded 1 non-base game plugins"], viewModel.InformationMessages);
    }

    private sealed class SequencedPluginListGameLoadOrders(params AvailablePluginsDiscoveryResult[] results)
        : PluginListGameLoadOrdersStub
    {
        private readonly Queue<AvailablePluginsDiscoveryResult> _results = new(results);

        public string GameDirectory { get; } =
            Path.Combine(Path.GetTempPath(), $"plugin-list-presentation-{Guid.NewGuid():N}");

        /// <inheritdoc />
        public override Task<AvailablePluginsDiscoveryResult> DiscoverAvailablePluginsAsync(
            GameRelease gameRelease,
            string canonicalDataDirectory,
            IProgress<GameLoadOrderDiscoveryProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_results.Dequeue());
        }
    }

    private sealed class ControlledPluginListGameLoadOrders : PluginListGameLoadOrdersStub
    {
        private IProgress<GameLoadOrderDiscoveryProgress>? _progress;
        private readonly TaskCompletionSource<AvailablePluginsDiscoveryResult> _result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string GameDirectory { get; } =
            Path.Combine(Path.GetTempPath(), $"controlled-plugin-list-presentation-{Guid.NewGuid():N}");

        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public override Task<AvailablePluginsDiscoveryResult> DiscoverAvailablePluginsAsync(
            GameRelease gameRelease,
            string canonicalDataDirectory,
            IProgress<GameLoadOrderDiscoveryProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            _progress = progress;
            Started.SetResult(true);
            return _result.Task.WaitAsync(cancellationToken);
        }

        public void ReportProgress(int scannedCount, int totalCount)
        {
            _progress?.Report(new GameLoadOrderDiscoveryProgress(scannedCount, totalCount));
        }

        public void Complete(params string[] pluginNames)
        {
            _result.SetResult(Discovered(pluginNames));
        }

        public void Fault(Exception exception)
        {
            _result.SetException(exception);
        }
    }

    private sealed class OvertakingPluginListGameLoadOrders : PluginListGameLoadOrdersStub
    {
        private readonly TaskCompletionSource<AvailablePluginsDiscoveryResult> _olderResult =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _callCount;
        private IProgress<GameLoadOrderDiscoveryProgress>? _olderProgress;

        public string GameDirectory { get; } =
            Path.Combine(Path.GetTempPath(), $"overtaking-plugin-list-presentation-{Guid.NewGuid():N}");

        public TaskCompletionSource<bool> OlderStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public override Task<AvailablePluginsDiscoveryResult> DiscoverAvailablePluginsAsync(
            GameRelease gameRelease,
            string canonicalDataDirectory,
            IProgress<GameLoadOrderDiscoveryProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _callCount) == 1)
            {
                _olderProgress = progress;
                OlderStarted.SetResult(true);
                // Ignore retirement deliberately so the test can release an obsolete result after the newer terminal state.
                return _olderResult.Task;
            }

            return Task.FromResult(Discovered(["Newer.esp"]));
        }

        public void ReportOlderProgress(int scannedCount, int totalCount)
        {
            _olderProgress?.Report(new GameLoadOrderDiscoveryProgress(scannedCount, totalCount));
        }

        public void CompleteOlder(params string[] pluginNames)
        {
            _olderResult.SetResult(Discovered(pluginNames));
        }
    }

    private sealed class FaultingThreadDispatcher(RecordingThreadDispatcher inner) : IThreadDispatcher
    {
        public Exception? NextPostException { get; set; }

        public void Post(Action action)
        {
            if (NextPostException is { } exception)
            {
                NextPostException = null;
                throw exception;
            }

            inner.Post(action);
        }

        public bool CheckAccess()
        {
            return inner.CheckAccess();
        }
    }
}
