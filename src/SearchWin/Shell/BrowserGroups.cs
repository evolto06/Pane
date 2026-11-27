using System.Collections.ObjectModel;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Tab groups: a named, colored, collapsible run of tabs (upstream TabGroups.swift). Off until turned on in
/// Settings; the groups are saved in <c>session.json.groups</c> whether or not they are shown.
/// </summary>
public sealed partial class Browser
{
    public ObservableCollection<TabGroup> Groups { get; } = [];

    public bool GroupsEnabled => Settings.Organizing.TabGroups;

    public TabGroup? GroupById(Guid? id) => id is { } g ? Groups.FirstOrDefault(x => x.Id == g) : null;

    public IReadOnlyList<Tab> TabsIn(TabGroup group) => Tabs.Where(t => t.GroupId == group.Id).ToList();

    /// <summary>
    /// Makes a group of the given tabs (pinned and private tabs can't join). They are gathered next to
    /// the first one, in the order they already have.
    /// </summary>
    public TabGroup? CreateGroup(IEnumerable<Tab> tabs, string? name = null)
    {
        if (!GroupsEnabled) return null;
        var members = Tabs.Where(t => tabs.Contains(t) && !t.IsPinned && !t.IsPrivate).ToList();
        if (members.Count == 0) return null;

        var group = new TabGroup { Name = string.IsNullOrWhiteSpace(name) ? "Group" : name.Trim() };
        var anchor = Tabs.IndexOf(members[0]);

        foreach (var tab in members)
            tab.GroupId = null;
        Groups.Add(group);

        // Gather them at the first one's place.
        foreach (var tab in members)
        {
            var from = Tabs.IndexOf(tab);
            var to = Math.Min(anchor, Tabs.Count - 1);
            if (from != to) Tabs.Move(from, to);
            tab.GroupId = group.Id;
            anchor = Tabs.IndexOf(tab) + 1;
        }

        DropEmptyGroups();
        RememberSession();
        OnPropertyChanged(nameof(Groups));
        return group;
    }

    public void RenameGroup(TabGroup group, string name)
    {
        if (!Groups.Contains(group) || string.IsNullOrWhiteSpace(name)) return;
        group.Name = name.Trim();
        RememberSession();
    }

    /// <summary>One of the six colours (0 for none, null to take it away).</summary>
    public void SetGroupColour(TabGroup group, int? colour)
    {
        if (!Groups.Contains(group)) return;
        group.Colour = colour is null ? null : SearchWin.Design.Palette.ClampSpaceColour(colour.Value);
        RememberSession();
    }

    public void SetGroupCollapsed(TabGroup group, bool collapsed)
    {
        if (!Groups.Contains(group) || group.Collapsed == collapsed) return;
        group.Collapsed = collapsed;
        RememberSession();
    }

    public void ToggleGroupCollapsed(TabGroup group) => SetGroupCollapsed(group, !group.Collapsed);

    /// <summary>Takes the group away; its tabs stay where they are, as ordinary tabs.</summary>
    public void Ungroup(TabGroup group)
    {
        if (!Groups.Contains(group)) return;
        foreach (var tab in Tabs.Where(t => t.GroupId == group.Id))
            tab.GroupId = null;
        Groups.Remove(group);
        RememberSession();
        OnPropertyChanged(nameof(Groups));
    }

    public void RemoveFromGroup(Tab tab)
    {
        if (tab.GroupId is null) return;
        tab.GroupId = null;
        DropEmptyGroups();
        RememberSession();
        OnPropertyChanged(nameof(Groups));
    }

    /// <summary>Puts a tab into a group, after the group's last tab.</summary>
    public void AddToGroup(Tab tab, TabGroup group)
    {
        if (!GroupsEnabled || !Groups.Contains(group) || tab.IsPinned || tab.IsPrivate || tab.GroupId == group.Id) return;

        tab.GroupId = null;
        var last = Tabs.Where(t => t.GroupId == group.Id).Select(t => Tabs.IndexOf(t)).DefaultIfEmpty(Tabs.IndexOf(tab) - 1).Max();
        var from = Tabs.IndexOf(tab);
        var to = from < last ? last : last + 1;
        to = Math.Clamp(to, Tabs.Count(t => t.IsPinned), Tabs.Count - 1);
        if (from != to) Tabs.Move(from, to);
        tab.GroupId = group.Id;
        DropEmptyGroups();
        RememberSession();
        OnPropertyChanged(nameof(Groups));
    }

    private void DropEmptyGroups()
    {
        for (var i = Groups.Count - 1; i >= 0; i--)
        {
            var id = Groups[i].Id;
            if (Tabs.All(t => t.GroupId != id))
                Groups.RemoveAt(i);
        }
    }
}
