// Injected at document creation into every page (SearchWin). Hide Elements: puts the stylesheet for
// this site in before the document has a body, so nothing is ever seen arriving and then leaving.
// __MAP__ is { host: css } for every site with something hidden; only this site's entry is kept.
(function () {
    /*__SHEETS__*/
    /*__MARKS__*/
    var host = location.hostname.toLowerCase().replace(/^www\./, "");
    var map = __MAP__;
    var css = Object.prototype.hasOwnProperty.call(map, host) ? map[host] : "";
    // Also the way the host brings a change to a page that is already open.
    window.__searchWinApplyVeils = function (next) {
        window.__searchWinSheet("searchwin-veil", next);
        window.__searchWinGuard(next);
    };
    if (css) window.__searchWinApplyVeils(css);
})();
