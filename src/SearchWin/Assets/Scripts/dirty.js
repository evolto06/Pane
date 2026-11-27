// Injected at document creation into every page (SearchWin). Reports whether the page holds typed text
// that was not sent, so the tab is not put to sleep with something half written in it.
// A field counts once a person has typed in it and it is not empty; a form being submitted clears
// the fields in it. __NONCE__ is replaced by the host.
(function () {
    var webview = window.chrome && window.chrome.webview;
    if (!webview) return;
    var post = webview.postMessage.bind(webview);
    var nonce = "__NONCE__";
    var edited = new Set();
    var last = false;

    function report() {
        var now = edited.size > 0;
        if (now === last) return;
        last = now;
        post({ nonce: nonce, type: "dirty", value: now });
    }

    function empty(el) {
        if (el.isContentEditable && !("value" in el)) return !(el.textContent || "").trim();
        return !el.value;
    }

    function field(el) {
        if (!el || el.nodeType !== 1) return false;
        var tag = el.localName;
        if (tag === "textarea") return true;
        if (tag === "input") {
            var t = (el.type || "text").toLowerCase();
            return t !== "checkbox" && t !== "radio" && t !== "button" && t !== "submit" &&
                   t !== "range" && t !== "file" && t !== "color" && t !== "hidden";
        }
        return el.isContentEditable === true;
    }

    window.addEventListener("input", function (e) {
        if (!e.isTrusted) return;
        var el = e.target;
        if (!field(el)) return;
        if (empty(el)) edited.delete(el); else edited.add(el);
        report();
    }, true);

    window.addEventListener("submit", function (e) {
        var form = e.target;
        if (!form || !form.contains) return;
        edited.forEach(function (el) { if (form.contains(el)) edited.delete(el); });
        report();
    }, true);
})();
