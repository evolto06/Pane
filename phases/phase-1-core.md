# Phase 1: The core

**Goal:** a usable everyday browser with a column of tabs, one field, pins, session restore and the keyboard shortcuts. It has no blocker, spaces or extensions yet.

**Depends on:** nothing. Read `../CLAUDE.md` and `../SPEC.md` §2–§4 first.

**Upstream files to read:** `Browser.swift` (destination, select, close), `Tab.swift`, `Address.swift`, `Engine.swift`, `Omnibox.swift`, `Session.swift`, `Pins.swift`, `Shortcuts.swift`, `Side.swift`, `TabBar.swift`, `Design.swift`.

Each item lists its acceptance criteria (AC). **[auto]** means a test in `tests/` covers it. **[manual]** means you check it by hand and record the result in `docs/phase-1-check.md`.

---

## 1.1 Project skeleton

Create a WinUI 3 unpackaged app (`src/SearchWin`), an xUnit test project (`tests/SearchWin.Tests`) and a solution file. Add a GitHub Actions workflow that builds and tests on `windows-latest`.

- [ ] **[auto]** `dotnet build` and `dotnet test` pass on a clean clone, and CI is green.
- [ ] **[manual]** `dotnet run` opens an empty window with no errors in the debug output.
- [ ] `Design/Palette.cs` defines every token from SPEC §4 as a light and dark pair, and no other file contains a color literal (a CI grep for `#[0-9a-fA-F]{6}` / `Color.FromArgb` outside `Design/` finds none).

## 1.2 Window

The app has one main window with a Mica backdrop and a custom title bar (`ExtendsContentIntoTitleBar`) that keeps the standard Windows caption buttons.

- [ ] **[manual]** The window can be dragged from any empty area of the title bar or column and double-click maximizes it. Snap Layouts appear when you hover over the maximize button.
- [ ] **[manual]** After you quit and relaunch, the window comes back at the same size, position and maximized state. If that monitor is gone, it opens on the primary monitor.
- [ ] **[auto]** A second launch with a URL argument passes the URL to the running instance (opening it in a new tab) and exits, so there's never a second process.
- [ ] **[manual]** Light, dark and system appearance all render with SPEC §4 colors, and switching Windows' theme while it's running updates the chrome without a restart.

## 1.3 Tab model and column

The `Tab` model holds `Id`, `Url`, `Title`, `Favicon`, `IsPinned`, `Name?`, `Home?` and `Touched`. The column lists tabs (favicon + title), with "New tab" at the bottom. `Ctrl+Shift+S` switches between the side column and a top strip.

- [ ] **[manual]** Click selects a tab, middle-click closes it and drag reorders it. The selected tab uses `wash` and the hovered tab uses `hover`.
- [ ] **[manual]** A long title is cut off with an ellipsis, and the favicon appears once the page loads. Before that, the tab shows the first letter of its host.
- [ ] **[auto]** Closing the selected tab selects its neighbor below, or above if it was the last one, which matches upstream's `Browser.close`.
- [ ] **[manual]** `Ctrl+Shift+S` switches between the side column and the top strip, and the choice survives a relaunch.
- [ ] **[manual]** You can resize the column by dragging (180–400 px), and the width survives a relaunch.
- [ ] **[manual]** With tabs down the side, the page is a card with rounded corners (8 px) on the `frame` color.

## 1.4 Lazy tabs

A tab creates its WebView2 only when it's selected for the first time.

- [ ] **[auto]** Restoring a session of 30 tabs creates exactly **1** WebView2 controller (the selected tab). You can check this by counting `TabHost` instances or by exposing a debug counter.
- [ ] **[auto]** Selecting a never-loaded tab creates its WebView2 and loads its saved URL.
- [ ] **[manual]** A restored tab that hasn't loaded yet still shows its saved title and cached favicon in the column.

## 1.5 Address parsing (`Address.cs`, `Engine.cs`)

Port `Address.url(from:)`, `looksLikeHost`, `privateRange`, `reachable` and `Engine.url(for:template:)` exactly. The rules:

- Input with spaces is a search. `scheme://` is taken literally only for http, https, file, about and data, and any other scheme is a search. An `@` before the path means it's an email, so it's a search.
- It's a host if it's `localhost`, four numeric octets, or dotted labels made of letters, digits and `-` (no leading or trailing `-`) whose last label is at least 2 letters. Anything else is a search.
- `localhost`, `*.localhost`, `*.local`, 127.0.0.1, 0.0.0.0 and the private ranges 10/8, 192.168/16 and 172.16–31 get `http://`. Everything else gets `https://`. `0.0.0.0` is opened as `localhost`.
- The engines are Google, DuckDuckGo, Bing, Ecosia, Startpage, Kagi, Brave and Qwant (`%s` templates in `Engine.swift`), plus a custom template.

- [ ] **[auto]** A table test ports every case in upstream's `Tests/SearchTests/AddressTests.swift` and `KeywordAddressTests.swift`, and they all pass.
- [ ] **[auto]** These cases at minimum:

| Typed | Result |
|---|---|
| `example.com` | `https://example.com` |
| `localhost:3000` | `http://localhost:3000` |
| `192.168.1.10` | `http://192.168.1.10` |
| `10.io` | `https://10.io` |
| `printer.local` | `http://printer.local` |
| `0.0.0.0:8080/x` | `http://localhost:8080/x` |
| `hello world` | search |
| `todo` | search |
| `v1.2.3` | search |
| `me@example.com` | search |
| `ftp://x.org` | search (scheme not allowed) |
| `about:blank` | `about:blank` |

- [ ] **[auto]** Each of the 8 engines plus a custom template builds the right URL, with the query percent-encoded.

## 1.6 The field (Omnibox)

`Ctrl+L` raises the field **over** the page, and a new blank tab shows it on its own. Return navigates, Esc dismisses it and gives focus back to the page.

- [ ] **[manual]** The field draws over the page (no airspace gap), centered in the card, and the page under it doesn't move.
- [ ] **[manual]** When the field is opened on a page, it shows the current address selected, so typing replaces it.
- [ ] **[auto]** Suggestions come from history (fuzzy on host + title) and open tabs, the top 6 are shown, and ↑/↓/Return pick one.
- [ ] **[auto]** No network request is made while typing. Assert this with a mock `HttpMessageHandler` and with no WebView2 navigation before Return.
- [ ] **[manual]** `Ctrl+Shift+V` (paste and go) navigates straight to the clipboard's text.

## 1.7 Navigation

- [ ] **[manual]** Back and forward work with `Ctrl+[` / `Ctrl+]`, `Alt+←` / `Alt+→` and mouse buttons 4 and 5.
- [ ] **[manual]** `Ctrl+R` reloads, `Ctrl+Shift+R` reloads while bypassing the cache, and Esc during a load stops it.
- [ ] **[manual]** A 2 px loading line shows progress during a load and disappears when the load finishes.
- [ ] **[manual]** A failed load (no network, bad host) shows an internal error page with the failed address and a Try again button.
- [ ] **[auto]** A page that calls `window.open` from a user click opens a new tab after the current one.

## 1.8 Pins

Pin and unpin a tab from its context menu. Pins sit as squares above the tabs (favicon, or the first letter), and each pin keeps the `home` URL it was pinned at.

- [ ] **[manual]** Pin and unpin work from the context menu, and pins can be reordered by drag.
- [ ] **[manual]** Double-clicking a pin that has navigated away goes back to its `home`.
- [ ] **[auto]** `Ctrl+W` on a pin never removes it. It returns the pin to its home and deselects it, which matches upstream behavior.
- [ ] **[auto]** `pins.json` round-trips with SPEC §3's `PinDef` shape, and unknown fields from a newer version are kept rather than dropped.

## 1.9 Session

- [ ] **[auto]** Every change to the tabs or the selection writes `session.json` within 1 s (debounced) and atomically, so a crash in the middle of a write never leaves a corrupt file.
- [ ] **[auto]** A round-trip test writes a session with pins, named tabs and a selection, reads it back and gets the same result.
- [ ] **[auto]** A corrupt `session.json` is moved aside as `session.unreadable-<stamp>.json` and the app starts with one blank tab instead of crashing (as `Store.swift` does).
- [ ] **[manual]** Kill the process from Task Manager and relaunch: every tab and the selection come back.
- [ ] **[auto]** `Ctrl+Shift+T` reopens closed tabs in reverse order, keeping a stack of 20 per window.

## 1.10 Shortcuts

Use one command table (`Commands.cs`) with each command's id, title and default key, the same ids as upstream's `Shortcuts.swift`.

Default keys (Ctrl in place of upstream's ⌘): `Ctrl+T` new tab · `Ctrl+W` close · `Ctrl+Shift+T` reopen · `Ctrl+L` field · `Ctrl+K` switch tab · `Ctrl+1–9` jump · `Ctrl+Shift+[`/`]` and `Ctrl+Tab`/`Ctrl+Shift+Tab` previous and next tab · `Ctrl+S` fold the column · `Ctrl+Shift+S` side column or top strip · `Ctrl+D` duplicate · `Ctrl+F` find · `Ctrl+Shift+C` copy address · `Ctrl+Shift+V` paste and go · `Ctrl+P` print · `Ctrl+,` settings · `Ctrl+R` / `Ctrl+Shift+R` reload · `Ctrl+[`/`]` back and forward · `Esc` closes whatever is open.

- [ ] **[auto]** Every key above is registered, and no two commands share a key.
- [ ] **[manual]** Each shortcut works while focus is inside a web page as well as in the chrome. Use `CoreWebView2.AcceleratorKeyPressed` for keys the page would otherwise swallow.
- [ ] **[manual]** `Ctrl+K` opens a fuzzy list of open tabs, and Return switches to the chosen one.
- [ ] **[manual]** `Ctrl+1`–`Ctrl+8` jump to tabs 1–8, and `Ctrl+9` jumps to the last tab.
- [ ] **[manual]** `Ctrl+S` folds the column away, and moving the pointer to the left edge slides it back over the page.

## 1.11 Find on page

- [ ] **[manual]** `Ctrl+F` opens a small find bar with a "3 of 17" count. Return and Shift+Return move between matches, and Esc closes the bar and clears the highlights.

## 1.12 Default browser

- [ ] **[manual]** The app registers itself as a browser (registry `Clients\StartMenuInternet` + `http`/`https`/`.htm`/`.html` associations under HKCU). The settings link opens Windows' Default apps page for it.
- [ ] **[manual]** When it's the default, a link clicked in another app opens in a new tab of the running window.

---

## Phase 1 exit criteria

- [ ] Every AC above is checked, and `docs/phase-1-check.md` records each manual result with the date.
- [ ] CI is green.
- [ ] **Performance:** cold launch to an interactive field is under 500 ms, and a new tab is under 50 ms. Measure on the dev machine and record the numbers in `docs/phase-1-check.md`.
- [ ] **Idle:** with one tab on `about:blank` for 5 minutes, the app makes no network requests (Fiddler or `netstat` check).
- [ ] A short `README.md` explains how to build, run and test.
