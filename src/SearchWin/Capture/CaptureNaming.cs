using System.Globalization;

namespace SearchWin.Capture;

public enum CaptureMode
{
    /// <summary>What is on screen of the page.</summary>
    Visible,

    /// <summary>The page from top to bottom, beyond what the window shows.</summary>
    WholePage,

    /// <summary>A rectangle the person drags out over the page.</summary>
    Region
}

/// <summary>The name a saved picture gets: where it is from and when, never a path.</summary>
public static class CaptureNaming
{
    public static string FileName(DateTimeOffset when, string site)
    {
        var clean = new string((site ?? "").Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '-').ToArray()).Trim('-', '.');
        if (clean.Length > 60) clean = clean[..60];
        var stamp = when.ToString("yyyy-MM-dd 'at' HH.mm.ss", CultureInfo.InvariantCulture);
        return (clean.Length > 0 ? clean + " " : "") + "capture " + stamp + ".png";
    }
}
