using System.Collections.ObjectModel;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Folders among the pinned rows, which fold away (upstream PinFolders.swift). A pin's folder is
/// <c>PinDef.folder</c> in pins.json; the folders are kept in pin-folders.json. Off until turned on.
/// </summary>
public sealed partial class Browser
{
    private readonly PinFoldersStore _pinFoldersStore;

    public ObservableCollection<PinFolder> PinFolders { get; } = [];

    public bool PinFoldersEnabled => Settings.Organizing.PinFolders;

    public PinFolder? CreatePinFolder(string? name = null)
    {
        if (!PinFoldersEnabled) return null;
        var folder = new PinFolder { Name = string.IsNullOrWhiteSpace(name) ? "Folder" : name.Trim() };
        PinFolders.Add(folder);
        SavePins();
        return folder;
    }

    public void RenamePinFolder(PinFolder folder, string name)
    {
        if (!PinFolders.Contains(folder) || string.IsNullOrWhiteSpace(name)) return;
        folder.Name = name.Trim();
        SavePins();
    }

    public void SetPinFolderCollapsed(PinFolder folder, bool collapsed)
    {
        if (!PinFolders.Contains(folder) || folder.Collapsed == collapsed) return;
        folder.Collapsed = collapsed;
        SavePins();
    }

    public void TogglePinFolderCollapsed(PinFolder folder) => SetPinFolderCollapsed(folder, !folder.Collapsed);

    /// <summary>Takes the folder away; its pins go back to the top of the rows.</summary>
    public void DeletePinFolder(PinFolder folder)
    {
        if (!PinFolders.Contains(folder)) return;
        foreach (var pin in Tabs.Where(t => t.PinFolderId == folder.Id))
            pin.PinFolderId = null;
        foreach (var child in PinFolders.Where(f => f.Parent == folder.Id))
            child.Parent = null;
        PinFolders.Remove(folder);
        _feeds?.Forget(folder.Id);
        SavePins();
        FlushSession();
    }

    /// <summary>Drags a pin into a folder, or out of it (null for the top of the rows).</summary>
    public bool MovePinToFolder(Tab pin, Guid? folderId)
    {
        if (!PinFoldersEnabled || !Tabs.Contains(pin) || !pin.IsPinned) return false;
        if (folderId is { } id && PinFolders.All(f => f.Id != id)) return false;
        if (pin.PinFolderId == folderId) return true;
        pin.PinFolderId = folderId;
        SavePins();
        return true;
    }

    public IReadOnlyList<Tab> PinsIn(PinFolder? folder) =>
        Tabs.Where(t => t.IsPinned && t.PinFolderId == folder?.Id).ToList();
}
