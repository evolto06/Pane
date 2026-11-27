// Darken this site (SearchWin). Injected at document creation while the setting is on, and run again by the host
// when the person presses Ctrl+Shift+D. It makes a light page dark with the page's own colors: every background
// that is light is moved to the dark end of its own hue, and every dark text color to the light end of its own,
// so a page keeps its blues and greens and does not come out as a photographic negative. Images, video,
// canvases, frames and SVG drawings are left exactly as they are. __HOSTS__ is the list of sites that are
// darkened; __LEVELS__ is { ground, ink } from the app's palette, as lightness between 0 and 1.
(function () {
    "use strict";
    var hosts = __HOSTS__;
    var levels = __LEVELS__;
    var host = location.hostname.toLowerCase().replace(/^www\./, "");

    var state = window.__searchWinDuskState;
    if (state) {
        state.hosts = hosts;
        state.levels = levels;
        if (state.apply) state.apply(hosts.indexOf(host) >= 0);
        return;
    }
    state = window.__searchWinDuskState = { hosts: hosts, levels: levels, on: false, apply: null };

    var SKIP = { IMG: 1, PICTURE: 1, VIDEO: 1, CANVAS: 1, IFRAME: 1, OBJECT: 1, EMBED: 1, SVG: 1, SCRIPT: 1, STYLE: 1, LINK: 1, META: 1, HEAD: 1, NOSCRIPT: 1, SOURCE: 1 };
    var saved = new WeakMap();
    var queue = [];
    var scheduled = false;
    var observer = null;
    var pageIsLight = true;

    // A computed color such as three numbers in brackets, with or without alpha, becomes [r, g, b, a].
    function parse(text) {
        var n = (text || "").match(/[\d.]+/g);
        if (!n || n.length < 3) return null;
        return [+n[0], +n[1], +n[2], n.length > 3 ? +n[3] : 1];
    }

    function toHsl(r, g, b) {
        r /= 255; g /= 255; b /= 255;
        var max = Math.max(r, g, b), min = Math.min(r, g, b), l = (max + min) / 2, h = 0, s = 0;
        if (max !== min) {
            var d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max === r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max === g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60;
        }
        return [h, s, l];
    }

    function css(h, s, l, a) {
        var out = "hsl(" + Math.round(h) + " " + Math.round(s * 100) + "% " + Math.round(l * 1000) / 10 + "%";
        return out + (a < 1 ? " / " + a + ")" : ")");
    }

    // Light backgrounds go to the dark end of their own hue; dark ones stay dark.
    function background(c) {
        var hsl = toHsl(c[0], c[1], c[2]);
        var ground = levels.ground, l = hsl[2];
        var next = l >= 0.5 ? ground + (1 - l) * 0.34 : Math.min(l, ground + 0.2);
        return css(hsl[0], hsl[1] * 0.85, next, c[3]);
    }

    // Dark text goes to the light end of its own hue; light text stays.
    function text(c) {
        var hsl = toHsl(c[0], c[1], c[2]);
        var ink = levels.ink, l = hsl[2];
        var next = l < 0.62 ? ink - l * 0.45 : l;
        return css(hsl[0], hsl[1], next, c[3]);
    }

    function border(c) {
        var hsl = toHsl(c[0], c[1], c[2]);
        var next = hsl[2] >= 0.5 ? levels.ground + (1 - hsl[2]) * 0.5 + 0.08 : hsl[2];
        return css(hsl[0], hsl[1] * 0.8, next, c[3]);
    }

    function remember(el, prop) {
        var all = saved.get(el);
        if (!all) saved.set(el, all = {});
        if (!(prop in all)) all[prop] = [el.style.getPropertyValue(prop), el.style.getPropertyPriority(prop)];
    }

    function put(el, prop, value) {
        remember(el, prop);
        el.style.setProperty(prop, value, "important");
    }

    function dress(el) {
        if (!el || el.nodeType !== 1 || SKIP[el.tagName.toUpperCase()] || el.closest && el.closest("svg")) return;
        var s = getComputedStyle(el);
        var bg = parse(s.backgroundColor);
        if (bg && bg[3] > 0.05 && s.backgroundImage === "none") put(el, "background-color", background(bg));
        var fg = parse(s.color);
        if (fg) put(el, "color", text(fg));
        var sides = ["top", "right", "bottom", "left"];
        for (var i = 0; i < 4; i++) {
            if (parseFloat(s["border" + sides[i][0].toUpperCase() + sides[i].slice(1) + "Width"]) > 0) {
                var bc = parse(s["border" + sides[i][0].toUpperCase() + sides[i].slice(1) + "Color"]);
                if (bc && bc[3] > 0.05) put(el, "border-" + sides[i] + "-color", border(bc));
            }
        }
    }

    function drain(deadline) {
        scheduled = false;
        var count = 0;
        while (queue.length && count < 400) {
            var el = queue.shift();
            if (state.on) dress(el);
            count++;
        }
        if (queue.length) schedule();
    }

    function schedule() {
        if (scheduled) return;
        scheduled = true;
        if (window.requestIdleCallback) requestIdleCallback(drain, { timeout: 120 });
        else setTimeout(drain, 16);
    }

    function enqueueTree(root) {
        if (!root || root.nodeType !== 1) return;
        queue.push(root);
        var all = root.querySelectorAll("*");
        for (var i = 0; i < all.length; i++) queue.push(all[i]);
        schedule();
    }

    function lightPage() {
        var el = document.body || document.documentElement;
        var c = parse(getComputedStyle(el).backgroundColor);
        if (!c || c[3] < 0.05) c = parse(getComputedStyle(document.documentElement).backgroundColor);
        if (!c || c[3] < 0.05) return true; // no background at all: the browser's white
        return toHsl(c[0], c[1], c[2])[2] >= 0.45;
    }

    function start() {
        // A page that is dark already is left alone.
        pageIsLight = lightPage();
        if (!pageIsLight) { state.on = false; return; }
        state.on = true;
        document.documentElement.style.setProperty("color-scheme", "dark");
        var root = document.documentElement;
        put(root, "background-color", css(0, 0, levels.ground, 1));
        enqueueTree(root);
        if (!observer) {
            observer = new MutationObserver(function (records) {
                if (!state.on) return;
                records.forEach(function (r) {
                    r.addedNodes.forEach(function (n) { enqueueTree(n); });
                    if (r.type === "attributes" && r.target && !(r.attributeName === "style" && saved.has(r.target))) queue.push(r.target);
                });
                schedule();
            });
        }
        observer.observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ["class"] });
    }

    function stop() {
        state.on = false;
        if (observer) observer.disconnect();
        queue.length = 0;
        document.documentElement.style.removeProperty("color-scheme");
        var all = [document.documentElement].concat(Array.prototype.slice.call(document.querySelectorAll("*")));
        all.forEach(function (el) {
            var props = saved.get(el);
            if (!props) return;
            Object.keys(props).forEach(function (p) {
                if (props[p][0]) el.style.setProperty(p, props[p][0], props[p][1]);
                else el.style.removeProperty(p);
            });
            saved.delete(el);
        });
    }

    state.apply = function (on) {
        if (on && !state.on) {
            if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start, { once: true });
            else start();
        } else if (!on && state.on) {
            stop();
        }
    };

    state.apply(hosts.indexOf(host) >= 0);
})();
