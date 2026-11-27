// Injected at document creation into every page (SearchWin). Shield's cosmetic half: hides the few
// slots that are reliably an advertisement, before the document draws its first frame, and brings in
// the YouTube scripts on YouTube's own hosts. Nothing happens while Shield is off or paused for the site.
// __DATA__ is { enabled, paused, slots, bySite, reddit, ytHosts } from Shield/ShieldCosmetics.cs.
(function () {
    var D = __DATA__;
    if (!D.enabled) return;
    var host = location.hostname.toLowerCase().replace(/^www\./, "");
    for (var i = 0; i < D.paused.length; i++) {
        if (host === D.paused[i] || host.slice(-(D.paused[i].length + 1)) === "." + D.paused[i]) return;
    }

    /*__SHEETS__*/

    // A leading * matches the domain and its subdomains, on whole labels.
    function matches(pattern) {
        var p = pattern.replace(/^\*/, "");
        if (pattern.charAt(0) !== "*") return host === p;
        return host === p || host.slice(-(p.length + 1)) === "." + p;
    }
    function anyMatch(sites) {
        for (var k = 0; k < sites.length; k++) if (matches(sites[k])) return true;
        return false;
    }

    var css = D.slots + " { display: none !important; }\n";
    D.bySite.forEach(function (entry) {
        if (anyMatch(entry.sites)) css += entry.selector + " { display: none !important; }\n";
    });
    if (anyMatch(D.reddit.sites)) css += D.reddit.selector + " { display: none !important; }\n";
    window.__searchWinSheet("searchwin-shield", css);

    /*__YOUTUBE__*/
})();
