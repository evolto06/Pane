namespace SearchWin.Shield;

/// <summary>
/// The block lists, copied from upstream Shield.swift and YouTubeAds.swift (MIT, see THIRD_PARTY_NOTICES.md).
/// </summary>
public static class Lists
{
    /// <summary>
    /// Third parties whose only job is to watch or to sell. First-party requests are untouched:
    /// a site's own scripts are the site. (Upstream Shield.unwanted, verbatim.)
    /// </summary>
    public static readonly IReadOnlyList<string> Unwanted =
    [
        "doubleclick.net", "googlesyndication.com", "googleadservices.com",
        "googletagservices.com", "google-analytics.com", "googletagmanager.com",
        "adservice.google.com", "amazon-adsystem.com", "adnxs.com", "adsrvr.org",
        "criteo.com", "criteo.net", "taboola.com", "outbrain.com",
        "rubiconproject.com", "pubmatic.com", "openx.net", "casalemedia.com",
        "smartadserver.com", "sharethrough.com", "indexww.com", "bidswitch.net",
        "33across.com", "teads.tv", "moatads.com", "adroll.com",
        "scorecardresearch.com", "quantserve.com", "chartbeat.com",
        "hotjar.com", "mouseflow.com", "fullstory.com", "clarity.ms",
        "mixpanel.com", "amplitude.com", "segment.com", "segment.io",
        "branch.io", "appsflyer.com", "adjust.com", "analytics.tiktok.com",
        "connect.facebook.net", "ads-twitter.com", "analytics.twitter.com",
        // Playwire's ad stack and the scripts that come with it to bring ads
        // back past a blocker, or to see one (albumoftheyear.org): each a
        // whole-domain block in EasyList, as the beacon is in EasyPrivacy.
        "intergient.com", "btloader.com", "ad-delivery.net", "mentorsticks.com",
        "dns-finder.com", "confiant-integrations.net", "cloudflareinsights.com",
    ];

    /// <summary>
    /// The few slots that are reliably an advertisement and nothing else, and the boxes a site keeps
    /// open for the ad while it loads. (Upstream Shield.slots, verbatim.)
    /// </summary>
    public static readonly IReadOnlyList<string> Slots =
    [
        ".adsbygoogle", "ins.adsbygoogle", "[id^=\"google_ads_\"]",
        "[id^=\"div-gpt-ad\"]", "[id^=\"taboola-\"]", "#taboola-below-article",
        "iframe[src*=\"doubleclick.net\"]", "iframe[src*=\"googlesyndication\"]",
        "iframe[src*=\"amazon-adsystem\"]",
        ".ad-slot", ".ad-slot-container", ".top-banner-ad-container",
        ".ad-leaderboard", ".ad-billboard", ".ad-giga", ".ad-mpu", ".ad-mrec",
        ".ad-unit", ".adunit", ".adslot", ".dfp-ad", ".gpt-ad", ".w_ad",
    ];

    public sealed record SiteSlot(IReadOnlyList<string> Sites, string Selector);

    /// <summary>
    /// Slots with names too plain, or too much a site's own, to hide everywhere, hidden only on the
    /// sites EasyList's own site rules hide them on. A leading "*" matches the domain and its subdomains.
    /// </summary>
    public static readonly IReadOnlyList<SiteSlot> SlotsBySite =
    [
        new(["*as.com", "*elpais.com"], ".ad"),
        new(["*theguardian.com"], ".top-fronts-banner-ad-container"),
        new(["*independent.co.uk", "*the-independent.com"], "#billboard-wrapper"),
        new(["*cnn.com"], ".ad-slot-header__wrapper"),
        new(["*albumoftheyear.org"], ".headerAd, .homePageAdSquare"),
    ];

    /// <summary>
    /// Reddit's own promoted posts: custom elements the page puts straight in its light DOM.
    /// </summary>
    public static readonly IReadOnlyList<string> Reddit =
    [
        "shreddit-ad-post", "shreddit-comments-page-ad", "shreddit-sidebar-ad",
        "shreddit-dynamic-ad-link", "comment-tree-ad", ".promotedlink",
    ];

    public static readonly IReadOnlyList<string> RedditSites = ["*reddit.com"];

    /// <summary>
    /// YouTube's own hosts. Exact hosts: accounts.youtube.com and the like have no player.
    /// </summary>
    public static readonly IReadOnlyList<string> YouTubeHosts =
    [
        "youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com",
        "youtube-nocookie.com", "www.youtube-nocookie.com",
    ];

    /// <summary>
    /// Where YouTube's player reports ads and fetches them, never the video.
    /// </summary>
    public static readonly IReadOnlyList<string> YouTubeAdPaths =
    [
        "/api/stats/ads", "/pagead/", "/ptracking", "/get_midroll_info",
        "/youtubei/v1/player/ad_break", "/pcs/activeview",
    ];
}
