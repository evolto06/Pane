namespace SearchWin.Shield;

/// <summary>
/// The "site" of a host, for deciding whether a request is third-party. This is a small stand-in for the
/// public suffix list: the last two labels, or the last three under the common two-part country suffixes.
/// </summary>
public static class RegistrableDomain
{
    private static readonly HashSet<string> TwoPartSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk", "me.uk", "ltd.uk", "plc.uk", "net.uk",
        "com.au", "net.au", "org.au", "edu.au", "gov.au",
        "co.nz", "org.nz", "net.nz", "govt.nz",
        "co.jp", "ne.jp", "or.jp", "ac.jp", "go.jp",
        "co.kr", "or.kr", "go.kr",
        "co.in", "net.in", "org.in", "gov.in", "ac.in",
        "co.za", "org.za", "gov.za",
        "co.il", "org.il", "ac.il",
        "com.br", "net.br", "org.br", "gov.br",
        "com.cn", "net.cn", "org.cn", "gov.cn", "edu.cn",
        "com.mx", "org.mx", "gob.mx",
        "com.ar", "com.co", "com.pe", "com.ve",
        "com.tr", "org.tr", "gov.tr",
        "com.sg", "edu.sg", "gov.sg",
        "com.hk", "org.hk", "gov.hk",
        "com.tw", "org.tw", "gov.tw",
        "com.ph", "org.ph", "gov.ph",
        "com.my", "com.vn", "co.id", "co.th", "com.pk", "com.eg", "com.ng", "com.ua",
        // A few shared hosting suffixes, where each subdomain is a different site.
        "github.io", "gitlab.io", "pages.dev", "netlify.app", "vercel.app", "herokuapp.com",
        "blogspot.com", "appspot.com", "web.app", "firebaseapp.com",
    };

    public static string Of(string? host)
    {
        if (string.IsNullOrEmpty(host))
            return "";

        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (h.Length == 0 || h.Contains(':') || IsIpv4(h))
            return h;

        var lastDot = h.LastIndexOf('.');
        if (lastDot < 0)
            return h;

        var secondDot = h.LastIndexOf('.', lastDot - 1);
        if (secondDot < 0)
            return h;

        var lastTwo = h[(secondDot + 1)..];
        if (!TwoPartSuffixes.Contains(lastTwo))
            return lastTwo;

        var thirdDot = secondDot > 0 ? h.LastIndexOf('.', secondDot - 1) : -1;
        return thirdDot < 0 ? h : h[(thirdDot + 1)..];
    }

    public static bool IsThirdParty(string? requestHost, string? pageHost)
    {
        if (string.IsNullOrEmpty(pageHost))
            return true;
        return !string.Equals(Of(requestHost), Of(pageHost), StringComparison.Ordinal);
    }

    private static bool IsIpv4(string h)
    {
        var parts = h.Split('.');
        return parts.Length == 4 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit));
    }
}
