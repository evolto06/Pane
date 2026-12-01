// Injected at document creation while Passwords is on (SearchWin). It watches sign-in fields and tells the host
// three things, and nothing else: a username or password field took focus (with where it is, so the host can
// offer saved accounts beneath it), a sign-in form was submitted (so the host can ask to save once the sign-in
// is known to have worked), and the sign-in either finished (the form went away, a navigation or an SPA route),
// stalled (the form is still there, so it failed), or was withdrawn (it came back after success was reported).
// It runs only in the top frame: a frame of another site never gets offers, and never reports a password.
// __NONCE__ is replaced by the host before injection.
(function () {
    "use strict";
    if (window !== window.top) return;
    var webview = window.chrome && window.chrome.webview;
    if (!webview) return;
    var nonce = "__NONCE__";

    // A submit has been reported for this document. The page-load report then stays quiet and the
    // watcher below decides whether the sign-in worked.
    var submitted = false;
    var watching = null;
    // Password fields the person has focused. A "show password" button may turn the field into text;
    // the field is still the sign-in password.
    var passwordSeen = new WeakSet();
    var seenFields = [];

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
        if (!el || el.tagName !== "INPUT") return false;
        if ((el.type || "").toLowerCase() === "password") return true;
        var auto = (el.getAttribute("autocomplete") || "").toLowerCase().trim();
        return auto === "current-password" || passwordSeen.has(el);
    }

    function textual(el) {
        if (!el || el.tagName !== "INPUT") return false;
        var t = (el.type || "text").toLowerCase();
        return t === "text" || t === "email" || t === "tel" || t === "";
    }

    function passwordFields(container) {
        if (!container || !container.querySelectorAll) return [];
        var list = Array.prototype.slice.call(container.querySelectorAll('input[type="password"], input[autocomplete]'));
        for (var s = 0; s < seenFields.length; s++) {
            var seen = seenFields[s];
            if (container.contains(seen) && list.indexOf(seen) < 0) list.push(seen);
        }
        var found = [];
        for (var i = 0; i < list.length; i++) if (isPassword(list[i]) && visible(list[i])) found.push(list[i]);
        return found;
    }

    function formOf(el) {
        if (!el) return null;
        if (el.form) return el.form;
        return el.closest ? el.closest("form") : null;
    }

    // Whether a container has a visible text field before the password: that makes it a sign-in box
    // rather than just the password half of a two-step box.
    function textBefore(container, password) {
        var all = Array.prototype.slice.call(container.querySelectorAll("input"));
        for (var i = 0; i < all.length; i++) {
            if (all[i] === password) break;
            if (textual(all[i]) && visible(all[i])) return true;
        }
        return false;
    }

    // The nearest box around a password field. Prefer one that also holds a username field; a
    // framework login that uses no <form> element still gets its own box this way.
    function passwordContainer(password) {
        var form = formOf(password);
        if (form) return form;
        var node = password.parentElement;
        var first = null;
        while (node && node !== document.documentElement) {
            if (passwordFields(node).length > 0) {
                if (!first) first = node;
                if (textBefore(node, password)) return node;
            }
            node = node.parentElement;
        }
        return first || document;
    }

    // The password field that belongs with a username field or a button: the sign-in password,
    // never one of two fields in a sign-up or change-password form.
    function passwordNear(el) {
        var form = formOf(el);
        if (form) return signInPassword(form);
        var node = el ? el.parentElement : null;
        while (node && node !== document.documentElement) {
            var password = signInPassword(node);
            if (password) return password;
            node = node.parentElement;
        }
        return null;
    }

    // A sign-in box has exactly one visible password field and is not a "new password" or
    // change-password form. Sign-up and reset forms usually have two, so they are left alone.
    function signInPassword(container) {
        var fields = passwordFields(container);
        if (fields.length !== 1) return null;
        var password = fields[0];
        var auto = (password.getAttribute("autocomplete") || "").toLowerCase().trim();
        if (auto === "new-password") return null;
        return password;
    }

    // The username field that belongs with a password field: the last visible text field before it.
    function usernameFor(password) {
        var container = passwordContainer(password);
        var all = Array.prototype.slice.call(container.querySelectorAll("input"));
        var found = null;
        for (var i = 0; i < all.length; i++) {
            if (all[i] === password) break;
            if (textual(all[i]) && visible(all[i])) found = all[i];
        }
        return found;
    }

    function hasPasswordField() {
        return passwordFields(document).length > 0;
    }

    function buttonText(button) {
        var text = button.innerText || button.value || button.getAttribute("aria-label") || button.getAttribute("title") || "";
        return text.toLowerCase().replace(/\s+/g, " ").trim();
    }

    function utilityButton(button) {
        var text = buttonText(button);
        var togglesPassword = /(show|hide|reveal|display|toggle)/.test(text) && /(password|pass|pin)/.test(text);
        // "Continue with Google" is not this form's sign-in button.
        var sso = /(google|apple|microsoft|facebook|github|gitlab|twitter|linkedin|okta|saml|sso|passkey|organization|company)/.test(text) &&
            /(sign\s*in|log\s*in|login|continue)/.test(text);
        return togglesPassword || sso || /(forgot|reset|clear)\s+(password|pass)/.test(text);
    }

    // A button that sends the sign-in. A plain button inside a form may be a "show password"
    // control, so only a submit button or a sign-in phrase counts.
    function signInButton(button) {
        if (!button) return false;
        var tag = (button.tagName || "").toUpperCase();
        var role = (button.getAttribute && button.getAttribute("role") || "").toLowerCase();
        if (tag !== "BUTTON" && tag !== "INPUT" && role !== "button") return false;
        // A role="button" wrapper around the whole form is not the button that sends it.
        if (tag !== "BUTTON" && tag !== "INPUT" && button.querySelector && button.querySelector("input")) return false;
        if (utilityButton(button)) return false;

        var type = (button.type || "").toLowerCase();
        if (tag === "INPUT" && type !== "submit" && type !== "image" && type !== "button") return false;

        var signIn = /(sign\s*in|log\s*in|login|signin|continue|next|submit|enter|proceed)/;
        if (button.form) {
            if (type === "submit" || type === "image") return true;
            return signIn.test(buttonText(button));
        }
        return signIn.test(buttonText(button));
    }

    function containerAround(el) {
        var node = el ? el.parentElement : null;
        while (node && node !== document.documentElement) {
            if (passwordFields(node).length > 0) return node;
            node = node.parentElement;
        }
        return document;
    }

    // After a submit, a successful sign-in removes or hides the form (a navigation, an SPA route, or a
    // replaced panel). A failed one brings it back. A form that is only hidden may be a spinner in front
    // of a failed sign-in, so it has to stay hidden longer than one that was removed. After reporting
    // success, keep watching for a while and withdraw the question if a password field comes back.
    function watchSignIn(container, password, attempt) {
        stopWatching();
        var started = Date.now();
        var quietSince = 0;
        var reported = false;
        var stopped = false;
        var scheduled = false;
        var observer = null;
        var timer = 0;

        function originalDetached() {
            return !container.isConnected;
        }

        function originalGone() {
            return originalDetached() || !visible(password);
        }

        function stop() {
            stopped = true;
            if (observer) observer.disconnect();
            if (timer) clearInterval(timer);
        }

        function withdrawIfBack() {
            // Success meant no visible password field; one now means the sign-in came back.
            if (!hasPasswordField() && !visible(password)) return false;
            stop();
            watching = null;
            post({ op: "withdraw", attempt: attempt });
            return true;
        }

        function check() {
            if (stopped) return;
            var now = Date.now();

            if (reported) {
                if (withdrawIfBack()) return;
                // Long enough after a submit to catch a slow spinner that ends in the form again.
                if (now - started >= 20000) {
                    stop();
                    watching = null;
                }
                return;
            }

            if (originalGone() && !hasPasswordField()) {
                if (!quietSince) quietSince = now;
                var quietNeeded = originalDetached() ? 1800 : 5000;
                if (now - quietSince >= quietNeeded && now - started >= 1200) {
                    reported = true;
                    post({ op: "loaded", hasPasswordForm: false, attempt: attempt });
                    return;
                }
            } else {
                quietSince = 0;
            }

            if (now - started >= 12000) {
                stop();
                watching = null;
                post({ op: "stalled", attempt: attempt });
            }
        }

        // A page can change hundreds of nodes while a login runs; one check per quiet moment is enough.
        function schedule() {
            if (scheduled || stopped) return;
            scheduled = true;
            setTimeout(function () {
                scheduled = false;
                check();
            }, 250);
        }

        observer = new MutationObserver(schedule);
        observer.observe(document.documentElement, {
            childList: true,
            subtree: true,
            attributes: true,
            attributeFilter: ["type", "style", "class", "hidden"]
        });
        timer = setInterval(check, 500);
        watching = { stop: stop };
        check();
    }

    function stopWatching() {
        if (!watching) return;
        watching.stop();
        watching = null;
    }

    // The document is going away; a full navigation reports through its own page load.
    window.addEventListener("pagehide", stopWatching, { once: true });

    function newAttempt() {
        return "a" + Date.now().toString(36) + "-" + Math.random().toString(36).slice(2, 10);
    }

    function report(container) {
        var password = signInPassword(container);
        if (!password || !password.value) return;

        var user = usernameFor(password);
        var attempt = newAttempt();
        submitted = true;
        post({ op: "submit", username: user ? user.value : "", password: password.value, attempt: attempt });
        watchSignIn(container, password, attempt);
    }

    document.addEventListener("focusin", function (e) {
        var el = e.target;
        var kind = null;
        if (isPassword(el)) {
            passwordSeen.add(el);
            if (seenFields.indexOf(el) < 0) seenFields.push(el);
            kind = "password";
        } else if (textual(el) && passwordNear(el)) kind = "username";
        if (!kind || !visible(el)) return;
        var r = el.getBoundingClientRect();
        post({ op: "focus", field: kind, x: r.left, y: r.bottom, w: r.width, h: r.height });
    }, true);

    document.addEventListener("submit", function (e) {
        var form = e.target;
        if (form && form.tagName === "FORM") report(form);
    }, true);

    // Sign-in forms that never submit (a script sends them): a click on a button, or Enter in the field.
    document.addEventListener("click", function (e) {
        var target = e.target;
        if (!target || !target.closest) return;
        var button = target.closest("button, input[type=submit], input[type=image], input[type=button], [role=button]");
        if (!button || !signInButton(button)) return;
        report(formOf(button) || containerAround(button));
    }, true);

    document.addEventListener("keydown", function (e) {
        if (e.key === "Enter" && isPassword(e.target)) {
            report(formOf(e.target) || passwordContainer(e.target));
        }
    }, true);

    // Some frameworks call form.submit() directly, which fires no submit event, so this wrapper
    // catches those logins. It runs in the page's own world, so a page can see that submit was
    // replaced (its toString no longer reads [native code]) and can put the original back. That is
    // a small fingerprinting signal; it sends nothing to the page and only reads sign-in forms.
    try {
        var nativeSubmit = HTMLFormElement.prototype.submit;
        HTMLFormElement.prototype.submit = function () {
            try { report(this); } catch (_) { }
            return nativeSubmit.apply(this, arguments);
        };
    } catch (_) { }

    function loaded() {
        // A submit in this document is decided by the watcher, not by the page having loaded.
        if (submitted) return;
        // A moment for pages that draw their forms with script.
        setTimeout(function () {
            if (submitted) return;
            post({ op: "loaded", hasPasswordForm: hasPasswordField() });
        }, 1000);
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
            var password_field = isPassword(focus) ? focus : (focus && textual(focus) ? passwordNear(focus) : null);
            if (!password_field) {
                var fields = passwordFields(document);
                if (fields.length > 0) password_field = fields[0];
            }
            var user_field = textual(focus) ? focus : (password_field ? usernameFor(password_field) : null);
            if (user_field && username) setValue(user_field, username);
            if (password_field) setValue(password_field, password);
            return !!(user_field || password_field);
        }
    });
})();
