// Injected at document creation while Passwords is on (SearchWin). It watches sign-in fields and tells the host
// three things, and nothing else: a username or password field took focus (with where it is, so the host can
// offer saved accounts beneath it), a sign-in form was submitted (so the host can ask to save once the sign-in
// is known to have worked), and the page finished loading (and whether it still has a password field).
// It runs only in the top frame: a frame of another site never gets offers, and never reports a password.
// __NONCE__ is replaced by the host before injection.
(function () {
    "use strict";
    if (window !== window.top) return;
    var webview = window.chrome && window.chrome.webview;
    if (!webview) return;
    var nonce = "__NONCE__";

    function post(message) {
        message.nonce = nonce;
        message.type = "form";
        message.origin = location.origin;
        webview.postMessage(message);
    }

    function visible(el) {
        if (!el || !el.getBoundingClientRect) return false;
        var r = el.getBoundingClientRect();
        if (r.width < 2 || r.height < 2) return false;
        var s = getComputedStyle(el);
        return s.visibility !== "hidden" && s.display !== "none";
    }

    function isPassword(el) {
        return el && el.tagName === "INPUT" && el.type === "password";
    }

    function textual(el) {
        if (!el || el.tagName !== "INPUT") return false;
        var t = (el.type || "text").toLowerCase();
        return t === "text" || t === "email" || t === "tel" || t === "";
    }

    function scope(el) {
        return el.form || el.closest("form") || document;
    }

    // The username field that belongs with a password field: the last visible text field before it.
    function usernameFor(password) {
        var all = Array.prototype.slice.call(scope(password).querySelectorAll("input"));
        var found = null;
        for (var i = 0; i < all.length; i++) {
            if (all[i] === password) break;
            if (textual(all[i]) && visible(all[i])) found = all[i];
        }
        return found;
    }

    // A password field on the page, for a username field with the password on the same or a later step.
    function passwordIn(el) {
        var list = Array.prototype.slice.call(scope(el).querySelectorAll("input[type=password]"));
        for (var i = 0; i < list.length; i++) if (visible(list[i])) return list[i];
        return null;
    }

    function hasPasswordField() {
        var list = document.querySelectorAll("input[type=password]");
        for (var i = 0; i < list.length; i++) if (visible(list[i])) return true;
        return false;
    }

    document.addEventListener("focusin", function (e) {
        var el = e.target;
        var kind = null;
        if (isPassword(el)) kind = "password";
        else if (textual(el) && passwordIn(el)) kind = "username";
        if (!kind || !visible(el)) return;
        var r = el.getBoundingClientRect();
        post({ op: "focus", field: kind, x: r.left, y: r.bottom, w: r.width, h: r.height });
    }, true);

    function report(form) {
        var password = form.querySelector("input[type=password]");
        if (!password || !password.value) return;
        var user = usernameFor(password);
        post({ op: "submit", username: user ? user.value : "", password: password.value });
    }

    document.addEventListener("submit", function (e) {
        if (e.target && e.target.tagName === "FORM") report(e.target);
    }, true);

    // Sign-in forms that never submit (a script sends them): a click on a button, or Enter in the field.
    document.addEventListener("click", function (e) {
        var button = e.target && e.target.closest ? e.target.closest("button, input[type=submit], input[type=button]") : null;
        if (!button) return;
        var form = button.form || button.closest("form");
        if (form && form.querySelector("input[type=password]")) report(form);
    }, true);

    document.addEventListener("keydown", function (e) {
        if (e.key === "Enter" && isPassword(e.target)) {
            var form = e.target.form || e.target.closest("form");
            if (form) report(form);
        }
    }, true);

    function loaded() {
        // A moment for pages that draw their forms with script.
        setTimeout(function () { post({ op: "loaded", hasPasswordForm: hasPasswordField() }); }, 600);
    }
    if (document.readyState === "complete") loaded();
    else window.addEventListener("load", loaded, { once: true });

    function setValue(el, value) {
        var proto = Object.getPrototypeOf(el);
        var setter = Object.getOwnPropertyDescriptor(proto, "value");
        if (setter && setter.set) setter.set.call(el, value);
        else el.value = value;
        el.dispatchEvent(new Event("input", { bubbles: true }));
        el.dispatchEvent(new Event("change", { bubbles: true }));
    }

    // Called by the host when the person picks an account. Nothing is ever filled before that.
    Object.defineProperty(window, "__searchWinFill", {
        configurable: true,
        value: function (username, password) {
            var focus = document.activeElement;
            var password_field = isPassword(focus) ? focus : (focus && textual(focus) ? passwordIn(focus) : null);
            if (!password_field) password_field = passwordIn(document);
            var user_field = textual(focus) ? focus : (password_field ? usernameFor(password_field) : null);
            if (user_field && username) setValue(user_field, username);
            if (password_field) setValue(password_field, password);
            return !!(user_field || password_field);
        }
    });
})();
