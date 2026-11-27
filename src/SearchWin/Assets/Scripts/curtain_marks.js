// Shared helper (inlined by the host), ported from upstream Curtain.swift (Veiling.marks).
// What a thing is, and the marks that say which things on the page are the ones hidden. A thing named
// by where it sat, or by a product id, is hidden only once it is seen to be the same thing. Checked
// again whenever the page changes, before it is drawn. Nothing the same enough, nothing hidden.
if (!window.__searchWinPrint) (function () {
    window.__searchWinPrint = function (el) {
        var media = /^(IMG|VIDEO|IFRAME)$/.test(el.tagName) ? el : el.querySelector("img,video,iframe");
        var src = media ? (media.getAttribute("src") || "").split("?")[0].slice(0, 200) : "";
        var text = (el.textContent || "").replace(/\s+/g, " ").trim().slice(0, 160);
        return el.tagName.toLowerCase() + "\n" + src + "\n" + text;
    };
    var parts = function (print) {
        var at = print.indexOf("\n"), next = print.indexOf("\n", at + 1);
        return { tag: print.slice(0, at), src: print.slice(at + 1, next), text: print.slice(next + 1) };
    };
    var words = function (text) {
        var set = {};
        text.toLowerCase().split(" ").forEach(function (w) { if (w) set[w] = true; });
        return Object.keys(set);
    };
    var alike = function (el, print) {
        var was = parts(print), now = parts(window.__searchWinPrint(el));
        if (was.tag !== now.tag) return false;
        if (!was.text || !now.text) return !was.text && !now.text && was.src === now.src;
        var a = words(was.text), b = words(now.text), shared = 0;
        a.forEach(function (w) { if (b.indexOf(w) >= 0) shared++; });
        return shared / (a.length + b.length - shared) >= 0.75;
    };
    var guards = [], seen = null;
    var mark = function (el, key, on) {
        var list = (el.getAttribute("data-searchwin-veiled") || "").split(" ").filter(function (k) { return k && k !== key; });
        if (on) list.push(key);
        if (list.length) el.setAttribute("data-searchwin-veiled", list.join(" "));
        else el.removeAttribute("data-searchwin-veiled");
    };
    var pass = function () {
        guards.forEach(function (g) {
            var found = [];
            try {
                found = Array.prototype.filter.call(document.querySelectorAll(g.s), function (el) { return alike(el, g.p); });
            } catch (e) {}
            var said = parts(g.p).text;
            if (!found.length && g.f && said.length >= 4) {
                try {
                    var kin = document.querySelectorAll(g.f);
                    for (var i = 0; i < kin.length && i < 1000; i++) {
                        if (window.__searchWinPrint(kin[i]) === g.p) found.push(kin[i]);
                    }
                } catch (e) {}
            }
            if (found.length !== 1) found = [];
            try {
                document.querySelectorAll('[data-searchwin-veiled~="' + g.k + '"]').forEach(function (el) {
                    if (found.indexOf(el) < 0) mark(el, g.k, false);
                });
            } catch (e) {}
            found.forEach(function (el) { mark(el, g.k, true); });
        });
    };
    // The things to check, read from the comments in the site's sheet.
    window.__searchWinGuard = function (css) {
        guards = [];
        var re = /\/\*searchwin-guard (.*?)\*\//g, m;
        while ((m = re.exec(css))) {
            try { guards.push(JSON.parse(m[1])); } catch (e) {}
        }
        if (guards.length && !seen) {
            var start = function () {
                seen = new MutationObserver(function () { if (guards.length) pass(); });
                seen.observe(document, { childList: true, subtree: true, characterData: true,
                                         attributes: true, attributeFilter: ["src", "class", "id"] });
                pass();
            };
            start();
        }
        pass();
    };
})();
