using CommunityToolkit.Mvvm.ComponentModel;

namespace SearchWin.Tabs;

/// <summary>
/// A named, colored, collapsible run of tabs (upstream TabGroup.swift). Which tabs are in it is each
/// tab's <see cref="Tab.GroupId"/>; the group itself is saved in <c>session.json.groups</c>.
/// </summary>
public sealed partial class TabGroup : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();

    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    private bool _collapsed;

    /// <summary>Which of the six space colours it wears; nil for none.</summary>
    [ObservableProperty]
    private int? _colour;
}
