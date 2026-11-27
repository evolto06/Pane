// Embedded page-find helper for SearchWin (Ctrl+F).
// Keeps highlight state isolated on window.__searchWinFind without mutating DOM text nodes.
(() => {
    const stateKey = "__searchWinFind";
    const styleId = "__searchWinFindStyle";

    function ensureState() {
        if (!window[stateKey]) {
            window[stateKey] = {
                query: "",
                ranges: [],
                index: -1
            };
        }
        if (typeof CSS !== "undefined" && CSS.highlights && !document.getElementById(styleId)) {
            const style = document.createElement("style");
            style.id = styleId;
            // The host replaces these tokens with the Palette's find colors before injection.
            style.textContent =
                "::highlight(searchwin-match) { background-color: __FIND_MATCH__; color: inherit; }" +
                "::highlight(searchwin-current) { background-color: __FIND_CURRENT__; color: __FIND_CURRENT_TEXT__; }";
            (document.head || document.documentElement).appendChild(style);
        }
        return window[stateKey];
    }

    function clearHighlights() {
        const state = ensureState();
        state.query = "";
        state.ranges = [];
        state.index = -1;
        if (typeof CSS !== "undefined" && CSS.highlights) {
            CSS.highlights.delete("searchwin-match");
            CSS.highlights.delete("searchwin-current");
        }
        const sel = window.getSelection();
        if (sel) sel.removeAllRanges();
        return { count: 0, index: 0 };
    }

    function isVisible(node) {
        let el = node.parentElement;
        while (el) {
            const tag = el.localName;
            if (tag === "script" || tag === "style" || tag === "noscript" || tag === "template") {
                return false;
            }
            if (el.hidden) return false;
            el = el.parentElement;
        }
        const parent = node.parentElement;
        if (!parent) return false;
        const style = getComputedStyle(parent);
        return style.display !== "none" && style.visibility !== "hidden";
    }

    function collectMatches(query) {
        const needle = query.toLowerCase();
        const ranges = [];
        const root = document.body || document.documentElement;
        if (!root || !needle) return ranges;

        const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
        let node;
        while ((node = walker.nextNode())) {
            if (!node.nodeValue || !isVisible(node)) continue;
            const hay = node.nodeValue.toLowerCase();
            let pos = 0;
            while (ranges.length < 1000) {
                const hit = hay.indexOf(needle, pos);
                if (hit < 0) break;
                const range = document.createRange();
                range.setStart(node, hit);
                range.setEnd(node, hit + needle.length);
                ranges.push(range);
                pos = hit + needle.length;
            }
            if (ranges.length >= 1000) break;
        }
        return ranges;
    }

    function paint(state) {
        if (state.ranges.length === 0 || state.index < 0) {
            if (typeof CSS !== "undefined" && CSS.highlights) {
                CSS.highlights.delete("searchwin-match");
                CSS.highlights.delete("searchwin-current");
            }
            return;
        }

        const current = state.ranges[state.index];
        if (typeof CSS !== "undefined" && CSS.highlights && typeof Highlight !== "undefined") {
            const others = state.ranges.filter((_, i) => i !== state.index);
            CSS.highlights.set("searchwin-match", new Highlight(...others));
            CSS.highlights.set("searchwin-current", new Highlight(current));
        } else {
            const sel = window.getSelection();
            if (sel) {
                sel.removeAllRanges();
                sel.addRange(current);
            }
        }

        try {
            const rect = current.getBoundingClientRect();
            if (rect.top < 0 || rect.bottom > window.innerHeight) {
                const el = current.startContainer.parentElement;
                if (el && el.scrollIntoView) {
                    el.scrollIntoView({ block: "center", inline: "nearest" });
                }
            }
        } catch (_) {}
    }

    window.__searchWinFindAction = function (action, query, forward) {
        if (action === "clear") {
            return clearHighlights();
        }
        const q = (query || "").trim();
        if (!q) {
            return clearHighlights();
        }
        const state = ensureState();
        if (state.query !== q) {
            state.query = q;
            state.ranges = collectMatches(q);
            state.index = state.ranges.length > 0 ? 0 : -1;
        } else if (state.ranges.length > 0 && action === "step") {
            const delta = forward ? 1 : -1;
            state.index = (state.index + delta + state.ranges.length) % state.ranges.length;
        }
        paint(state);
        return {
            count: state.ranges.length,
            index: state.index >= 0 ? state.index + 1 : 0
        };
    };
})();
