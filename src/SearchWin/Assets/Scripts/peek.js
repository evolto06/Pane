// Injected at document start while Peek is on (SearchWin). A shift-click on a link opens it in the
// peek panel over the page instead of a new window. __NONCE__ is replaced by the host before injection.
(() => {
    const nonce = "__NONCE__";
    const webview = window.chrome && window.chrome.webview;
    if (!webview) return;
    const post = webview.postMessage.bind(webview);

    function anchorOf(event) {
        const path = event.composedPath ? event.composedPath() : [];
        for (const node of path) {
            if (node && node.tagName === "A" && node.href) return node;
        }
        const target = event.target && event.target.closest ? event.target.closest("a[href]") : null;
        return target;
    }

    window.addEventListener("click", (e) => {
        if (!e.isTrusted || !e.shiftKey || e.ctrlKey || e.altKey || e.metaKey || e.button !== 0) return;
        const link = anchorOf(e);
        if (!link) return;
        let url;
        try { url = new URL(link.href, location.href); } catch (_) { return; }
        if (url.protocol !== "http:" && url.protocol !== "https:") return;
        e.preventDefault();
        e.stopPropagation();
        post({ nonce: nonce, type: "peek", url: url.href });
    }, true);
})();
