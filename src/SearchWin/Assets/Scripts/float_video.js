// Run by the host (Ctrl+Shift+P) with a user gesture (SearchWin). Puts the largest playing video of the page
// into picture-in-picture, which Chromium keeps above other apps; run again, it brings the video back.
// Resolves to "entered", "exited", "none" (nothing is playing) or "failed".
(function () {
    "use strict";
    if (document.pictureInPictureElement) {
        return document.exitPictureInPicture().then(function () { return "exited"; }, function () { return "failed"; });
    }
    var best = null, bestArea = 0;
    Array.prototype.forEach.call(document.querySelectorAll("video"), function (v) {
        if (v.paused || v.ended || v.readyState < 2 || !v.videoWidth) return;
        var r = v.getBoundingClientRect();
        var w = Math.max(0, Math.min(r.right, innerWidth) - Math.max(r.left, 0));
        var h = Math.max(0, Math.min(r.bottom, innerHeight) - Math.max(r.top, 0));
        // Playing but scrolled away still counts, a little: size decides, what is on screen breaks ties.
        var area = Math.max(w * h, 1) + r.width * r.height * 0.001;
        if (area > bestArea) { best = v; bestArea = area; }
    });
    if (!best) return "none";
    best.disablePictureInPicture = false;
    return best.requestPictureInPicture().then(function () { return "entered"; }, function () { return "failed"; });
})()
