// Injected at document creation into every page while Site styles is on (SearchWin). The CSS the person wrote
// for this site goes in before the document has a body, so nothing is seen arriving. __MAP__ is { host: css }
// for every site whose style is on; only this site's entry is kept.
(function () {
    /*__SHEETS__*/
    var host = location.hostname.toLowerCase().replace(/^www\./, "");
    var map = __MAP__;
    var css = Object.prototype.hasOwnProperty.call(map, host) ? map[host] : "";
    // Also the way the host brings a change to a page that is already open.
    window.__searchWinApplySiteStyle = function (next) {
        window.__searchWinSheet("searchwin-sitestyle", next);
    };
    if (css) window.__searchWinApplySiteStyle(css);
})();
