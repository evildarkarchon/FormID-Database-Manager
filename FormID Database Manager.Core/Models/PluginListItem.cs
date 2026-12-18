using CommunityToolkit.Mvvm.ComponentModel;

namespace FormID_Database_Manager.Models;

/// <summary>
///     Represents a consumer-read-only projected Plugin row in the Plugin List view.
/// </summary>
public class PluginListItem : ObservableObject
{
    private bool _isSelected;
    private string _name = string.Empty;

    /// <summary>
    ///     Gets whether this Plugin is currently selected in the projected Plugin List.
    /// </summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    /// <summary>
    ///     Gets the Plugin's display name.
    /// </summary>
    public string Name
    {
        get => _name;
        internal set => SetProperty(ref _name, value);
    }

    /// <summary>
    ///     Gets the confirmed Plugin List membership version from which this presentation item was projected.
    /// </summary>
    public long MembershipVersion { get; init; }
}
