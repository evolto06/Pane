// Injected at document start into every page (SearchWin).
// WinUI 3's WebView2 does not expose CoreWebView2Controller.AcceleratorKeyPressed, so a page that
// has keyboard focus would swallow the browser shortcuts. This script reports the combos in the
// command table back to the host, and the host runs the command.
// __TABLE__ and __NONCE__ are replaced by the host before injection.
(() => {
    const table = new Set(__TABLE__);
    const nonce = "__NONCE__";
    const webview = window.chrome && window.chrome.webview;
    if (!webview) return;
    // Keep our own reference so page scripts cannot intercept or replace it later.
    const post = webview.postMessage.bind(webview);

    const codeNames = {
        BracketLeft: "[",
        BracketRight: "]",
        Comma: ",",
        Tab: "tab",
        Escape: "escape",
        ArrowLeft: "left",
        ArrowRight: "right",
        ArrowUp: "up",
        ArrowDown: "down",
        Enter: "return"
    };

    function keyName(e) {
        if (codeNames[e.code]) return codeNames[e.code];
        if (/^Key[A-Z]$/.test(e.code)) return e.code.slice(3).toLowerCase();
        if (/^Digit[0-9]$/.test(e.code)) return e.code.slice(5);
        return null;
    }

    window.addEventListener("keydown", (e) => {
        if (!e.isTrusted) return;
        const name = keyName(e);
        if (!name) return;
        const combo = (e.ctrlKey ? "ctrl+" : "") + (e.altKey ? "alt+" : "") + (e.shiftKey ? "shift+" : "") + name;
        if (!table.has(combo)) return;
        // Escape also belongs to the page (closing its own dialogs), so only report it.
        if (name !== "escape") {
            e.preventDefault();
            e.stopPropagation();
        }
        post({ nonce: nonce, type: "key", combo: combo });
    }, true);
})();
