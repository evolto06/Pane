// Injected at document creation into every page (SearchWin). Reports whether the page has the camera
// or microphone open (a live track from getUserMedia), so a call is never put to sleep.
// __NONCE__ is replaced by the host.
(function () {
    var webview = window.chrome && window.chrome.webview;
    if (!webview) return;
    var post = webview.postMessage.bind(webview);
    var nonce = "__NONCE__";
    var md = navigator.mediaDevices;
    if (!md || typeof md.getUserMedia !== "function") return;
    var live = new Set();
    var last = false;

    function report() {
        var now = live.size > 0;
        if (now === last) return;
        last = now;
        post({ nonce: nonce, type: "media", value: now });
    }

    var original = md.getUserMedia.bind(md);
    md.getUserMedia = function (constraints) {
        return original(constraints).then(function (stream) {
            try {
                stream.getTracks().forEach(function (track) {
                    live.add(track);
                    track.addEventListener("ended", function () { live.delete(track); report(); });
                });
                report();
            } catch (e) {}
            return stream;
        });
    };
})();
