// Shared helper (inlined into other scripts by the host): puts CSS in the sheet named `id`, made the
// first time. A sheet made by script and adopted by the document, not a <style> element: a site whose
// Content-Security-Policy limits styles would turn the element away. The element is the fallback.
if (!window.__searchWinSheet) {
    Object.defineProperty(window, "__searchWinSheet", {
        configurable: true,
        value: function (id, css) {
            try {
                var all = window.__searchWinSheets || (window.__searchWinSheets = {});
                var made = all[id] || (all[id] = new CSSStyleSheet());
                made.replaceSync(css);
                var adopted = document.adoptedStyleSheets;
                if (adopted.indexOf(made) < 0) document.adoptedStyleSheets = adopted.concat([made]);
                return;
            } catch (e) {}
            var put = function () {
                var s = document.getElementById(id);
                if (!s) {
                    s = document.createElement("style");
                    s.id = id;
                    (document.head || document.documentElement).appendChild(s);
                }
                s.textContent = css;
            };
            if (document.documentElement) put();
            else document.addEventListener("DOMContentLoaded", put, { once: true });
        }
    });
}
