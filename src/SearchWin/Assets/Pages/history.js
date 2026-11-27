// search://history. The host sends the places, grouped by day; searching, deleting one place and
// deleting all of history are posted back and the host answers with the new list. Only this page may
// talk to the host (it checks the sender).
(function () {
    var webview = window.chrome && window.chrome.webview;
    if (!webview) return;
    var content = document.getElementById("content");
    var find = document.getElementById("find");
    var none = document.getElementById("none");
    var clear = document.getElementById("clear");
    var sure = document.getElementById("sure");
    var timer = null;

    function send(msg) { msg.type = "history"; msg.query = find.value.trim(); webview.postMessage(msg); }
    function el(tag, cls, text) {
        var n = document.createElement(tag);
        if (cls) n.className = cls;
        if (text !== undefined) n.textContent = text;
        return n;
    }

    function clock(iso) {
        var d = new Date(iso);
        return d.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
    }

    function render(state) {
        content.textContent = "";
        if (!state.enabled) {
            none.textContent = "History is off. Turn it on in Settings.";
            none.hidden = false;
            clear.hidden = true;
            return;
        }
        clear.hidden = sure.hidden === false;
        none.textContent = state.query ? "No places match." : "Nothing to show.";
        none.hidden = state.days.length > 0;
        state.days.forEach(function (day) {
            content.appendChild(el("h2", "", day.label));
            var card = el("div", "card");
            day.visits.forEach(function (v) {
                var row = el("div", "row");
                row.appendChild(el("span", "time", clock(v.time)));
                var text = el("div", "text");
                var a = el("a", "name", v.title || v.url);
                a.href = v.url;
                text.appendChild(a);
                text.appendChild(el("span", "addr", v.url));
                row.appendChild(text);
                var rm = el("button", "quiet remove", "Remove");
                rm.type = "button";
                rm.setAttribute("aria-label", "Remove " + (v.title || v.url) + " from history");
                rm.addEventListener("click", function () { send({ op: "remove", key: v.key }); });
                row.appendChild(rm);
                card.appendChild(row);
            });
            content.appendChild(card);
        });
    }

    find.addEventListener("input", function () {
        clearTimeout(timer);
        timer = setTimeout(function () { send({ op: "get" }); }, 120);
    });
    clear.addEventListener("click", function () { clear.hidden = true; sure.hidden = false; });
    document.getElementById("sure-no").addEventListener("click", function () { sure.hidden = true; clear.hidden = false; });
    document.getElementById("sure-yes").addEventListener("click", function () {
        sure.hidden = true;
        clear.hidden = false;
        send({ op: "clear" });
    });
    webview.addEventListener("message", function (e) {
        if (e.data && e.data.days) render(e.data);
    });
    send({ op: "get" });
})();
