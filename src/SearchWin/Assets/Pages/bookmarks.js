// search://bookmarks. The host sends the tree; searching, renaming, removing and dragging a bookmark
// or folder to a new place are posted back and the host answers with the new tree. Only this page may
// talk to the host (it checks the sender).
(function () {
    var webview = window.chrome && window.chrome.webview;
    if (!webview) return;
    var content = document.getElementById("content");
    var find = document.getElementById("find");
    var none = document.getElementById("none");
    var timer = null;
    var dragging = null;

    function send(msg) { msg.type = "bookmarks"; msg.query = find.value.trim(); webview.postMessage(msg); }
    function el(tag, cls, text) {
        var n = document.createElement(tag);
        if (cls) n.className = cls;
        if (text !== undefined) n.textContent = text;
        return n;
    }

    // A row can be dragged onto a folder (into it) or onto another row (before or after it).
    function wire(row, node, parentId, index) {
        row.draggable = true;
        row.addEventListener("dragstart", function (e) {
            dragging = node.id;
            e.dataTransfer.effectAllowed = "move";
            e.dataTransfer.setData("text/plain", node.id);
        });
        row.addEventListener("dragend", function () { dragging = null; });
        row.addEventListener("dragover", function (e) {
            if (!dragging || dragging === node.id) return;
            e.preventDefault();
            var box = row.getBoundingClientRect();
            var third = (e.clientY - box.top) / box.height;
            row.classList.remove("dropping", "drag-before", "drag-after");
            if (node.folder && third > 0.25 && third < 0.75) row.classList.add("dropping");
            else row.classList.add(third <= 0.5 ? "drag-before" : "drag-after");
        });
        row.addEventListener("dragleave", function () { row.classList.remove("dropping", "drag-before", "drag-after"); });
        row.addEventListener("drop", function (e) {
            e.preventDefault();
            var into = row.classList.contains("dropping");
            var after = row.classList.contains("drag-after");
            row.classList.remove("dropping", "drag-before", "drag-after");
            if (!dragging || dragging === node.id) return;
            if (into) send({ op: "move", id: dragging, folder: node.id });
            else send({ op: "move", id: dragging, folder: parentId || "", index: index + (after ? 1 : 0) });
        });
    }

    function rowFor(node, parentId, index, draggable) {
        var row = el("div", "row");
        var text = el("div", "text");
        if (node.folder) {
            text.appendChild(el("span", "name", node.title));
        } else {
            var a = el("a", "name", node.label);
            a.href = node.url;
            text.appendChild(a);
            text.appendChild(el("span", "addr", node.url));
        }
        row.appendChild(text);
        var rename = el("button", "quiet remove", "Rename");
        rename.type = "button";
        rename.addEventListener("click", function () {
            var name = window.prompt("Name", node.title);
            if (name !== null) send({ op: "rename", id: node.id, title: name });
        });
        row.appendChild(rename);
        var rm = el("button", "quiet remove", "Remove");
        rm.type = "button";
        rm.setAttribute("aria-label", "Remove " + node.label);
        rm.addEventListener("click", function () { send({ op: "remove", id: node.id }); });
        row.appendChild(rm);
        if (draggable) wire(row, node, parentId, index);
        return row;
    }

    function tree(list, parentId) {
        var box = el("div", "card");
        list.forEach(function (node, i) {
            if (node.folder) {
                var wrap = el("div", "folder");
                wrap.appendChild(rowFor(node, parentId, i, true));
                var kids = el("div", "children");
                kids.appendChild(tree(node.children || [], node.id));
                wrap.appendChild(kids);
                box.appendChild(wrap);
            } else {
                box.appendChild(rowFor(node, parentId, i, true));
            }
        });
        if (!list.length) box.appendChild(el("div", "empty", parentId ? "Empty folder" : ""));
        return box;
    }

    function render(state) {
        content.textContent = "";
        if (!state.enabled) {
            none.textContent = "Bookmarks are off. Turn them on in Settings.";
            none.hidden = false;
            return;
        }
        if (state.query) {
            var card = el("div", "card");
            state.found.forEach(function (n) { card.appendChild(rowFor(n, "", 0, false)); });
            content.appendChild(card);
            none.textContent = "No bookmarks match.";
            none.hidden = state.found.length > 0;
            return;
        }
        none.textContent = "Nothing here yet. Press Ctrl+Shift+B on a page to bookmark it.";
        none.hidden = state.roots.length > 0;
        if (state.roots.length) content.appendChild(tree(state.roots, ""));
    }

    // Dropping on the empty space under the list moves to the end of the top level.
    content.addEventListener("dragover", function (e) { if (dragging) e.preventDefault(); });
    content.addEventListener("drop", function (e) {
        if (dragging && e.target === content) send({ op: "move", id: dragging, folder: "" });
    });

    find.addEventListener("input", function () {
        clearTimeout(timer);
        timer = setTimeout(function () { send({ op: "get" }); }, 120);
    });
    document.getElementById("new-folder").addEventListener("click", function () {
        var name = window.prompt("Folder name", "New folder");
        if (name) send({ op: "addFolder", title: name });
    });
    webview.addEventListener("message", function (e) {
        if (e.data && e.data.roots) render(e.data);
    });
    send({ op: "get" });
})();
