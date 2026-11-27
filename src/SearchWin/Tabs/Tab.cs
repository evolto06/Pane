using CommunityToolkit.Mvvm.ComponentModel;
using SearchWin.Omnibox;

namespace SearchWin.Tabs;

/// <summary>
/// A single browser tab (lazy-backed by a WebView2 host until first selected).
/// </summary>
public sealed partial class Tab : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBlank), nameof(IsWeb), nameof(Label), nameof(Monogram), nameof(DisplayHost))]
    private Uri? _url;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    private string _title = "";

    [ObservableProperty]
    private string? _favicon;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(Monogram))]
    private string? _pinLetter;

    public bool IsPinned => PinLetter is not null;

    [ObservableProperty]
    private Guid? _pinId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    private string? _name;

    [ObservableProperty]
    private Uri? _home;

    [ObservableProperty]
    private DateTimeOffset _touched = DateTimeOffset.UtcNow;

    [ObservableProperty]
    private bool _muted;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private double _loadProgress;

    [ObservableProperty]
    private bool _canGoBack;

    [ObservableProperty]
    private bool _canGoForward;

    [ObservableProperty]
    private string? _failureMessage;

    [ObservableProperty]
    private Uri? _failedAt;

    [ObservableProperty]
    private bool _hasWebView;

    /// <summary>Windows this page asked for without a click and did not get (the last few); the note beside the title offers them.</summary>
    [ObservableProperty]
    private IReadOnlyList<SearchWin.Popups.BlockedPopup> _blockedPopups = [];

    public Uri? PendingUrl { get; private set; }
    public string Draft { get; set; } = "";
    public Guid? OpenerId { get; set; }
    public Guid? GroupId { get; set; }

    /// <summary>The pin folder this pin is in (PinDef.folder); only pins have one.</summary>
    public Guid? PinFolderId { get; set; }

    /// <summary>A private tab: its own InPrivate profile, and never saved, remembered or reopened.</summary>
    public bool IsPrivate { get; init; }

    /// <summary>The space whose profile the page runs in, stamped when the page is first made.</summary>
    public Guid? SpaceId { get; set; }

    /// <summary>The WebView2 profile name for the page (null for the default profile); set when the host is made.</summary>
    public string? ProfileName { get; set; }
    public string? PinTitle { get; set; }
    public bool IsAwake => Host is not null;
    public ITabHost? Host { get; private set; }

    public bool IsBlank => Url is null && PendingUrl is null;
    public bool IsWeb => (Url ?? PendingUrl) is not null;

    public string DisplayHost
    {
        get
        {
            var current = Url ?? PendingUrl;
            if (current is null) return "";
            if (current.IsFile) return System.IO.Path.GetFileName(current.LocalPath);
            var host = current.Host;
            return string.IsNullOrEmpty(host) ? Address.Format(current) : Address.WithoutWWW(host);
        }
    }

    public string Monogram
    {
        get
        {
            var current = Url ?? PendingUrl;
            if (current is null) return "•";
            if (current.IsFile)
            {
                var file = System.IO.Path.GetFileName(current.LocalPath).TrimStart('.', '/');
                return file.Length > 0 ? char.ToUpperInvariant(file[0]).ToString() : "•";
            }

            var bare = Address.WithoutWWW(current.Host);
            return bare.Length > 0 ? char.ToUpperInvariant(bare[0]).ToString() : "•";
        }
    }

    public string Label
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Name)) return Name;
            if (!string.IsNullOrWhiteSpace(PinTitle) && Home is not null && SamePage(Home, Url ?? PendingUrl))
                return PinTitle;
            if (!string.IsNullOrWhiteSpace(Title)) return Title;
            var current = Url ?? PendingUrl;
            if (current is not null) return Address.Pretty(current);
            return "New Tab";
        }
    }

    public void Touch(DateTimeOffset? when = null) =>
        Touched = when ?? DateTimeOffset.UtcNow;

    /// <summary>
    /// Restores saved metadata without instantiating a WebView2 host.
    /// </summary>
    public void Restore(Uri url, string title, string? name = null)
    {
        PendingUrl = url;
        Url = url;
        Title = title;
        Name = name;
        HasWebView = false;
    }

    /// <summary>
    /// Attaches a lazy-created host and triggers navigation if a URL is pending.
    /// </summary>
    public void AttachHost(ITabHost host, bool navigatePending = true)
    {
        Host = host;
        HasWebView = true;
        if (navigatePending && PendingUrl is { } target)
        {
            PendingUrl = null;
            host.Navigate(target);
        }
    }

    public void ClearHostForPinReset(Uri? targetHome)
    {
        Host?.Dispose();
        Host = null;
        HasWebView = false;
        FailureMessage = null;
        FailedAt = null;
        IsLoading = false;
        CanGoBack = false;
        CanGoForward = false;
        if (targetHome is not null)
        {
            PendingUrl = targetHome;
            Url = targetHome;
            if (!string.IsNullOrWhiteSpace(PinTitle))
                Title = PinTitle;
        }
    }

    public void ClearPending() => PendingUrl = null;

    /// <summary>Drops the host without disposing it (the caller has).</summary>
    internal void DetachHost()
    {
        Host = null;
        HasWebView = false;
        IsLoading = false;
        CanGoBack = false;
        CanGoForward = false;
    }

    internal void SetPending(Uri url) => PendingUrl = url;

    public static bool SamePage(Uri one, Uri? other)
    {
        if (other is null) return false;
        static string Bare(Uri u) => Address.Format(u).TrimEnd('/');
        return string.Equals(Bare(one), Bare(other), StringComparison.OrdinalIgnoreCase);
    }

    public void NotifyPinChanged() => OnPropertyChanged(nameof(IsPinned));
}
