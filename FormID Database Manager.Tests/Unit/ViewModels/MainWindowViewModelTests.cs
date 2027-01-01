#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FormID_Database_Manager.Models;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.Tests.Fakes;
using FormID_Database_Manager.TestUtilities.Mocks;
using FormID_Database_Manager.ViewModels;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Tests.Unit.ViewModels;

public class MainWindowViewModelTests
{
    private readonly MainWindowViewModel _viewModel = new(new SynchronousThreadDispatcher());

    #region Property Change Notification Tests

    /// <summary>
    /// Verifies that a changed projected directory raises its public presentation notification.
    /// </summary>
    [Fact]
    public void ApplyGameContextProjection_ChangedDirectory_RaisesPropertyChanged()
    {
        // Arrange
        var notifiedProperties = new List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        // Act
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            @"C:\Games\Skyrim",
            [@"C:\Games\Skyrim"],
            AdvancedMode.Off);

        // Assert
        Assert.Contains(nameof(MainWindowViewModel.GameDirectory), notifiedProperties);
        Assert.Equal(@"C:\Games\Skyrim", _viewModel.GameDirectory);
    }

    [Fact]
    public void DatabasePath_RaisesPropertyChanged_WhenSet()
    {
        // Arrange
        var propertyName = string.Empty;
        _viewModel.PropertyChanged += (_, args) => propertyName = args.PropertyName;

        // Act
        _viewModel.DatabasePath = @"C:\Database\formids.db";

        // Assert
        Assert.Equal(nameof(MainWindowViewModel.DatabasePath), propertyName);
        Assert.Equal(@"C:\Database\formids.db", _viewModel.DatabasePath);
    }

    [Fact]
    public void FormIdListPath_RaisesPropertyChanged_WhenSet()
    {
        // Arrange
        var propertyName = string.Empty;
        _viewModel.PropertyChanged += (_, args) => propertyName = args.PropertyName;

        // Act
        _viewModel.FormIdListPath = @"C:\Lists\formids.txt";

        // Assert
        Assert.Equal(nameof(MainWindowViewModel.FormIdListPath), propertyName);
        Assert.Equal(@"C:\Lists\formids.txt", _viewModel.FormIdListPath);
    }

    /// <summary>
    ///     Verifies that a changed projected GameRelease raises only its public presentation notification.
    /// </summary>
    [Fact]
    public void ApplyGameContextProjection_ChangedGameRelease_RaisesPropertyChanged()
    {
        // Arrange
        var notifiedProperties = new List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        // Act
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            null,
            [],
            AdvancedMode.Off);

        // Assert
        Assert.Equal([nameof(MainWindowViewModel.SelectedGame)], notifiedProperties);
        Assert.Equal(GameRelease.SkyrimSE, _viewModel.SelectedGame);
    }

    [Fact]
    public void SelectedGame_IsNullByDefault()
    {
        // Assert
        Assert.Null(_viewModel.SelectedGame);
    }

    [Fact]
    public void SelectedDetectedDirectory_IsNullByDefault()
    {
        // Assert
        Assert.Null(_viewModel.SelectedDetectedDirectory);
    }

    /// <summary>
    ///     Verifies that <see cref="MainWindowViewModel.SelectedDetectedDirectory" /> matches only a non-null,
    ///     non-empty game directory appearing verbatim (<see cref="StringComparison.Ordinal" />) in
    ///     <see cref="MainWindowViewModel.DetectedDirectories" /> and projects <see langword="null" /> for null, empty,
    ///     custom, case-mismatched, and custom <c>Data</c> subdirectory paths.
    /// </summary>
    [Fact]
    public void ApplyGameContextProjection_SelectedDetectedDirectory_MatchesExactOrdinalDirectoryOnly()
    {
        const string skyrimRootA = @"C:\Games\Skyrim Special Edition";
        const string skyrimRootB = @"D:\Games\Skyrim Special Edition";
        const string customDirectory = @"E:\Modded\Skyrim Custom";
        const string caseVariantDirectory = @"c:\games\skyrim special edition";
        var customDataDirectory = Path.Combine(skyrimRootA, "Data");

        var notifiedProperties = new List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        // Exact verbatim match in availableDirectories projects that entry and notifies.
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            skyrimRootA,
            [skyrimRootA, skyrimRootB],
            AdvancedMode.Off);
        Assert.Equal(skyrimRootA, _viewModel.SelectedDetectedDirectory);
        Assert.Contains(nameof(MainWindowViewModel.SelectedDetectedDirectory), notifiedProperties);

        // Null game directory projects null even when availableDirectories contains an empty entry.
        notifiedProperties.Clear();
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            null,
            [string.Empty, skyrimRootA],
            AdvancedMode.Off);
        Assert.Null(_viewModel.SelectedDetectedDirectory);
        Assert.Contains(nameof(MainWindowViewModel.SelectedDetectedDirectory), notifiedProperties);

        // Empty game directory projects null even when availableDirectories contains an empty entry.
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            string.Empty,
            [string.Empty, skyrimRootA],
            AdvancedMode.Off);
        Assert.Null(_viewModel.SelectedDetectedDirectory);

        // Custom browsed path outside availableDirectories projects null.
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            customDirectory,
            [skyrimRootA, skyrimRootB],
            AdvancedMode.Off);
        Assert.Null(_viewModel.SelectedDetectedDirectory);

        // Case-mismatched path projects null (strict StringComparison.Ordinal).
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            caseVariantDirectory,
            [skyrimRootA, skyrimRootB],
            AdvancedMode.Off);
        Assert.Null(_viewModel.SelectedDetectedDirectory);

        // Custom Data subdirectory of a detected root projects null.
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            customDataDirectory,
            [skyrimRootA, skyrimRootB],
            AdvancedMode.Off);
        Assert.Null(_viewModel.SelectedDetectedDirectory);

        // Matching another detected directory restores a non-null projection.
        notifiedProperties.Clear();
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            skyrimRootB,
            [skyrimRootA, skyrimRootB],
            AdvancedMode.Off);
        Assert.Equal(skyrimRootB, _viewModel.SelectedDetectedDirectory);
        Assert.Contains(nameof(MainWindowViewModel.SelectedDetectedDirectory), notifiedProperties);
    }

    /// <summary>
    ///     Verifies that inline Game Context projection writes <see cref="MainWindowViewModel.SelectedDetectedDirectory" />
    ///     alongside the other projected scalar properties before mutating
    ///     <see cref="MainWindowViewModel.DetectedDirectories" /> or raising any <c>PropertyChanged</c> notification.
    /// </summary>
    [Fact]
    public void ApplyGameContextProjection_Inline_UpdatesSelectedDetectedDirectoryBeforeCollectionAndPropertyNotifications()
    {
        const string initialDirectory = @"C:\Games\Fallout4";
        const string nextDirectory = @"D:\Games\Skyrim";
        const string siblingDirectory = @"E:\Games\Skyrim";

        _viewModel.ApplyGameContextProjection(
            GameRelease.Fallout4,
            initialDirectory,
            [initialDirectory],
            AdvancedMode.Off);

        var collectionSnapshots = new List<(GameRelease? Game, string Directory, string? SelectedDetected, bool Mode)>();
        var propertySnapshots = new List<(GameRelease? Game, string Directory, string? SelectedDetected, string Directories, bool Mode)>();

        ((INotifyCollectionChanged)_viewModel.DetectedDirectories).CollectionChanged += (_, _) =>
        {
            collectionSnapshots.Add((
                _viewModel.SelectedGame,
                _viewModel.GameDirectory,
                _viewModel.SelectedDetectedDirectory,
                _viewModel.AdvancedMode));
        };

        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainWindowViewModel.SelectedGame)
                or nameof(MainWindowViewModel.GameDirectory)
                or nameof(MainWindowViewModel.SelectedDetectedDirectory)
                or nameof(MainWindowViewModel.AdvancedMode))
            {
                propertySnapshots.Add((
                    _viewModel.SelectedGame,
                    _viewModel.GameDirectory,
                    _viewModel.SelectedDetectedDirectory,
                    string.Join('|', _viewModel.DetectedDirectories),
                    _viewModel.AdvancedMode));
            }
        };

        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            nextDirectory,
            [siblingDirectory, nextDirectory],
            AdvancedMode.On);

        Assert.NotEmpty(collectionSnapshots);
        Assert.All(collectionSnapshots, snapshot => Assert.Equal(
            (GameRelease.SkyrimSE, nextDirectory, nextDirectory, true),
            snapshot));

        Assert.Equal(4, propertySnapshots.Count);
        Assert.All(propertySnapshots, snapshot => Assert.Equal(
            (GameRelease.SkyrimSE, nextDirectory, nextDirectory, $"{siblingDirectory}|{nextDirectory}", true),
            snapshot));
    }

    /// <summary>
    /// Verifies that a complete Game Context projection is queued as one dispatcher action and observed coherently.
    /// </summary>
    [Fact]
    public void ApplyGameContextProjection_OffDispatcher_QueuesOneCoherentUpdate()
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: true);
        var viewModel = new MainWindowViewModel(dispatcher);
        viewModel.ApplyGameContextProjection(
            GameRelease.Fallout4,
            @"C:\OldFallout",
            [@"C:\OldFallout"],
            AdvancedMode.Off);
        var observedSnapshots = new List<(GameRelease? Game, string Directory, string? SelectedDetected, string Directories, bool Mode)>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainWindowViewModel.SelectedGame)
                or nameof(MainWindowViewModel.GameDirectory)
                or nameof(MainWindowViewModel.SelectedDetectedDirectory)
                or nameof(MainWindowViewModel.DetectedDirectories)
                or nameof(MainWindowViewModel.AdvancedMode))
            {
                observedSnapshots.Add((
                    viewModel.SelectedGame,
                    viewModel.GameDirectory,
                    viewModel.SelectedDetectedDirectory,
                    string.Join('|', viewModel.DetectedDirectories),
                    viewModel.AdvancedMode));
            }
        };
        dispatcher.HasAccess = false;

        viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            null,
            [@"D:\Skyrim", @"C:\Skyrim"],
            AdvancedMode.On);

        Assert.Equal(1, dispatcher.PostCount);
        Assert.Equal(GameRelease.Fallout4, viewModel.SelectedGame);
        Assert.Equal(@"C:\OldFallout", viewModel.GameDirectory);
        Assert.Equal(@"C:\OldFallout", viewModel.SelectedDetectedDirectory);
        Assert.Equal([@"C:\OldFallout"], viewModel.DetectedDirectories);
        Assert.False(viewModel.AdvancedMode);

        dispatcher.DrainPostedActions(hasAccessDuringDrain: true);

        Assert.Equal(GameRelease.SkyrimSE, viewModel.SelectedGame);
        Assert.Equal(string.Empty, viewModel.GameDirectory);
        Assert.Null(viewModel.SelectedDetectedDirectory);
        Assert.Equal([@"D:\Skyrim", @"C:\Skyrim"], viewModel.DetectedDirectories);
        Assert.True(viewModel.AdvancedMode);
        Assert.NotEmpty(observedSnapshots);
        Assert.All(observedSnapshots, snapshot => Assert.Equal(
            (GameRelease.SkyrimSE, string.Empty, (string?)null, @"D:\Skyrim|C:\Skyrim", true),
            snapshot));
    }

    /// <summary>
    ///     Verifies the game dropdown is exactly the Supported GameRelease table projected in table order. Which
    ///     releases appear, and in what order, is the table's responsibility now, and its own tests pin both.
    /// </summary>
    [Fact]
    public void AvailableGames_ProjectsTheSupportedGameReleaseTable()
    {
        Assert.Equal(
            SupportedGameReleases.All.Select(supported => supported.Release),
            _viewModel.AvailableGames);
    }

    [Fact]
    public void DetectedDirectories_InitializesAsEmptyCollection()
    {
        // Assert
        Assert.NotNull(_viewModel.DetectedDirectories);
        Assert.Empty(_viewModel.DetectedDirectories);
    }

    /// <summary>
    /// Verifies that available directories retain one ordered, read-only presentation collection across projections.
    /// </summary>
    [Fact]
    public void DetectedDirectories_CompleteProjections_PreserveStableReadOnlyOrderedMembership()
    {
        var property = typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.DetectedDirectories));
        var originalProjection = _viewModel.DetectedDirectories;

        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            @"D:\Skyrim",
            [@"D:\Skyrim", @"C:\Skyrim"],
            AdvancedMode.Off);

        Assert.NotNull(property);
        Assert.Equal(typeof(ReadOnlyObservableCollection<string>), property.PropertyType);
        Assert.Null(property.SetMethod);
        Assert.Same(originalProjection, _viewModel.DetectedDirectories);
        Assert.Equal([@"D:\Skyrim", @"C:\Skyrim"], _viewModel.DetectedDirectories);

        _viewModel.ApplyGameContextProjection(
            GameRelease.Fallout4,
            @"E:\Fallout4",
            [@"E:\Fallout4", @"B:\Fallout4"],
            AdvancedMode.On);

        Assert.Same(originalProjection, _viewModel.DetectedDirectories);
        Assert.Equal([@"E:\Fallout4", @"B:\Fallout4"], _viewModel.DetectedDirectories);
        var collection = Assert.IsAssignableFrom<ICollection<string>>(_viewModel.DetectedDirectories);
        Assert.True(collection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => collection.Add(@"Z:\Injected"));
    }

    /// <summary>
    ///     Verifies that updating available directories without changing any projected scalar property updates
    ///     <see cref="MainWindowViewModel.DetectedDirectories" /> without raising spurious <c>PropertyChanged</c>
    ///     notifications.
    /// </summary>
    [Fact]
    public void ApplyGameContextProjection_ChangedDetectedDirectoriesOnly_DoesNotRaisePropertyChanged()
    {
        var notifiedProperties = new List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        _viewModel.ApplyGameContextProjection(
            null,
            null,
            [@"C:\Games\Fallout4", @"D:\Games\Fallout4"],
            AdvancedMode.Off);

        Assert.Equal([@"C:\Games\Fallout4", @"D:\Games\Fallout4"], _viewModel.DetectedDirectories);
        Assert.Null(_viewModel.SelectedDetectedDirectory);
        Assert.Empty(notifiedProperties);
    }

    /// <summary>
    ///     Verifies that when <see cref="MainWindowViewModel.DetectedDirectories" /> is repopulated while a non-null
    ///     <see cref="MainWindowViewModel.SelectedDetectedDirectory" /> survives, <c>PropertyChanged</c> is re-raised
    ///     for <see cref="MainWindowViewModel.SelectedDetectedDirectory" /> after repopulation completes so bound
    ///     dropdowns recover from the collection reset.
    /// </summary>
    [Fact]
    public void ApplyGameContextProjection_AvailableDirectoriesChangeWhileSelectionSurvives_RenotifiesSelectedDetectedDirectoryAfterRepopulation()
    {
        const string dirA = @"C:\Games\Skyrim Special Edition";
        const string dirB = @"D:\Games\Skyrim Special Edition";
        const string dirC = @"E:\Games\Skyrim Special Edition";

        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            dirA,
            [dirA, dirB],
            AdvancedMode.Off);

        var timeline = new List<string>();
        var notifiedProperties = new List<string>();
        string[]? directoriesWhenNotified = null;

        ((INotifyCollectionChanged)_viewModel.DetectedDirectories).CollectionChanged += (_, args) =>
        {
            timeline.Add($"CollectionChanged:{args.Action}");
        };
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                timeline.Add($"PropertyChanged:{args.PropertyName}");
                notifiedProperties.Add(args.PropertyName);
                if (args.PropertyName == nameof(MainWindowViewModel.SelectedDetectedDirectory))
                {
                    directoriesWhenNotified = [.. _viewModel.DetectedDirectories];
                }
            }
        };

        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            dirA,
            [dirC, dirA],
            AdvancedMode.Off);

        Assert.Equal(dirA, _viewModel.SelectedDetectedDirectory);
        Assert.Equal([dirC, dirA], _viewModel.DetectedDirectories);
        Assert.Equal([nameof(MainWindowViewModel.SelectedDetectedDirectory)], notifiedProperties);
        Assert.NotNull(directoriesWhenNotified);
        Assert.Equal([dirC, dirA], directoriesWhenNotified);
        Assert.Equal(
            [
                "CollectionChanged:Reset",
                "CollectionChanged:Add",
                "CollectionChanged:Add",
                $"PropertyChanged:{nameof(MainWindowViewModel.SelectedDetectedDirectory)}"
            ],
            timeline);
    }

    /// <summary>
    ///     Verifies that <see cref="MainWindowViewModel.SelectedDetectedDirectory" /> raises no <c>PropertyChanged</c>
    ///     notification when a projection is unchanged or when <see cref="MainWindowViewModel.DetectedDirectories" />
    ///     changes while <see cref="MainWindowViewModel.SelectedDetectedDirectory" /> remains <see langword="null" />.
    /// </summary>
    [Fact]
    public void ApplyGameContextProjection_UnchangedOrNullSelectionAcrossDirectoryListChange_DoesNotNotifySelectedDetectedDirectory()
    {
        const string dirA = @"C:\Games\Skyrim Special Edition";
        const string dirB = @"D:\Games\Skyrim Special Edition";
        const string customDirectory = @"E:\Modded\Skyrim Custom";

        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            dirA,
            [dirA, dirB],
            AdvancedMode.Off);

        var notifiedProperties = new List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        // Re-applying the exact same projection with a non-null SelectedDetectedDirectory stays silent.
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            dirA,
            [dirA, dirB],
            AdvancedMode.Off);
        Assert.Equal(dirA, _viewModel.SelectedDetectedDirectory);
        Assert.Empty(notifiedProperties);

        // Switching to a custom directory drops SelectedDetectedDirectory to null.
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            customDirectory,
            [dirA],
            AdvancedMode.Off);
        Assert.Null(_viewModel.SelectedDetectedDirectory);

        // Changing availableDirectories while SelectedDetectedDirectory remains null stays silent.
        notifiedProperties.Clear();
        _viewModel.ApplyGameContextProjection(
            GameRelease.SkyrimSE,
            customDirectory,
            [dirA, dirB],
            AdvancedMode.Off);
        Assert.Equal([dirA, dirB], _viewModel.DetectedDirectories);
        Assert.Null(_viewModel.SelectedDetectedDirectory);
        Assert.Empty(notifiedProperties);
    }

    /// <summary>
    /// Verifies that a changed projected Advanced Mode raises its public presentation notification.
    /// </summary>
    [Fact]
    public void ApplyGameContextProjection_ChangedAdvancedMode_RaisesPropertyChanged()
    {
        // Arrange
        var propertyName = string.Empty;
        _viewModel.PropertyChanged += (_, args) => propertyName = args.PropertyName;

        // Act
        _viewModel.ApplyGameContextProjection(
            null,
            null,
            [],
            AdvancedMode.On);

        // Assert
        Assert.Equal(nameof(MainWindowViewModel.AdvancedMode), propertyName);
        Assert.True(_viewModel.AdvancedMode);
    }

    [Fact]
    public void UpdateMode_RaisesPropertyChanged_WhenSet()
    {
        // Arrange
        var propertyName = string.Empty;
        _viewModel.PropertyChanged += (_, args) => propertyName = args.PropertyName;

        // Act
        _viewModel.UpdateMode = true;

        // Assert
        Assert.Equal(nameof(MainWindowViewModel.UpdateMode), propertyName);
        Assert.True(_viewModel.UpdateMode);
    }

    /// <summary>
    ///     Verifies the Dry Run toggle is settable and notifies, as the checkbox two-way bound to it needs.
    /// </summary>
    [Fact]
    public void DryRun_RaisesPropertyChanged_WhenSet()
    {
        // Arrange
        var propertyName = string.Empty;
        _viewModel.PropertyChanged += (_, args) => propertyName = args.PropertyName;

        // Act
        _viewModel.DryRun = true;

        // Assert
        Assert.Equal(nameof(MainWindowViewModel.DryRun), propertyName);
        Assert.True(_viewModel.DryRun);
    }

    /// <summary>
    ///     Verifies a fresh ViewModel does not start in Dry Run, so pressing Process writes records by default.
    /// </summary>
    [Fact]
    public void DryRun_NewViewModel_IsOff()
    {
        Assert.False(_viewModel.DryRun);
    }

    [Fact]
    public void Properties_DoNotRaisePropertyChanged_WhenSetToSameValue()
    {
        // Arrange
        _viewModel.DatabasePath = "TestPath";
        var eventRaised = false;
        _viewModel.PropertyChanged += (_, _) => eventRaised = true;

        // Act
        _viewModel.DatabasePath = "TestPath"; // Same value

        // Assert
        Assert.False(eventRaised);
    }

    [Fact]
    public void FormIdListPath_SetToSameValue_DoesNotRaisePropertyChanged()
    {
        // Arrange
        _viewModel.FormIdListPath = @"C:\Lists\formids.txt";
        var eventRaised = false;
        _viewModel.PropertyChanged += (_, _) => eventRaised = true;

        // Act
        _viewModel.FormIdListPath = @"C:\Lists\formids.txt";

        // Assert
        Assert.False(eventRaised);
        Assert.Equal(@"C:\Lists\formids.txt", _viewModel.FormIdListPath);
    }

    [Fact]
    public void PathProperties_NewViewModel_DefaultToEmptyString()
    {
        Assert.Equal(string.Empty, _viewModel.DatabasePath);
        Assert.Equal(string.Empty, _viewModel.FormIdListPath);
    }

    #endregion

    #region Filtering Tests

    [Fact]
    public void PluginFilter_UpdatesFilteredPlugins_WhenChanged()
    {
        // Arrange
        ProjectPlugins(_viewModel, "Plugin1.esp", "Plugin2.esp", "TestMod.esp");

        // Act
        _viewModel.PluginFilter = "Plugin";

        // Assert
        Assert.Equal(2, _viewModel.FilteredPlugins.Count);
        Assert.All(_viewModel.FilteredPlugins, p => Assert.Contains("Plugin", p.Name));
    }

    [Fact]
    public void ApplyFilter_FiltersCaseInsensitive()
    {
        // Arrange
        ProjectPlugins(_viewModel, "PLUGIN.esp", "plugin.esp", "PlUgIn.esp");

        // Act
        _viewModel.PluginFilter = "plugin";

        // Assert
        Assert.Equal(3, _viewModel.FilteredPlugins.Count);
    }

    [Fact]
    public void ApplyFilter_ShowsAllPlugins_WhenFilterIsEmpty()
    {
        // Arrange
        ProjectPlugins(_viewModel, "Plugin1.esp", "Plugin2.esp");
        _viewModel.PluginFilter = "Test";

        // Act
        _viewModel.PluginFilter = "";

        // Assert
        Assert.Equal(_viewModel.Plugins.Count, _viewModel.FilteredPlugins.Count);
    }

    [Fact]
    public void ApplyFilter_ShowsAllPlugins_WhenFilterIsWhitespace()
    {
        // Arrange
        ProjectPlugins(_viewModel, "Plugin1.esp", "Plugin2.esp");

        // Act
        _viewModel.PluginFilter = "   ";

        // Assert
        Assert.Equal(_viewModel.Plugins.Count, _viewModel.FilteredPlugins.Count);
    }

    /// <summary>
    ///     Verifies filtering changes visibility only and restores projected order, instances, selection, and identity.
    /// </summary>
    [Fact]
    public void PluginFilter_HideShow_PreservesPluginListOrderInstancesAndProjectedSelection()
    {
        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 7,
            pluginNames: ["First.esp", "Second.esp", "Third.esp"],
            selectedPluginNames: ["First.esp", "Third.esp"]));
        var first = _viewModel.Plugins[0];
        var second = _viewModel.Plugins[1];
        var third = _viewModel.Plugins[2];

        _viewModel.PluginFilter = "Second";

        Assert.Same(second, Assert.Single(_viewModel.FilteredPlugins));

        _viewModel.PluginFilter = string.Empty;

        Assert.Equal([first, second, third], _viewModel.FilteredPlugins);
        Assert.True(_viewModel.FilteredPlugins[0].IsSelected);
        Assert.False(_viewModel.FilteredPlugins[1].IsSelected);
        Assert.True(_viewModel.FilteredPlugins[2].IsSelected);
        Assert.All(_viewModel.FilteredPlugins, plugin => Assert.Equal(7, plugin.MembershipVersion));
    }

    /// <summary>
    ///     Verifies <see cref="MainWindowViewModel.ApplyPluginProjection" /> builds projected items with case-insensitive
    ///     selection, records membership versions across non-empty and empty-to-empty transitions, and clears on null.
    /// </summary>
    [Fact]
    public void ApplyPluginProjection_MembershipTransitions_ProjectsItemsVersionsAndClearsOnNull()
    {
        Assert.Null(_viewModel.ProjectedMembershipVersion);

        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 3,
            pluginNames: ["First.esp", "Second.esp"],
            selectedPluginNames: ["SECOND.ESP"]));

        Assert.Equal(3, _viewModel.ProjectedMembershipVersion);
        Assert.Equal(2, _viewModel.Plugins.Count);
        Assert.Equal("First.esp", _viewModel.Plugins[0].Name);
        Assert.False(_viewModel.Plugins[0].IsSelected);
        Assert.Equal(3, _viewModel.Plugins[0].MembershipVersion);
        Assert.Equal("Second.esp", _viewModel.Plugins[1].Name);
        Assert.True(_viewModel.Plugins[1].IsSelected);
        Assert.Equal(3, _viewModel.Plugins[1].MembershipVersion);
        Assert.Equal(_viewModel.Plugins, _viewModel.FilteredPlugins);

        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(membershipVersion: 4, pluginNames: []));

        Assert.Equal(4, _viewModel.ProjectedMembershipVersion);
        Assert.Empty(_viewModel.Plugins);
        Assert.Empty(_viewModel.FilteredPlugins);

        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(membershipVersion: 5, pluginNames: []));

        Assert.Equal(5, _viewModel.ProjectedMembershipVersion);
        Assert.Empty(_viewModel.Plugins);
        Assert.Empty(_viewModel.FilteredPlugins);

        _viewModel.ApplyPluginProjection(null);

        Assert.Null(_viewModel.ProjectedMembershipVersion);
        Assert.Empty(_viewModel.Plugins);
        Assert.Empty(_viewModel.FilteredPlugins);
    }

    /// <summary>
    ///     Verifies selection-only updates with matching membership version and ordered names mutate
    ///     <see cref="PluginListItem.IsSelected" /> in place, preserving item instances and avoiding
    ///     <see cref="MainWindowViewModel.FilteredPlugins" /> rebuilds.
    /// </summary>
    [Fact]
    public void ApplyPluginProjection_SameVersionAndOrderedNames_UpdatesSelectionInPlaceWithoutRebuildingFilteredPlugins()
    {
        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 7,
            pluginNames: ["First.esp", "Second.esp"],
            selectedPluginNames: ["First.esp"]));
        var originalFirst = _viewModel.Plugins[0];
        var originalSecond = _viewModel.Plugins[1];
        _viewModel.PluginFilter = "Second";
        Assert.Same(originalSecond, Assert.Single(_viewModel.FilteredPlugins));

        var filteredCollectionChangedCount = 0;
        ((INotifyCollectionChanged)_viewModel.FilteredPlugins).CollectionChanged += (_, _) =>
            filteredCollectionChangedCount++;

        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 7,
            pluginNames: ["First.esp", "Second.esp"],
            selectedPluginNames: ["second.ESP"]));

        Assert.Equal(0, filteredCollectionChangedCount);
        Assert.Same(originalFirst, _viewModel.Plugins[0]);
        Assert.Same(originalSecond, _viewModel.Plugins[1]);
        Assert.False(originalFirst.IsSelected);
        Assert.True(originalSecond.IsSelected);
        Assert.Same(originalSecond, Assert.Single(_viewModel.FilteredPlugins));
    }

    /// <summary>
    ///     Verifies a newer membership version or changed ordered Plugin names rebuild projected items and reapply
    ///     the active filter.
    /// </summary>
    [Fact]
    public void ApplyPluginProjection_DifferentVersionOrOrderedNames_ReplacesItemsAndReappliesFilter()
    {
        _viewModel.PluginFilter = "Second";
        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 7,
            pluginNames: ["First.esp", "Second.esp"],
            selectedPluginNames: ["First.esp"]));
        var v7First = _viewModel.Plugins[0];
        var v7Second = _viewModel.Plugins[1];
        Assert.Same(v7Second, Assert.Single(_viewModel.FilteredPlugins));

        // Same names, newer membership version must rebuild items so MembershipVersion updates.
        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 8,
            pluginNames: ["First.esp", "Second.esp"],
            selectedPluginNames: ["Second.esp"]));

        Assert.Equal(8, _viewModel.ProjectedMembershipVersion);
        Assert.NotSame(v7First, _viewModel.Plugins[0]);
        Assert.NotSame(v7Second, _viewModel.Plugins[1]);
        Assert.All(_viewModel.Plugins, item => Assert.Equal(8, item.MembershipVersion));
        var v8Second = Assert.Single(_viewModel.FilteredPlugins);
        Assert.Same(_viewModel.Plugins[1], v8Second);
        Assert.True(v8Second.IsSelected);

        // Same version, different order or casing must also rebuild items.
        _viewModel.PluginFilter = string.Empty;
        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 8,
            pluginNames: ["Second.esp", "first.esp"],
            selectedPluginNames: ["First.esp"]));

        Assert.NotSame(v8Second, _viewModel.Plugins[0]);
        Assert.Equal(["Second.esp", "first.esp"], _viewModel.FilteredPlugins.Select(static p => p.Name));
        Assert.False(_viewModel.FilteredPlugins[0].IsSelected);
        Assert.True(_viewModel.FilteredPlugins[1].IsSelected);
    }

    /// <summary>
    ///     Verifies <see cref="MainWindowViewModel.ApplyPluginProjection" /> posts off-thread calls through the owning
    ///     dispatcher and applies both membership updates and null clears only when drained.
    /// </summary>
    [Fact]
    public void ApplyPluginProjection_OffDispatcher_PostsAndAppliesSnapshotOnDrain()
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: true);
        var viewModel = new MainWindowViewModel(dispatcher);
        viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(membershipVersion: 1, pluginNames: ["Old.esp"]));
        Assert.Equal(0, dispatcher.PostCount);

        dispatcher.HasAccess = false;
        viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 2,
            pluginNames: ["New.esp"],
            selectedPluginNames: ["New.esp"]));

        Assert.Equal(1, dispatcher.PostCount);
        Assert.Equal(1, viewModel.ProjectedMembershipVersion);
        Assert.Equal("Old.esp", Assert.Single(viewModel.Plugins).Name);
        Assert.Equal("Old.esp", Assert.Single(viewModel.FilteredPlugins).Name);

        dispatcher.DrainPostedActions(hasAccessDuringDrain: true);

        Assert.Equal(2, viewModel.ProjectedMembershipVersion);
        var projected = Assert.Single(viewModel.Plugins);
        Assert.Equal("New.esp", projected.Name);
        Assert.True(projected.IsSelected);
        Assert.Equal(2, projected.MembershipVersion);
        Assert.Same(projected, Assert.Single(viewModel.FilteredPlugins));

        viewModel.ApplyPluginProjection(null);

        Assert.Equal(2, dispatcher.PostCount);
        Assert.Equal(2, viewModel.ProjectedMembershipVersion);
        Assert.Single(viewModel.Plugins);

        dispatcher.DrainPostedActions(hasAccessDuringDrain: true);

        Assert.Null(viewModel.ProjectedMembershipVersion);
        Assert.Empty(viewModel.Plugins);
        Assert.Empty(viewModel.FilteredPlugins);
    }

    /// <summary>
    ///     Verifies <see cref="MainWindowViewModel.FilteredPlugins" /> is the stable public read-only Plugin
    ///     collection, while <see cref="MainWindowViewModel.Plugins" /> is an internal plain read-only list wrapper
    ///     that rejects consumer mutation without carrying unused observable collection notifications (ADR-0017).
    /// </summary>
    [Fact]
    public void FilteredPlugins_PublicContract_ExposesReadOnlyProjectionAndKeepsPluginsInternalReadOnly()
    {
        var filteredProperty = typeof(MainWindowViewModel)
            .GetProperty(nameof(MainWindowViewModel.FilteredPlugins), BindingFlags.Instance | BindingFlags.Public);
        Assert.NotNull(filteredProperty);
        Assert.Equal(typeof(ReadOnlyObservableCollection<PluginListItem>), filteredProperty.PropertyType);
        Assert.Null(filteredProperty.SetMethod);
        var filteredCollection = Assert.IsAssignableFrom<ICollection<PluginListItem>>(_viewModel.FilteredPlugins);
        Assert.True(filteredCollection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => filteredCollection.Add(new PluginListItem { Name = "Injected.esp" }));

        var originalPlugins = _viewModel.Plugins;
        Assert.Null(typeof(MainWindowViewModel)
            .GetProperty(nameof(MainWindowViewModel.Plugins), BindingFlags.Instance | BindingFlags.Public));
        Assert.False(_viewModel.Plugins is INotifyCollectionChanged);
        var internalCollection = Assert.IsAssignableFrom<ICollection<PluginListItem>>(_viewModel.Plugins);
        Assert.True(internalCollection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => internalCollection.Add(new PluginListItem { Name = "Injected.esp" }));

        ProjectPlugins(_viewModel, "First.esp");
        Assert.Same(originalPlugins, _viewModel.Plugins);
    }

    #endregion

    #region Message Management Tests

    /// <summary>
    ///     Verifies that each message lands in the Message List it names and in no other.
    /// </summary>
    [Fact]
    public void AddMessage_OneMessagePerList_AddsEachToOnlyItsList()
    {
        _viewModel.AddMessage(MessageList.Error, "Test error");
        _viewModel.AddMessage(MessageList.Warning, "Test warning");
        _viewModel.AddMessage(MessageList.Information, "Test information");

        Assert.Equal(["Test error"], _viewModel.ErrorMessages);
        Assert.Equal(["Test warning"], _viewModel.WarningMessages);
        Assert.Equal(["Test information"], _viewModel.InformationMessages);
    }

    /// <summary>
    ///     Verifies the fixed cap on the error list: an eleventh message drops the oldest.
    /// </summary>
    [Fact]
    public void AddMessage_ElevenErrors_KeepsTheTenMostRecent()
    {
        AssertElevenMessagesKeepTheTenMostRecent(MessageList.Error, () => _viewModel.ErrorMessages);
    }

    /// <summary>
    ///     Verifies the fixed cap on the warning list: an eleventh message drops the oldest.
    /// </summary>
    [Fact]
    public void AddMessage_ElevenWarnings_KeepsTheTenMostRecent()
    {
        AssertElevenMessagesKeepTheTenMostRecent(MessageList.Warning, () => _viewModel.WarningMessages);
    }

    /// <summary>
    ///     Verifies the fixed cap on the information list: an eleventh message drops the oldest.
    /// </summary>
    [Fact]
    public void AddMessage_ElevenInformationMessages_KeepsTheTenMostRecent()
    {
        AssertElevenMessagesKeepTheTenMostRecent(MessageList.Information, () => _viewModel.InformationMessages);
    }

    /// <summary>
    ///     Verifies that an append made off the dispatcher's thread is posted rather than applied in place, so every
    ///     Message List mutation runs on the one thread that owns the lists.
    /// </summary>
    [Fact]
    public void AddMessage_WithoutDispatcherAccess_AppendsOnlyWhenThePostedActionRuns()
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: false);
        var viewModel = new MainWindowViewModel(dispatcher);

        viewModel.AddMessage(MessageList.Warning, "Posted warning");

        Assert.Equal(1, dispatcher.PostCount);
        Assert.Empty(viewModel.WarningMessages);

        dispatcher.DrainPostedActions(hasAccessDuringDrain: true);

        Assert.Equal(["Posted warning"], viewModel.WarningMessages);
    }

    /// <summary>
    ///     Verifies that a value naming no Message List is refused and adds nothing anywhere.
    /// </summary>
    [Fact]
    public void AddMessage_UndefinedList_ThrowsArgumentOutOfRangeException()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => _viewModel.AddMessage((MessageList)42, "Lost message"));

        Assert.Equal("list", exception.ParamName);
        Assert.Empty(_viewModel.ErrorMessages);
        Assert.Empty(_viewModel.WarningMessages);
        Assert.Empty(_viewModel.InformationMessages);
    }

    /// <summary>
    ///     Verifies that an off-thread caller naming no Message List is refused where it called, rather than posting
    ///     work that would fail later on the dispatcher's thread, away from the caller that made the mistake.
    /// </summary>
    [Fact]
    public void AddMessage_UndefinedListWithoutDispatcherAccess_ThrowsWithoutPosting()
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: false);
        var viewModel = new MainWindowViewModel(dispatcher);

        Assert.Throws<ArgumentOutOfRangeException>(() => viewModel.AddMessage((MessageList)42, "Lost message"));

        Assert.Equal(0, dispatcher.PostCount);
    }

    /// <summary>
    ///     Verifies the start-over rule: errors, warnings, and information are all cleared (#95).
    /// </summary>
    [Fact]
    public void ClearMessageLists_AllListsHoldMessages_ClearsEveryList()
    {
        _viewModel.AddMessage(MessageList.Error, "Stale error");
        _viewModel.AddMessage(MessageList.Warning, "Stale warning");
        _viewModel.AddMessage(MessageList.Information, "Earlier information");

        _viewModel.ClearMessageLists();

        Assert.Empty(_viewModel.ErrorMessages);
        Assert.Empty(_viewModel.WarningMessages);
        Assert.Empty(_viewModel.InformationMessages);
        Assert.False(_viewModel.HasErrorMessages);
        Assert.False(_viewModel.HasWarningMessages);
        Assert.False(_viewModel.HasInformationMessages);
    }

    /// <summary>
    ///     Verifies that starting over off the dispatcher's thread follows the same dispatch rule as appending: it is
    ///     posted, and the lists change only when the posted action runs.
    /// </summary>
    [Fact]
    public void ClearMessageLists_WithoutDispatcherAccess_ClearsOnlyWhenThePostedActionRuns()
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: true);
        var viewModel = new MainWindowViewModel(dispatcher);
        viewModel.AddMessage(MessageList.Error, "Stale error");
        viewModel.AddMessage(MessageList.Warning, "Stale warning");
        viewModel.AddMessage(MessageList.Information, "Earlier information");
        dispatcher.HasAccess = false;

        viewModel.ClearMessageLists();

        Assert.Equal(1, dispatcher.PostCount);
        Assert.Equal(["Stale error"], viewModel.ErrorMessages);
        Assert.Equal(["Stale warning"], viewModel.WarningMessages);
        Assert.Equal(["Earlier information"], viewModel.InformationMessages);

        dispatcher.DrainPostedActions(hasAccessDuringDrain: true);

        Assert.Empty(viewModel.ErrorMessages);
        Assert.Empty(viewModel.WarningMessages);
        Assert.Empty(viewModel.InformationMessages);
    }

    [Fact]
    public async Task AddMessages_WorksFromBackgroundThread()
    {
        // Arrange
        var errorAdded = false;
        var infoAdded = false;
        var warningAdded = false;

        // Act - Add messages from background thread
        await Task.Run(() =>
        {
            _viewModel.AddMessage(MessageList.Error, "Background error");
            errorAdded = true;
            _viewModel.AddMessage(MessageList.Information, "Background info");
            infoAdded = true;
            _viewModel.AddMessage(MessageList.Warning, "Background warning");
            warningAdded = true;
        }, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(errorAdded);
        Assert.True(infoAdded);
        Assert.True(warningAdded);
        Assert.Contains("Background error", _viewModel.ErrorMessages);
        Assert.Contains("Background info", _viewModel.InformationMessages);
        Assert.Contains("Background warning", _viewModel.WarningMessages);
    }

    #endregion

    #region Workflow Activity Precedence Tests

    /// <summary>
    /// Verifies the Workflow Activity precedence rule as a truth table over both projected facts: run activity owns
    /// the progress channel while it is active, scan activity shows otherwise, and neither active shows nothing.
    /// </summary>
    /// <param name="runActive">Whether run activity is projected as active.</param>
    /// <param name="scanActive">Whether scan activity is projected as active.</param>
    /// <param name="expectedStatus">The status the channel is expected to show.</param>
    /// <param name="expectedValue">The progress value the channel is expected to show.</param>
    /// <param name="expectedVisible">Whether the channel is expected to be visible at all.</param>
    [Theory]
    [InlineData(false, false, "", 0d, false)]
    [InlineData(true, false, "Processing User.esp", 40d, true)]
    [InlineData(false, true, "Scanning plugins... (3/12)", 25d, true)]
    [InlineData(true, true, "Processing User.esp", 40d, true)]
    public void ActivityProjections_Precedence_ShowsTheWinningActivityOnTheChannel(
        bool runActive,
        bool scanActive,
        string expectedStatus,
        double expectedValue,
        bool expectedVisible)
    {
        _viewModel.ApplyRunActivityProjection(
            runActive ? new ActivityProjection(true, "Processing User.esp", 40) : ActivityProjection.None);
        _viewModel.ApplyScanActivityProjection(
            scanActive ? new ActivityProjection(true, "Scanning plugins... (3/12)", 25) : ActivityProjection.None);

        Assert.Equal(expectedStatus, _viewModel.ProgressStatus);
        Assert.Equal(expectedValue, _viewModel.ProgressValue);
        Assert.Equal(expectedVisible, _viewModel.IsProgressVisible);
    }

    /// <summary>
    /// Verifies the end-of-run case the precedence rule exists to make correct: a run clearing its activity while a
    /// Plugin List refresh is still scanning falls back to the refresh rather than blanking the channel.
    /// </summary>
    [Fact]
    public void ApplyRunActivityProjection_ClearedWhileScanActive_FallsBackToScanActivity()
    {
        _viewModel.ApplyScanActivityProjection(new ActivityProjection(true, "Scanning plugins... (3/12)", 25));
        _viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Processing User.esp", 40));

        _viewModel.ApplyRunActivityProjection(ActivityProjection.None);

        Assert.Equal("Scanning plugins... (3/12)", _viewModel.ProgressStatus);
        Assert.Equal(25, _viewModel.ProgressValue);
        Assert.True(_viewModel.IsProgressVisible);
    }

    /// <summary>
    /// Verifies that scan activity arriving mid-run cannot displace the run's report, which is the collision this
    /// projection exists to arbitrate.
    /// </summary>
    [Fact]
    public void ApplyScanActivityProjection_WhileRunActive_RaisesNoChannelNotification()
    {
        _viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Processing User.esp", 40));
        var notifiedProperties = new List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        _viewModel.ApplyScanActivityProjection(new ActivityProjection(true, "Scanning plugins...", 0));

        Assert.Empty(notifiedProperties);
        Assert.Equal("Processing User.esp", _viewModel.ProgressStatus);
        Assert.Equal(40, _viewModel.ProgressValue);
    }

    /// <summary>
    /// Verifies that a changed channel raises every derived notification the Main Window binds to.
    /// </summary>
    [Fact]
    public void ApplyScanActivityProjection_ChangedChannel_RaisesDerivedNotifications()
    {
        var notifiedProperties = new List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        _viewModel.ApplyScanActivityProjection(new ActivityProjection(true, "Scanning plugins...", 10));

        Assert.Contains(nameof(MainWindowViewModel.ProgressStatus), notifiedProperties);
        Assert.Contains(nameof(MainWindowViewModel.ProgressValue), notifiedProperties);
        Assert.Contains(nameof(MainWindowViewModel.IsProgressVisible), notifiedProperties);
    }

    /// <summary>
    /// Verifies that the process button caption is derived from run activity alone, so presentation owns the wording
    /// of a control whose meaning comes from a single boolean.
    /// </summary>
    [Fact]
    public void ProcessButtonText_DerivedFromRunActivity_TracksWhetherARunIsActive()
    {
        Assert.Equal("Process FormIDs", _viewModel.ProcessButtonText);
        var notifiedProperties = new List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        _viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Initializing...", 0));

        Assert.Equal("Cancel Processing", _viewModel.ProcessButtonText);
        Assert.Contains(nameof(MainWindowViewModel.ProcessButtonText), notifiedProperties);

        _viewModel.ApplyRunActivityProjection(ActivityProjection.None);

        Assert.Equal("Process FormIDs", _viewModel.ProcessButtonText);
    }

    /// <summary>
    /// Verifies that scan activity leaves the process button alone: only run activity decides what pressing it means.
    /// </summary>
    [Fact]
    public void ProcessButtonText_ScanActivityProjected_StaysAtItsIdleCaption()
    {
        _viewModel.ApplyScanActivityProjection(new ActivityProjection(true, "Scanning plugins...", 0));

        Assert.Equal("Process FormIDs", _viewModel.ProcessButtonText);
    }

    /// <summary>
    /// Verifies that an off-thread projection is marshalled as one posted action, so no observer can read a status
    /// from one snapshot paired with a value from another.
    /// </summary>
    /// <param name="projectRunActivity">Whether the run activity seam is exercised rather than the scan seam.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ActivityProjection_WithoutDispatcherAccess_AppliesAsOnePostedAction(bool projectRunActivity)
    {
        var dispatcher = new RecordingThreadDispatcher(false);
        var viewModel = new MainWindowViewModel(dispatcher);
        var activity = new ActivityProjection(true, "Working...", 60);

        if (projectRunActivity)
        {
            viewModel.ApplyRunActivityProjection(activity);
        }
        else
        {
            viewModel.ApplyScanActivityProjection(activity);
        }

        Assert.Equal(1, dispatcher.PostCount);
        Assert.Equal(string.Empty, viewModel.ProgressStatus);

        dispatcher.DrainPostedActions(true);

        Assert.Equal("Working...", viewModel.ProgressStatus);
        Assert.Equal(60, viewModel.ProgressValue);
    }

    /// <summary>
    ///     Verifies that an off-thread run activity update queued before an inline UI-thread cancellation write cannot
    ///     overwrite <c>"Cancelling..."</c> when the dispatcher later drains (#60).
    /// </summary>
    [Fact]
    public void ApplyRunActivityProjection_InlineCancelAfterQueuedOffThreadUpdate_DoesNotOverwriteCancelling()
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: false);
        var viewModel = new MainWindowViewModel(dispatcher);

        viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Ingesting 40%", 40));

        Assert.Equal(1, dispatcher.PendingCount);
        Assert.Equal(string.Empty, viewModel.ProgressStatus);

        dispatcher.HasAccess = true;
        viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Cancelling...", 40));

        Assert.True(viewModel.IsProgressVisible);
        Assert.Equal("Cancelling...", viewModel.ProgressStatus);
        Assert.Equal(40, viewModel.ProgressValue);
        Assert.Equal("Cancel Processing", viewModel.ProcessButtonText);

        var notifiedProperties = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        dispatcher.Drain();

        Assert.Empty(notifiedProperties);
        Assert.True(viewModel.IsProgressVisible);
        Assert.Equal("Cancelling...", viewModel.ProgressStatus);
        Assert.Equal(40, viewModel.ProgressValue);
        Assert.Equal("Cancel Processing", viewModel.ProcessButtonText);
    }

    /// <summary>
    ///     Verifies that an off-thread run activity update queued before an inline UI-thread
    ///     <see cref="ActivityProjection.None" /> hand-back cannot resurrect the finished run when the dispatcher drains
    ///     (#60).
    /// </summary>
    [Fact]
    public void ApplyRunActivityProjection_InlineClearAfterQueuedOffThreadUpdate_DoesNotResurrectRun()
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: true);
        var viewModel = new MainWindowViewModel(dispatcher);
        viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Initializing...", 0));
        Assert.Equal("Cancel Processing", viewModel.ProcessButtonText);

        dispatcher.HasAccess = false;
        viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Ingesting 40%", 40));
        Assert.Equal(1, dispatcher.PendingCount);

        dispatcher.HasAccess = true;
        viewModel.ApplyRunActivityProjection(ActivityProjection.None);

        Assert.False(viewModel.IsProgressVisible);
        Assert.Equal(string.Empty, viewModel.ProgressStatus);
        Assert.Equal(0, viewModel.ProgressValue);
        Assert.Equal("Process FormIDs", viewModel.ProcessButtonText);

        var notifiedProperties = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        dispatcher.Drain();

        Assert.Empty(notifiedProperties);
        Assert.False(viewModel.IsProgressVisible);
        Assert.Equal(string.Empty, viewModel.ProgressStatus);
        Assert.Equal(0, viewModel.ProgressValue);
        Assert.Equal("Process FormIDs", viewModel.ProcessButtonText);
    }

    /// <summary>
    ///     Verifies that rapid off-thread activity updates collapse into a single posted dispatcher action that applies
    ///     only the latest snapshot, and that a subsequent off-thread update after draining schedules a fresh post.
    /// </summary>
    /// <param name="projectRunActivity">Whether the run activity seam is exercised rather than the scan seam.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ActivityProjection_OffThreadBurstBeforeDrain_CoalescesToSinglePostAndAppliesLatest(
        bool projectRunActivity)
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: false);
        var viewModel = new MainWindowViewModel(dispatcher);

        void Project(ActivityProjection projection)
        {
            if (projectRunActivity)
            {
                viewModel.ApplyRunActivityProjection(projection);
            }
            else
            {
                viewModel.ApplyScanActivityProjection(projection);
            }
        }

        var observedSnapshots = new List<(string Status, double Value)>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.ProgressStatus))
            {
                observedSnapshots.Add((viewModel.ProgressStatus, viewModel.ProgressValue));
            }
        };

        Project(new ActivityProjection(true, "Step 10%", 10));
        Project(new ActivityProjection(true, "Step 20%", 20));
        Project(new ActivityProjection(true, "Step 30%", 30));

        Assert.Equal(1, dispatcher.PostCount);
        Assert.Equal(1, dispatcher.PendingCount);
        Assert.Empty(observedSnapshots);

        dispatcher.Drain();

        Assert.Equal([("Step 30%", 30)], observedSnapshots);
        Assert.Equal("Step 30%", viewModel.ProgressStatus);
        Assert.Equal(30, viewModel.ProgressValue);
        Assert.True(viewModel.IsProgressVisible);

        Project(new ActivityProjection(true, "Step 40%", 40));

        Assert.Equal(2, dispatcher.PostCount);
        Assert.Equal(1, dispatcher.PendingCount);

        dispatcher.Drain();

        Assert.Equal([("Step 30%", 30), ("Step 40%", 40)], observedSnapshots);
        Assert.Equal("Step 40%", viewModel.ProgressStatus);
        Assert.Equal(40, viewModel.ProgressValue);
    }

    /// <summary>
    ///     Verifies that a stale off-thread scan activity update queued before an inline UI-thread scan projection is
    ///     dropped when the dispatcher drains (#60).
    /// </summary>
    /// <param name="clearInline">
    ///     Whether the inline UI-thread write clears scan activity rather than projecting a newer active scan snapshot.
    /// </param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplyScanActivityProjection_InlineUpdateAfterQueuedOffThreadUpdate_DropsStaleQueuedUpdate(
        bool clearInline)
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: false);
        var viewModel = new MainWindowViewModel(dispatcher);

        viewModel.ApplyScanActivityProjection(new ActivityProjection(true, "Scanning plugins... (2/10)", 20));
        Assert.Equal(1, dispatcher.PendingCount);

        var inlineProjection = clearInline
            ? ActivityProjection.None
            : new ActivityProjection(true, "Scanning plugins... (8/10)", 80);
        dispatcher.HasAccess = true;
        viewModel.ApplyScanActivityProjection(inlineProjection);

        var notifiedProperties = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        dispatcher.Drain();

        Assert.Empty(notifiedProperties);
        Assert.Equal(inlineProjection.IsActive, viewModel.IsProgressVisible);
        Assert.Equal(inlineProjection.Status, viewModel.ProgressStatus);
        Assert.Equal(inlineProjection.Value, viewModel.ProgressValue);
    }

    /// <summary>
    ///     Verifies that a re-entrant UI-thread <see cref="MainWindowViewModel.ApplyRunActivityProjection" /> invoked
    ///     from a <see cref="System.ComponentModel.INotifyPropertyChanged.PropertyChanged" /> handler during an inline
    ///     update remains authoritative even after an earlier queued off-thread post drains.
    /// </summary>
    [Fact]
    public void ApplyRunActivityProjection_ReentrantUiThreadUpdateDuringInlineApply_KeepsReentrantUpdateAuthoritativeAfterDrain()
    {
        var dispatcher = new RecordingThreadDispatcher(hasAccess: false);
        var viewModel = new MainWindowViewModel(dispatcher);

        viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Ingesting 40%", 40));
        Assert.Equal(1, dispatcher.PendingCount);

        var reentered = false;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (!reentered &&
                args.PropertyName == nameof(MainWindowViewModel.ProgressStatus) &&
                viewModel.ProgressStatus == "Initializing...")
            {
                reentered = true;
                viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Cancelling...", 40));
            }
        };

        dispatcher.HasAccess = true;
        viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Initializing...", 0));

        Assert.True(reentered);
        Assert.True(viewModel.IsProgressVisible);
        Assert.Equal("Cancelling...", viewModel.ProgressStatus);
        Assert.Equal(40, viewModel.ProgressValue);
        Assert.Equal("Cancel Processing", viewModel.ProcessButtonText);

        dispatcher.Drain();

        Assert.True(viewModel.IsProgressVisible);
        Assert.Equal("Cancelling...", viewModel.ProgressStatus);
        Assert.Equal(40, viewModel.ProgressValue);
        Assert.Equal("Cancel Processing", viewModel.ProcessButtonText);
    }

    #endregion

    #region Collection Management Tests

    [Fact]
    public void Plugins_InitializesAsEmptyCollection()
    {
        // Assert
        Assert.NotNull(_viewModel.Plugins);
        Assert.Empty(_viewModel.Plugins);
    }

    [Fact]
    public void FilteredPlugins_InitializesAsEmptyCollection()
    {
        // Assert
        Assert.NotNull(_viewModel.FilteredPlugins);
        Assert.Empty(_viewModel.FilteredPlugins);
    }

    [Fact]
    public void ErrorMessages_InitializesAsEmptyCollection()
    {
        // Assert
        Assert.NotNull(_viewModel.ErrorMessages);
        Assert.Empty(_viewModel.ErrorMessages);
    }

    [Fact]
    public void InformationMessages_InitializesAsEmptyCollection()
    {
        // Assert
        Assert.NotNull(_viewModel.InformationMessages);
        Assert.Empty(_viewModel.InformationMessages);
    }

    [Fact]
    public void WarningMessages_InitializesAsEmptyCollection()
    {
        // Assert
        Assert.NotNull(_viewModel.WarningMessages);
        Assert.Empty(_viewModel.WarningMessages);
    }

    [Fact]
    public void MessageVisibilityProperties_ReturnFalseByDefault()
    {
        // Assert
        Assert.False(GetBooleanProperty(_viewModel, "HasErrorMessages"));
        Assert.False(GetBooleanProperty(_viewModel, "HasInformationMessages"));
        Assert.False(GetBooleanProperty(_viewModel, "HasWarningMessages"));
    }

    [Fact]
    public void AddMessage_ErrorList_UpdatesHasErrorMessages()
    {
        // Arrange
        var notifiedProperties = new System.Collections.Generic.List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        // Act
        _viewModel.AddMessage(MessageList.Error, "Binding support error");

        // Assert
        Assert.True(GetBooleanProperty(_viewModel, "HasErrorMessages"));
        Assert.Contains("HasErrorMessages", notifiedProperties);
    }

    [Fact]
    public void AddMessage_InformationList_UpdatesHasInformationMessages()
    {
        // Arrange
        var notifiedProperties = new System.Collections.Generic.List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        // Act
        _viewModel.AddMessage(MessageList.Information, "Binding support information");

        // Assert
        Assert.True(GetBooleanProperty(_viewModel, "HasInformationMessages"));
        Assert.Contains("HasInformationMessages", notifiedProperties);
    }

    [Fact]
    public void AddMessage_WarningList_UpdatesHasWarningMessages()
    {
        // Arrange
        var notifiedProperties = new System.Collections.Generic.List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };

        // Act
        _viewModel.AddMessage(MessageList.Warning, "Binding support warning");

        // Assert
        Assert.True(GetBooleanProperty(_viewModel, "HasWarningMessages"));
        Assert.Contains("HasWarningMessages", notifiedProperties);
    }

    /// <summary>
    ///     Verifies that the read-only Error Message List still drives its flag both ways: the first entry raises
    ///     <see cref="MainWindowViewModel.HasErrorMessages" /> and starting over lowers it.
    /// </summary>
    [Fact]
    public void ClearMessageLists_ErrorListHeldAMessage_NotifiesHasErrorMessagesBecameFalse()
    {
        // Arrange
        var notifiedProperties = new System.Collections.Generic.List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };
        _viewModel.AddMessage(MessageList.Error, "Binding support error");
        Assert.True(_viewModel.HasErrorMessages);
        Assert.Contains(nameof(MainWindowViewModel.HasErrorMessages), notifiedProperties);
        notifiedProperties.Clear();

        // Act
        _viewModel.ClearMessageLists();

        // Assert
        Assert.False(_viewModel.HasErrorMessages);
        Assert.Contains(nameof(MainWindowViewModel.HasErrorMessages), notifiedProperties);
    }

    /// <summary>
    ///     Verifies that the read-only Warning Message List still drives its flag both ways: the first entry raises
    ///     <see cref="MainWindowViewModel.HasWarningMessages" /> and starting over lowers it.
    /// </summary>
    [Fact]
    public void ClearMessageLists_WarningListHeldAMessage_NotifiesHasWarningMessagesBecameFalse()
    {
        // Arrange
        var notifiedProperties = new System.Collections.Generic.List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };
        _viewModel.AddMessage(MessageList.Warning, "Binding support warning");
        Assert.True(_viewModel.HasWarningMessages);
        Assert.Contains(nameof(MainWindowViewModel.HasWarningMessages), notifiedProperties);
        notifiedProperties.Clear();

        // Act
        _viewModel.ClearMessageLists();

        // Assert
        Assert.False(_viewModel.HasWarningMessages);
        Assert.Contains(nameof(MainWindowViewModel.HasWarningMessages), notifiedProperties);
    }

    /// <summary>
    ///     Verifies that the read-only Information Message List drives its flag both ways like the other lists: the first
    ///     entry raises <see cref="MainWindowViewModel.HasInformationMessages" /> and starting over lowers it (#95).
    /// </summary>
    [Fact]
    public void ClearMessageLists_InformationListHeldAMessage_NotifiesHasInformationMessagesBecameFalse()
    {
        // Arrange
        var notifiedProperties = new System.Collections.Generic.List<string>();
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != null)
            {
                notifiedProperties.Add(args.PropertyName);
            }
        };
        _viewModel.AddMessage(MessageList.Information, "Binding support information");
        Assert.True(_viewModel.HasInformationMessages);
        Assert.Contains(nameof(MainWindowViewModel.HasInformationMessages), notifiedProperties);
        notifiedProperties.Clear();

        // Act
        _viewModel.ClearMessageLists();

        // Assert
        Assert.False(_viewModel.HasInformationMessages);
        Assert.Contains(nameof(MainWindowViewModel.HasInformationMessages), notifiedProperties);
    }

    #endregion

    #region Construction Contract Tests

    /// <summary>
    ///     Verifies the ViewModel cannot be constructed without the dispatcher its marshalling invariant depends on.
    /// </summary>
    [Fact]
    public void Constructor_NullDispatcher_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new MainWindowViewModel(null!));
    }

    /// <summary>
    ///     Verifies the ViewModel carries no disposal obligation now that no delay path owns a cancellation source.
    /// </summary>
    [Fact]
    public void TypeShape_ViewModelWithoutDelayPath_CarriesNoDisposalObligation()
    {
        Assert.DoesNotContain(typeof(IDisposable), typeof(MainWindowViewModel).GetInterfaces());
    }

    #endregion

    #region Filter Application Tests

    /// <summary>
    ///     Verifies a filter change reaches the filtered projection immediately, with no delay path in between.
    /// </summary>
    [Fact]
    public void PluginFilter_Changed_AppliesFilterImmediately()
    {
        // Arrange
        var viewModel = new MainWindowViewModel(new SynchronousThreadDispatcher());
        ProjectPlugins(viewModel, "Plugin1.esp", "TestMod.esp");

        // Act
        viewModel.PluginFilter = "Plugin";

        // Assert
        Assert.Single(viewModel.FilteredPlugins);
        Assert.Equal("Plugin1.esp", viewModel.FilteredPlugins[0].Name);
    }

    /// <summary>
    ///     Verifies a filter change made off the owning dispatcher is posted rather than applied in place.
    /// </summary>
    [Fact]
    public void PluginFilter_UnavailableDispatcher_PostsBeforeUpdatingFilteredPlugins()
    {
        // Arrange
        var dispatcher = new RecordingThreadDispatcher(hasAccess: true);
        var viewModel = new MainWindowViewModel(dispatcher);
        ProjectPlugins(viewModel, "Plugin1.esp", "TestMod.esp");
        dispatcher.HasAccess = false;

        // Act
        viewModel.PluginFilter = "Plugin";

        // Assert
        Assert.True(dispatcher.PostCount > 0);
        Assert.Equal(2, viewModel.FilteredPlugins.Count);

        dispatcher.DrainPostedActions(hasAccessDuringDrain: true);

        Assert.Single(viewModel.FilteredPlugins);
        Assert.Equal("Plugin1.esp", viewModel.FilteredPlugins[0].Name);
    }

    /// <summary>
    ///     Verifies filtering reconciles in place, so a hidden item keeps its instance identity and selection.
    /// </summary>
    [Fact]
    public void PluginFilter_Changed_PreservesPluginInstancesAndSelectionAcrossHideShow()
    {
        // Arrange
        var viewModel = new MainWindowViewModel(new SynchronousThreadDispatcher());
        viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 1,
            pluginNames: ["SelectedPlugin.esp", "OtherPlugin.esp"],
            selectedPluginNames: ["SelectedPlugin.esp"]));
        var selectedPlugin = viewModel.Plugins[0];
        var otherPlugin = viewModel.Plugins[1];

        // Act
        viewModel.PluginFilter = "Other";

        // Assert
        Assert.DoesNotContain(selectedPlugin, viewModel.FilteredPlugins);
        Assert.Contains(otherPlugin, viewModel.FilteredPlugins);

        // Act
        viewModel.PluginFilter = "Selected";

        // Assert
        var visiblePlugin = Assert.Single(viewModel.FilteredPlugins);
        Assert.Same(selectedPlugin, visiblePlugin);
        Assert.True(visiblePlugin.IsSelected);
    }

    /// <summary>
    ///     Verifies a re-entrant <see cref="MainWindowViewModel.PluginFilter" /> mutation raised during
    ///     <see cref="MainWindowViewModel.FilteredPlugins" /> reconciliation is not dropped and settles on the latest
    ///     filter text.
    /// </summary>
    [Fact]
    public void PluginFilter_ReentrantChangeDuringFilteredPluginsNotification_SettlesOnLatestFilter()
    {
        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 1,
            pluginNames: ["Alpha.esp", "Beta.esp", "Gamma.esp"]));
        var reentered = false;
        ((INotifyCollectionChanged)_viewModel.FilteredPlugins).CollectionChanged += (_, _) =>
        {
            if (!reentered)
            {
                reentered = true;
                _viewModel.PluginFilter = "Gamma";
            }
        };

        _viewModel.PluginFilter = "Alpha";

        Assert.True(reentered);
        Assert.Equal("Gamma", _viewModel.PluginFilter);
        Assert.Equal(["Gamma.esp"], _viewModel.FilteredPlugins.Select(static p => p.Name));
    }

    /// <summary>
    ///     Verifies a re-entrant <see cref="MainWindowViewModel.ApplyPluginProjection" /> invoked while reconciling
    ///     <see cref="MainWindowViewModel.FilteredPlugins" /> settles on the newer projection rather than leaving stale
    ///     filtered items visible.
    /// </summary>
    [Fact]
    public void ApplyPluginProjection_ReentrantProjectionDuringFilteredPluginsNotification_SettlesOnLatestProjection()
    {
        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 1,
            pluginNames: ["OldA.esp", "OldB.esp"]));
        var reentered = false;
        ((INotifyCollectionChanged)_viewModel.FilteredPlugins).CollectionChanged += (_, _) =>
        {
            if (!reentered)
            {
                reentered = true;
                _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
                    membershipVersion: 3,
                    pluginNames: ["Final.esp"]));
            }
        };

        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 2,
            pluginNames: ["Middle.esp"]));

        Assert.True(reentered);
        Assert.Equal(3, _viewModel.ProjectedMembershipVersion);
        Assert.Equal(["Final.esp"], _viewModel.Plugins.Select(static p => p.Name));
        Assert.Equal(["Final.esp"], _viewModel.FilteredPlugins.Select(static p => p.Name));
    }

    /// <summary>
    ///     Verifies a throwing <see cref="MainWindowViewModel.FilteredPlugins" /> observer does not wedge subsequent
    ///     filter reconciliation.
    /// </summary>
    [Fact]
    public void PluginFilter_ExceptionInCollectionChangedHandler_AllowsSubsequentFilterUpdates()
    {
        _viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(
            membershipVersion: 1,
            pluginNames: ["Alpha.esp", "Beta.esp"]));
        var shouldThrow = true;
        ((INotifyCollectionChanged)_viewModel.FilteredPlugins).CollectionChanged += (_, _) =>
        {
            if (shouldThrow)
            {
                shouldThrow = false;
                throw new InvalidOperationException("Simulated observer failure.");
            }
        };

        Assert.Throws<InvalidOperationException>(() => _viewModel.PluginFilter = "Alpha");

        _viewModel.PluginFilter = "Beta";

        Assert.Equal(["Beta.esp"], _viewModel.FilteredPlugins.Select(static p => p.Name));
    }

    /// <summary>
    ///     Verifies projecting a new Confirmed Plugin List reapplies the active presentation filter.
    /// </summary>
    [Fact]
    public void ApplyPluginProjection_ActiveFilter_AppliesFilteredMembership()
    {
        // Arrange
        _viewModel.PluginFilter = "Test";

        // Act
        ProjectPlugins(_viewModel, "TestPlugin.esp", "OtherPlugin.esp");

        // Assert - Filter "Test" should be applied
        Assert.Single(_viewModel.FilteredPlugins);
        Assert.Equal("TestPlugin.esp", _viewModel.FilteredPlugins[0].Name);
    }

    #endregion

    #region Edge Cases and Stress Tests

    [Fact]
    public void PropertyChanged_HandlesNullPropertyName()
    {
        // Arrange
        var eventRaised = false;
        _viewModel.PropertyChanged += (_, _) =>
        {
            eventRaised = true;
            // Should not throw on null property name
        };

        // Act - Force PropertyChanged with reflection
        var method = typeof(MainWindowViewModel).GetMethod("OnPropertyChanged",
            BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            [typeof(string)],
            modifiers: null);
        method?.Invoke(_viewModel, [null]);

        // Assert
        Assert.True(eventRaised);
    }

    [Fact]
    public void ApplyFilter_HandlesLargePluginList()
    {
        // Arrange - Add 1000 plugins
        ProjectPlugins(
            _viewModel,
            Enumerable.Range(0, 1000)
                .Select(i => $"Plugin{i}.esp")
                .ToArray());

        // Act
        _viewModel.PluginFilter = "Plugin99";

        // Assert
        Assert.Equal(11, _viewModel.FilteredPlugins.Count); // Plugin99, Plugin990-999
    }

    [Fact]
    public void Messages_HandleRapidAdditions()
    {
        // Act - Rapidly add many messages
        const int messageCount = 100;
        for (var i = 0; i < messageCount; i++)
        {
            _viewModel.AddMessage(MessageList.Error, $"Error {i}");
            _viewModel.AddMessage(MessageList.Information, $"Info {i}");
            _viewModel.AddMessage(MessageList.Warning, $"Warning {i}");
        }

        // Assert
        Assert.Equal(10, _viewModel.ErrorMessages.Count);
        Assert.Equal(10, _viewModel.InformationMessages.Count);
        Assert.Equal(10, _viewModel.WarningMessages.Count);
        Assert.Equal("Error 90", _viewModel.ErrorMessages.First());
        Assert.Equal("Error 99", _viewModel.ErrorMessages.Last());
        Assert.Equal("Warning 90", _viewModel.WarningMessages.First());
        Assert.Equal("Warning 99", _viewModel.WarningMessages.Last());
    }

    /// <summary>
    ///     Verifies that appends from many threads at once are serialized onto the dispatcher's one thread, which is
    ///     what keeps the Message Lists consistent now that no lock guards them.
    /// </summary>
    /// <remarks>
    ///     <see cref="SynchronousThreadDispatcher" /> would grant every caller access and let them mutate the list
    ///     concurrently, which production never does, so this uses a dispatcher that owns one thread like WinUI's.
    /// </remarks>
    [Fact]
    public async Task AddMessage_ConcurrentCallersOffTheDispatcherThread_EveryMutationRunsOnTheDispatcherThread()
    {
        // Arrange
        const int threadCount = 8;
        const int perThreadMessages = 200;
        using var dispatcher = new SingleThreadDispatcher();
        var viewModel = new MainWindowViewModel(dispatcher);
        var mutationsOffTheDispatcherThread = 0;
        ((INotifyCollectionChanged)viewModel.ErrorMessages).CollectionChanged += (_, _) =>
        {
            if (!dispatcher.CheckAccess())
            {
                Interlocked.Increment(ref mutationsOffTheDispatcherThread);
            }
        };

        // Act
        var tasks = Enumerable.Range(0, threadCount)
            .Select(threadId => Task.Run(() =>
            {
                for (var i = 0; i < perThreadMessages; i++)
                {
                    viewModel.AddMessage(MessageList.Error, $"T{threadId}:{i}");
                }
            }, TestContext.Current.CancellationToken))
            .ToArray();

        await Task.WhenAll(tasks);
        dispatcher.WaitForIdle(TimeSpan.FromSeconds(30));

        // Assert
        Assert.Empty(dispatcher.Faults);
        Assert.Equal(0, mutationsOffTheDispatcherThread);
        Assert.Equal(10, viewModel.ErrorMessages.Count);
    }

    [Fact]
    public void Filter_HandlesSpecialCharacters()
    {
        // Arrange
        ProjectPlugins(_viewModel, "Plugin[Special].esp", "Plugin(Test).esp", "Plugin.Test.esp");

        // Act
        _viewModel.PluginFilter = "[Special]";

        // Assert
        Assert.Single(_viewModel.FilteredPlugins);
        Assert.Equal("Plugin[Special].esp", _viewModel.FilteredPlugins.First().Name);
    }

    [Fact]
    public void SetProperty_ReturnsFalse_WhenValueUnchanged()
    {
        // Arrange
        _viewModel.DatabasePath = "TestPath";

        // Act - Test that setting the same value doesn't raise PropertyChanged
        var eventRaised = false;
        _viewModel.PropertyChanged += (_, _) => eventRaised = true;
        _viewModel.DatabasePath = "TestPath"; // Same value

        // Assert
        Assert.False(eventRaised);
        Assert.Equal("TestPath", _viewModel.DatabasePath);
    }

    #endregion

    /// <summary>
    ///     Publishes one ordered membership through the ViewModel's Confirmed Plugin List projection seam.
    /// </summary>
    private static void ProjectPlugins(
        MainWindowViewModel viewModel,
        params string[] pluginNames)
    {
        viewModel.ApplyPluginProjection(PluginListConfirmations.ConfirmedList(pluginNames));
    }

    /// <summary>
    ///     Adds eleven numbered messages to one Message List and asserts it kept the ten most recent, oldest first.
    /// </summary>
    /// <param name="list">The Message List the messages are added to.</param>
    /// <param name="readList">Reads the ViewModel collection that list is shown through.</param>
    private void AssertElevenMessagesKeepTheTenMostRecent(MessageList list, Func<IEnumerable<string>> readList)
    {
        for (var i = 1; i <= 11; i++)
        {
            _viewModel.AddMessage(list, $"Message {i}");
        }

        Assert.Equal(
            [
                "Message 2", "Message 3", "Message 4", "Message 5", "Message 6",
                "Message 7", "Message 8", "Message 9", "Message 10", "Message 11"
            ],
            readList());
    }

    private static bool GetBooleanProperty(MainWindowViewModel viewModel, string propertyName)
    {
        var property = typeof(MainWindowViewModel).GetProperty(propertyName);
        Assert.NotNull(property);
        Assert.Equal(typeof(bool), property.PropertyType);
        return (bool)property.GetValue(viewModel)!;
    }
}
