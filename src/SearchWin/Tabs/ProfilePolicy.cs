using SearchWin.Store;

namespace SearchWin.Tabs;

/// <summary>Which WebView2 profile a page runs in: a name (null for the default profile) and whether it is InPrivate.</summary>
public sealed record ProfileChoice(string? Name, bool InPrivate)
{
    public bool IsDefault => Name is null && !InPrivate;
}

/// <summary>
/// Sign-ins follow the space (SPEC §2: <c>CoreWebView2Profile</c> per space, InPrivate for private tabs).
/// Personal and any space that shares its sign-ins use the default profile; a space with its own gets a
/// named profile whose cookies the others never see; a private tab gets one InPrivate profile.
/// </summary>
public static class ProfilePolicy
{
    public const string PrivateName = "private";

    /// <summary>Profile names are letters, digits, '-' and '_' only.</summary>
    public static string NameFor(Space space) => "space-" + space.Id.ToString("N");

    public static ProfileChoice For(Space? space, bool isPrivate)
    {
        if (isPrivate) return new ProfileChoice(PrivateName, true);
        if (space is null || space.IsFirst || space.SharesSignIns == true) return new ProfileChoice(null, false);
        return new ProfileChoice(NameFor(space), false);
    }
}
