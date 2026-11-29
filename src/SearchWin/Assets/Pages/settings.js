// search://settings. The host sends the catalog and the current values; every change is posted back and
// the host answers with the new state. Only this page may talk to the host (it checks the sender).
(function () {
    var webview = window.chrome && window.chrome.webview;
    if (!webview) return;
    var content = document.getElementById("content");
    var sections = document.getElementById("sections");
    var find = document.getElementById("find");
    var none = document.getElementById("none");
    var state = null;
    var memoryBox = null;
    var lastKey = "";

    function send(msg) { msg.type = "settings"; webview.postMessage(msg); }
    // Buttons that start work in the host: the page asks for the state again a few times while it finishes.
    var polls = 0;
    function act(msg) {
        send(msg);
        polls = 6;
    }
    setInterval(function () { if (polls > 0) { polls--; send({ op: "get" }); } }, 1000);
    function el(tag, cls, text) {
        var n = document.createElement(tag);
        if (cls) n.className = cls;
        if (text !== undefined) n.textContent = text;
        return n;
    }

    function control(item, value) {
        if (item.kind === "toggle") {
            var label = el("label", "switch");
            var box = document.createElement("input");
            box.type = "checkbox";
            box.checked = !!value;
            box.setAttribute("aria-label", item.title);
            box.addEventListener("change", function () { send({ op: "set", id: item.id, value: box.checked }); });
            label.appendChild(box);
            label.appendChild(document.createElement("span"));
            return label;
        }
        if (item.kind === "select") {
            var sel = document.createElement("select");
            sel.setAttribute("aria-label", item.title);
            item.options.forEach(function (o) {
                var opt = document.createElement("option");
                opt.value = o.value;
                opt.textContent = o.title;
                if (o.value === value) opt.selected = true;
                sel.appendChild(opt);
            });
            sel.addEventListener("change", function () { send({ op: "set", id: item.id, value: sel.value }); });
            return sel;
        }
        if (item.kind === "text") {
            var input = document.createElement("input");
            input.type = "text";
            input.value = value || "";
            input.placeholder = item.placeholder || "";
            input.setAttribute("aria-label", item.title);
            input.addEventListener("change", function () { send({ op: "set", id: item.id, value: input.value }); });
            return input;
        }
        if (item.kind === "action") {
            var b = el("button", "", item.button || item.title);
            b.type = "button";
            b.addEventListener("click", function () { act({ op: "action", id: item.id }); });
            return b;
        }
        if (item.kind === "list") {
            // An add form (a text box, a choice when the host gives one, and a button), if the item has one.
            var form = el("div", "add");
            if (!item.button) return form;
            var text = document.createElement("input");
            text.type = "text";
            text.placeholder = item.placeholder || "";
            text.setAttribute("aria-label", item.title);
            form.appendChild(text);
            var choices = (state.choices || {})[item.id];
            var pick = null;
            if (choices && choices.length) {
                pick = document.createElement("select");
                pick.setAttribute("aria-label", "Space");
                choices.forEach(function (c) {
                    var o = document.createElement("option");
                    o.value = c.value;
                    o.textContent = c.title;
                    pick.appendChild(o);
                });
                form.appendChild(pick);
            }
            var add = el("button", "", item.button);
            add.type = "button";
            add.addEventListener("click", function () {
                if (!text.value.trim()) return;
                act({ op: "action", id: item.id + ".add", value: { text: text.value, choice: pick ? pick.value : "" } });
                text.value = "";
            });
            form.appendChild(add);
            return form;
        }
        return document.createTextNode("");
    }

    // The memory readout: the total, a line per kind of process, and a line per tab. It is redrawn in place
    // while the page asks again every couple of seconds, so the rest of the page stays as it is.
    function fillMemory() {
        if (!memoryBox) return;
        memoryBox.textContent = "";
        var m = state.memory;
        if (!m) {
            memoryBox.appendChild(el("div", "empty", "Counting…"));
            return;
        }
        memoryBox.appendChild(el("div", "empty total", m.summary));
        [m.kinds, m.tabs].forEach(function (rows) {
            var ul = el("ul", "sites");
            rows.forEach(function (r) {
                var li = el("li");
                li.dataset.name = memoryBox.dataset.name;
                li.appendChild(el("span", "", r.title));
                li.appendChild(el("span", "amount", r.text));
                ul.appendChild(li);
            });
            memoryBox.appendChild(ul);
        });
    }
    setInterval(function () {
        if (memoryBox && document.visibilityState === "visible") send({ op: "get" });
    }, 2000);

    function render() {
        memoryBox = null;
        content.textContent = "";
        sections.textContent = "";
        state.sections.forEach(function (s) {
            var a = el("a", "", s.title);
            a.href = "#" + s.id;
            sections.appendChild(a);

            var sec = el("section");
            sec.id = s.id;
            sec.appendChild(el("h2", "", s.title));
            var card = el("div", "card");
            state.items.filter(function (i) { return i.section === s.id; }).forEach(function (item) {
                if (item.showWhen && state.values[item.showWhen.id] !== item.showWhen.value) return;
                var row = el("div", "row");
                row.dataset.name = (item.title + " " + (item.keywords || "") + " " + (item.detail || "")).toLowerCase();
                var label = el("div", "label");
                label.appendChild(el("div", "title", item.title));
                var detail = item.id === "tabs.sleep" ? (state.sleepDetail || "") : (item.detail || "");
                if (detail) label.appendChild(el("div", "detail", detail));
                var notice = (state.notices || {})[item.id];
                if (notice) label.appendChild(el("div", "detail", notice));
                row.appendChild(label);
                row.appendChild(control(item, state.values[item.id]));
                card.appendChild(row);
                if (item.kind === "memory") {
                    memoryBox = el("div", "memory");
                    memoryBox.dataset.name = row.dataset.name;
                    card.appendChild(memoryBox);
                    fillMemory();
                }
                if (item.kind === "list") {
                    var rows = (state.lists || {})[item.id] || [];
                    if (rows.length) {
                        var ul = el("ul", "sites");
                        rows.forEach(function (r) {
                            var li = el("li");
                            li.dataset.name = (r.title + " " + (r.detail || "")).toLowerCase();
                            var who = el("div", "label");
                            who.appendChild(el("div", "title", r.title));
                            if (r.detail) who.appendChild(el("div", "detail", r.detail));
                            li.appendChild(who);
                            var buttons = el("div", "buttons");
                            r.actions.forEach(function (a) {
                                var btn = el("button", "", a.label);
                                btn.type = "button";
                                btn.addEventListener("click", function () { act({ op: "action", id: a.id, value: r.id }); });
                                buttons.appendChild(btn);
                            });
                            li.appendChild(buttons);
                            ul.appendChild(li);
                        });
                        card.appendChild(ul);
                    }
                }
            });
            if (s.id === "shield") {
                var list = el("div", "row");
                list.dataset.name = "sites paused blocker off turned off";
                var wrap = el("div", "label");
                wrap.appendChild(el("div", "title", "Sites with the blocker off"));
                if (!state.paused.length) wrap.appendChild(el("div", "detail", "None. Turn it off for one site from the site menu."));
                list.appendChild(wrap);
                card.appendChild(list);
                if (state.paused.length) {
                    var ul = el("ul", "sites");
                    state.paused.forEach(function (host) {
                        var li = el("li");
                        li.dataset.name = host;
                        li.appendChild(el("span", "", host));
                        var back = el("button", "", "Turn on");
                        back.type = "button";
                        back.addEventListener("click", function () { send({ op: "action", id: "shield.unpause", value: host }); });
                        li.appendChild(back);
                        ul.appendChild(li);
                    });
                    card.appendChild(ul);
                }
            }
            sec.appendChild(card);
            content.appendChild(sec);
        });
        filter();
    }

    // The search box filters settings by name.
    function filter() {
        var q = find.value.trim().toLowerCase();
        var any = false;
        Array.prototype.forEach.call(content.querySelectorAll("section"), function (sec) {
            var shown = 0;
            Array.prototype.forEach.call(sec.querySelectorAll(".row, .sites li"), function (row) {
                var hit = !q || (row.dataset.name || "").indexOf(q) >= 0 || sec.querySelector("h2").textContent.toLowerCase().indexOf(q) >= 0;
                row.hidden = !hit;
                if (hit) shown++;
            });
            sec.hidden = shown === 0;
            if (shown) any = true;
        });
        none.hidden = any;
    }

    find.addEventListener("input", filter);
    webview.addEventListener("message", function (e) {
        if (!(e.data && e.data.items)) return;
        var rest = Object.assign({}, e.data);
        delete rest.memory;
        var key = JSON.stringify(rest);
        state = e.data;
        if (memoryBox && key === lastKey) { fillMemory(); filter(); }
        else render();
        lastKey = key;
    });
    send({ op: "get" });
})();
