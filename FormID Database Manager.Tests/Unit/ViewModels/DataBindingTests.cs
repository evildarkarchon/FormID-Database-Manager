#nullable enable

using System.Collections.Immutable;
using System.ComponentModel;
using FormID_Database_Manager.Models;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.TestUtilities.Mocks;
using FormID_Database_Manager.ViewModels;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Tests.Unit.ViewModels;

public class DataBindingTests
{
    [Fact]
    public void ViewModel_ImplementsINotifyPropertyChanged()
    {
        var viewModel = new MainWindowViewModel(new SynchronousThreadDispatcher());
        Assert.IsType<INotifyPropertyChanged>(viewModel, exactMatch: false);
    }

    [Fact]
    public void Progress_UpdatesMultipleProperties()
    {
        var viewModel = new MainWindowViewModel(new SynchronousThreadDispatcher());
        var progressValueChanged = false;
        var progressStatusChanged = false;

        viewModel.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(MainWindowViewModel.ProgressValue):

                    progressValueChanged = true;
                    break;
                case nameof(MainWindowViewModel.ProgressStatus):
                    progressStatusChanged = true;
                    break;
            }
        };

        viewModel.ApplyRunActivityProjection(new ActivityProjection(true, "Processing...", 50));

        Assert.True(progressValueChanged);
        Assert.True(progressStatusChanged);
        Assert.Equal(50, viewModel.ProgressValue);
        Assert.Equal("Processing...", viewModel.ProgressStatus);
    }

    [Fact]
    public void FilteredPlugins_UpdatesWithSearchFilter()
    {
        var viewModel = new MainWindowViewModel(new SynchronousThreadDispatcher());
        var source = PluginListSource.Create(GameRelease.SkyrimSE, @"C:\Games\Skyrim");

        viewModel.ApplyPluginProjection(new ConfirmedPluginList(
            MembershipVersion: 1,
            Source: source,
            AdvancedMode: AdvancedMode.On,
            Entries:
            [
                new PluginListEntry("Skyrim.esm"),
                new PluginListEntry("Update.esm"),
                new PluginListEntry("Dawnguard.esm"),
                new PluginListEntry("TestMod.esp")
            ],
            SelectedPluginNames: []));

        viewModel.PluginFilter = "esm";

        Assert.Equal(3, viewModel.FilteredPlugins.Count);
        Assert.All(viewModel.FilteredPlugins, p => Assert.Contains(".esm", p.Name));

        viewModel.PluginFilter = "";
        Assert.Equal(4, viewModel.FilteredPlugins.Count);
    }

    [Fact]
    public void PluginSelection_PropagatesChanges()
    {
        var plugin = new PluginListItem { Name = "Test.esp", IsSelected = false };
        var raised = 0;

        plugin.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PluginListItem.IsSelected))
            {
                raised++;
            }
        };

        plugin.IsSelected = true;
        plugin.IsSelected = true;

        Assert.Equal(1, raised);
        Assert.True(plugin.IsSelected);
    }

    [Fact]
    public void PluginName_PropagatesChanges()
    {
        var plugin = new PluginListItem { Name = "Original.esp", MembershipVersion = 3 };
        var raised = 0;

        plugin.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PluginListItem.Name))
            {
                raised++;
            }
        };

        plugin.Name = "Renamed.esp";
        plugin.Name = "Renamed.esp";

        Assert.Equal(1, raised);
        Assert.Equal("Renamed.esp", plugin.Name);
        Assert.Equal(3, plugin.MembershipVersion);
    }
}
