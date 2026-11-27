// Reading mode (SearchWin), ported from upstream Reader.swift (MIT): the article, and nothing that was
// arranged around it. The article is the piece of the page carrying the most prose, punished for the
// share of it that is links, because navigation, related-articles rails and comment threads are made of
// links and prose is not.
// Run by the host with ExecuteScriptAsync. Answers "read:<scrollY>" or "none:<scrollY>" (a page with no
// article gets a "No article on this page" note instead of an empty page).
// __SHEET__ (reader.css with the palette in front), __LOOK__ ("system", "light" or "dark") and
// __NONCE__ are replaced by the host.
(function () {
    var sheet = __SHEET__;
    var readerLook = __LOOK__;
    var nonce = "__NONCE__";
    var NOTE = "No article on this page";
    var scrolled = Math.round(window.scrollY || 0);

    function lookToggle() {
        var box = document.createElement("div");
        box.id = "searchwin-look";
        var webview = window.chrome && window.chrome.webview;
        [["light", "☀", "Light"], ["system", "◐", "As the window is"], ["dark", "☾", "Dark"]].forEach(function (o) {
            var b = document.createElement("button");
            b.type = "button";
            b.textContent = o[1];
            b.title = o[2];
            b.setAttribute("aria-pressed", String(o[0] === readerLook));
            b.addEventListener("click", function () {
                readerLook = o[0];
                if (o[0] === "system") document.documentElement.removeAttribute("data-searchwin-look");
                else document.documentElement.setAttribute("data-searchwin-look", o[0]);
                Array.prototype.forEach.call(box.children, function (c) { c.setAttribute("aria-pressed", String(c === b)); });
                if (webview) webview.postMessage({ nonce: nonce, type: "readerLook", look: o[0] });
            });
            box.appendChild(b);
        });
        return box;
    }

    // Puts the reading page in place of the page: the title, where it is from, and what to read. The
    // page's own stylesheets go first, or they reach the reading page through every rule written for a
    // bare element and every font the page loaded. Ours have a searchwin- id and stay.
    function present(wrap, title, from) {
        if (readerLook === "system") document.documentElement.removeAttribute("data-searchwin-look");
        else document.documentElement.setAttribute("data-searchwin-look", readerLook);
        var theirs = document.querySelectorAll('style, link[rel~="stylesheet" i]');
        for (var i = 0; i < theirs.length; i++) {
            if ((theirs[i].id || "").indexOf("searchwin-") !== 0) theirs[i].remove();
        }
        document.documentElement.removeAttribute("style");
        document.body.removeAttribute("style");
        var style = document.createElement("style");
        style.id = "searchwin-reader-sheet";
        style.textContent = sheet;
        var top = document.createElement("h1");
        top.textContent = title;
        var line = document.createElement("p");
        line.className = "searchwin-from";
        line.textContent = from;
        wrap.id = "searchwin-reader";
        document.body.innerHTML = "";
        (document.head || document.documentElement).appendChild(style);
        wrap.insertBefore(line, wrap.firstChild);
        wrap.insertBefore(top, wrap.firstChild);
        document.body.appendChild(wrap);
        document.body.appendChild(lookToggle());
        window.scrollTo(0, 0);
    }

    function prose(el) {
        var paragraphs = el.querySelectorAll("p");
        if (paragraphs.length < 2) return 0;
        var letters = 0;
        for (var i = 0; i < paragraphs.length; i++) {
            letters += (paragraphs[i].innerText || "").length;
        }
        if (letters < 400) return 0;
        // A rail of related links is almost all link; an article that cites its sources a tenth of
        // itself at most. The ratio is taken from textContent, which asks for no layout.
        var whole = (el.textContent || "").length;
        if (!whole) return 0;
        var inside = 0, links = el.querySelectorAll("a");
        for (var j = 0; j < links.length; j++) {
            inside += (links[j].textContent || "").length;
        }
        return letters * (1 - Math.min(inside / whole, 1));
    }

    function best() {
        var candidates = document.querySelectorAll(
            'article, main, [role="main"], .post, .entry, .article, .content, #content, div, section'
        );
        var top = null, mark = 0;
        for (var i = 0; i < candidates.length; i++) {
            var el = candidates[i], score = prose(el);
            if (!score) continue;
            if (!top) { top = el; mark = score; continue; }
            // Between a box and one it holds, the smaller is taken unless the larger is clearly better,
            // not merely bigger: the box around an article and its comments scores a little above the
            // article. A quarter is the margin.
            if (top.contains(el)) {
                if (score * 1.25 > mark) { top = el; mark = score; }
            } else if (el.contains(top)) {
                if (score > mark * 1.25) { top = el; mark = score; }
            } else if (score > mark) {
                top = el; mark = score;
            }
        }
        return top;
    }

    // Already an article: going back can bring one as it was left.
    if (document.getElementById("searchwin-reader")) return "read:" + scrolled;

    var article = best();
    if (!article) {
        var empty = document.createElement("div");
        var note = document.createElement("p");
        note.className = "searchwin-note";
        note.textContent = NOTE + ".";
        empty.appendChild(note);
        present(empty, document.title || NOTE, location.host.replace(/^www\./, ""));
        return "none:" + scrolled;
    }

    // The photo an article opens with isn't always in it: the first large picture before the text comes
    // too, looked for no more than four boxes out, and never in a menu, a rail or a footer.
    var lead = null;
    for (var up = article.parentElement, depth = 0;
         up && up !== document.body && depth < 4 && !lead;
         up = up.parentElement, depth++) {
        var shown = up.querySelectorAll("figure, picture");
        for (var l = 0; l < shown.length && !lead; l++) {
            var face = shown[l].querySelector("img");
            if (face && article.compareDocumentPosition(shown[l]) === Node.DOCUMENT_POSITION_PRECEDING &&
                !shown[l].closest('nav, aside, footer, [role="banner"]') &&
                face.getBoundingClientRect().width >= 400) lead = shown[l];
        }
    }

    // A chart's frame is as tall as its own script made it, and that script won't run in the reader.
    var framed = article.querySelectorAll("iframe");
    for (var z = 0; z < framed.length; z++) {
        framed[z].setAttribute("data-searchwin-height", Math.round(framed[z].getBoundingClientRect().height));
    }

    // The size a drawing in the text is given goes with the page's styles: it is written onto it.
    var drawings = article.querySelectorAll("svg");
    for (var dr = 0; dr < drawings.length; dr++) {
        if (drawings[dr].parentElement.closest("svg")) continue;
        var drawn = drawings[dr].getBoundingClientRect();
        drawings[dr].setAttribute("width", Math.round(drawn.width));
        drawings[dr].setAttribute("height", Math.round(drawn.height));
    }

    // Some sites keep an article's byline, its takeaways and the video it opens with between the
    // headline and the text, outside the part with the most prose. Such parts come along, in the page's
    // order, when drawn on the page and not from a menu, a rail or a footer.
    var heading = document.querySelector("h1");
    var above = [];
    if (heading) {
        var found = document.querySelectorAll('[class*="byline" i],[class*="takeaways" i],[class*="lede" i],h2');
        for (var a = 0; a < found.length; a++) {
            var part = found[a];
            if (part.contains(article) || article.contains(part) ||
                above.some(function (o) { return o.contains(part); })) continue;
            if (!(heading.compareDocumentPosition(part) & Node.DOCUMENT_POSITION_FOLLOWING)) continue;
            if (!(article.compareDocumentPosition(part) & Node.DOCUMENT_POSITION_PRECEDING)) continue;
            if (part.closest('nav, aside, footer, [role="banner"]') || !part.getClientRects().length) continue;
            above.push(part);
        }
    }

    // Every picture is resolved while the real page is still standing: currentSrc is what the browser
    // actually chose and loaded, after srcset, sizes and <picture> have had their say.
    var late = ["data-src", "data-original", "data-lazy-src", "data-lazy",
                "data-full-src", "data-hi-res-src", "data-image", "data-echo"];
    var pictures = Array.prototype.slice.call(article.querySelectorAll("img"));
    if (lead) pictures = pictures.concat(Array.prototype.slice.call(lead.querySelectorAll("img")));
    above.forEach(function (o) {
        pictures = pictures.concat(Array.prototype.slice.call(o.querySelectorAll("img")));
    });
    for (var pi = 0; pi < pictures.length; pi++) {
        var picture = pictures[pi];
        picture.setAttribute("loading", "eager");
        var real = picture.currentSrc || picture.getAttribute("src") || "";
        // A one-pixel placeholder counts as nothing.
        if (!real || real.indexOf("data:image") === 0 || picture.naturalWidth <= 2) {
            for (var k = 0; k < late.length; k++) {
                var kept = picture.getAttribute(late[k]);
                if (kept) { real = kept; break; }
            }
        }
        if (real) picture.setAttribute("src", real);
        var lateSet = picture.getAttribute("data-srcset");
        if (lateSet && !picture.getAttribute("srcset")) picture.setAttribute("srcset", lateSet);
    }

    // What the page's own styles hide, seen while they still apply: the reading page goes without them,
    // and a label meant only for screen readers, a menu folded shut or the mobile copy of a table would
    // all come into view. Not a box that holds paragraphs: an article's folded-away rest is the article.
    var inherent = /^(SOURCE|TRACK|PARAM|AREA|TEMPLATE|BR|WBR|SCRIPT|STYLE|NOSCRIPT)$/;
    var every = [];
    [article].concat(above).forEach(function (root) {
        every = every.concat(Array.prototype.slice.call(root.querySelectorAll("*")));
    });
    for (var h = 0; h < every.length; h++) {
        var el = every[h];
        if (inherent.test(el.tagName) || el.closest("details:not([open])")) continue;
        var look = getComputedStyle(el);
        var gone = look.display === "none" || look.visibility === "hidden";
        if (!gone && (look.overflow === "hidden" || look.clip !== "auto")) {
            var box = el.getBoundingClientRect();
            // The usual way of hiding text from sight but not from a screen reader.
            gone = box.width <= 1 && box.height <= 1;
        }
        if (gone && !(look.display === "none" && el.querySelector("p"))) el.setAttribute("data-searchwin-hidden", "");
    }

    var title = (heading && heading.innerText.trim()) || document.title;

    var wrap = document.createElement("div");
    wrap.innerHTML = article.innerHTML;
    for (var o = above.length - 1; o >= 0; o--) {
        var copy = above[o].cloneNode(true);
        copy.classList.add("searchwin-above");
        wrap.insertBefore(copy, wrap.firstChild);
    }

    var hidden = wrap.querySelectorAll("[data-searchwin-hidden]");
    for (var d = 0; d < hidden.length; d++) hidden[d].remove();
    // A style written on an element is the page's styling too: a fixed width, a white font for a dark
    // box that isn't there any more.
    var styled = wrap.querySelectorAll("[style]");
    for (var y = 0; y < styled.length; y++) styled[y].removeAttribute("style");
    // The photo comes without the topper's own classes and styles.
    if (lead) {
        var opening = lead.cloneNode(true);
        var parts = [opening].concat(Array.prototype.slice.call(opening.querySelectorAll("*")));
        for (var x = 0; x < parts.length; x++) {
            parts[x].removeAttribute("class");
            parts[x].removeAttribute("style");
        }
        var after = wrap.firstChild;
        while (after && after.classList && after.classList.contains("searchwin-above")) after = after.nextSibling;
        wrap.insertBefore(opening, after);
    }

    // A picture in a button, a click to see it larger, is the picture: the button goes and what it holds stays.
    var pressed = wrap.querySelectorAll("button");
    for (var bi = 0; bi < pressed.length; bi++) {
        if (!pressed[bi].querySelector("img, picture, video")) continue;
        while (pressed[bi].firstChild) pressed[bi].parentNode.insertBefore(pressed[bi].firstChild, pressed[bi]);
        pressed[bi].remove();
    }

    // What was arranged around the words rather than being part of them. Not header: an article's
    // opening image lives there as often as not.
    var clutter = wrap.querySelectorAll(
        'script,style,noscript,form,nav,aside,footer,button,input,select,textarea,' +
        '[role="complementary"],[role="navigation"],[role="banner"],[aria-hidden="true"],' +
        '.video-js > [class*="vjs-"]:not(video)'
    );
    for (var c = 0; c < clutter.length; c++) clutter[c].remove();

    // So does a box inviting you to a newsletter. Only a short one.
    var invites = wrap.querySelectorAll('[class*="newsletter" i]');
    for (var n = 0; n < invites.length; n++) {
        if (invites[n].querySelectorAll("p").length < 3) invites[n].remove();
    }

    // Embedded video is part of the article, and so is a chart or a map from one of the chart makers a
    // newsroom puts in it, at the height it had. Any other frame is not: an advertisement, a widget.
    var players = /youtube|youtu\.be|vimeo|dailymotion|loom\.com|streamable|wistia|ted\.com/i;
    var charts = /flourish|flo\.uri\.sh|datawrapper|dwcdn\.net|infogram|tableau|ig\.ft\.com|google\.com\/maps/i;
    var frames = wrap.querySelectorAll("iframe");
    for (var f = 0; f < frames.length; f++) {
        var where = frames[f].getAttribute("src") || frames[f].getAttribute("data-src") || "";
        if (players.test(where)) {
            frames[f].setAttribute("src", where);
            frames[f].removeAttribute("height");
            frames[f].removeAttribute("width");
        } else if (where && charts.test(where)) {
            var tall = +frames[f].getAttribute("data-searchwin-height");
            frames[f].setAttribute("src", where);
            frames[f].setAttribute("style", "height:" + (tall > 60 ? tall : 420) + "px");
            frames[f].className = "searchwin-chart";
        } else {
            frames[f].remove();
        }
    }

    // A video's poster, which its player also shows as a picture beside it: once is enough.
    var videos = wrap.querySelectorAll("video"), posters = [];
    for (var v = 0; v < videos.length; v++) {
        if (videos[v].poster) posters.push(videos[v].poster);
    }
    var stills = wrap.querySelectorAll("img");
    for (var t = 0; t < stills.length; t++) {
        if (posters.indexOf(stills[t].src) >= 0 && !stills[t].closest("video")) stills[t].remove();
    }

    // A video its player fed from the page itself, through a blob: address, has nothing to play once
    // that player is gone. It plays from the plain stream it names beside that; with none, it is its
    // poster; with no poster, it goes.
    for (var q = 0; q < videos.length; q++) {
        var video = videos[q], fed = /^blob:/.test(video.getAttribute("src") || ""), plain = "";
        var named = video.querySelectorAll("source");
        for (var m = 0; m < named.length; m++) {
            if (/^blob:/.test(named[m].getAttribute("src") || "")) fed = true;
            else if (!plain && /^https?:/.test(named[m].src)) plain = named[m].src;
        }
        if (!fed) continue;
        if (plain) {
            for (var r = 0; r < named.length; r++) named[r].remove();
            video.setAttribute("preload", "metadata");
            video.setAttribute("src", plain);
            video.setAttribute("controls", "");
            video.setAttribute("playsinline", "");
            video.removeAttribute("autoplay");
            var player = video.parentNode.closest(".video-js");
            if (player) player.parentNode.replaceChild(video, player);
        } else if (video.poster) {
            var still = document.createElement("img");
            still.setAttribute("src", video.poster);
            video.parentNode.replaceChild(still, video);
        } else {
            video.remove();
        }
    }

    // A picture with nothing behind it is a broken icon, which is worse than no picture at all.
    var kept2 = wrap.querySelectorAll("img");
    for (var g = 0; g < kept2.length; g++) {
        var src = kept2[g].getAttribute("src") || "";
        if (!src || src.indexOf("data:image") === 0) kept2[g].remove();
    }

    // A box whose content went goes too, rather than stay as an empty band.
    var boxes = wrap.querySelectorAll("figure, picture, div, section, p");
    for (var e = boxes.length - 1; e >= 0; e--) {
        if (!boxes[e].textContent.trim() &&
            !boxes[e].querySelector("img, video, audio, iframe, svg, canvas, table")) boxes[e].remove();
    }

    // The article's own heading goes when it only says the title again, which the reader puts on top.
    var own = wrap.querySelector("h1");
    if (own && own.textContent.replace(/\s+/g, " ").trim().toLowerCase() ===
        title.replace(/\s+/g, " ").toLowerCase()) own.remove();

    present(wrap, title, location.host.replace(/^www\./, ""));
    return "read:" + scrolled;
})()
