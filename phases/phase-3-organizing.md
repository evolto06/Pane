# Phase 3: Organizing

**Goal:** add the features for people who keep many tabs: spaces, tab groups and pin folders, Split View, bookmarks, history, downloads, peek and private tabs. Everything in this phase is **off by default** and turned on in Settings, as upstream ships it.

**Depends on:** Phase 2 exit criteria met.

**Upstream files to read:** `Spaces.swift`, `SpaceSwipe.swift`, `Profiles.swift`, `TabGroups.swift`, `TabGroup.swift`, `PinFolders.swift`, `Split.swift`, `SplitView.swift`, `SplitControls.swift`, `Bookmarks.swift`, `BookmarksBar.swift`, `History.swift`, `Recall.swift`, `Fetching.swift`, `DownloadsFloat.swift`, `Peek.swift`, `Privacy.swift`.

AC tags work as in Phase 1. Record manual results in `docs/phase-3-check.md`.

---

## 3.1 Spaces

- [ ] **[auto]** `spaces.json` round-trips with SPEC §3's `Space` shape. The first space always exists with id `…0001` and the name "Personal".
- [ ] **[auto]** Each space has its own session file (`session-<id>.json`) and its own pins, and switching spaces swaps the column's tabs.
- [ ] **[manual]** Switching with `Ctrl+Alt+1–9`, by clicking a space's icon at the bottom of the column, or with a two-finger horizontal swipe on a precision touchpad takes under 100 ms with 50 tabs in each space.
- [ ] **[manual]** A space's color washes the column and frame faintly (SPEC §4) and never the page.
- [ ] **[auto]** A new space either shares sign-ins with Personal or gets its own `CoreWebView2Profile`, chosen when it's created. Cookies set in a separate space aren't visible in Personal (tested with a local cookie test page).
- [ ] **[manual]** Deleting a space asks first, closes its tabs and removes its files.

## 3.2 Tab groups and pin folders

- [ ] **[manual]** You can create a group from selected tabs, rename it, give it a color, collapse and expand it, and ungroup it.
- [ ] **[manual]** Pins can go in folders, which can be collapsed. Dragging a pin in or out of a folder works.
- [ ] **[auto]** Groups survive a relaunch through `session.json.groups` and folders through `PinDef.folder`.

## 3.3 Split View

- [ ] **[manual]** `Ctrl+Alt+N` splits the current tab with the next one. Dragging a tab onto the left, right, top or bottom edge of the page splits it there.
- [ ] **[manual]** The view holds up to 4 panes with draggable dividers, and the focused pane is outlined. Page commands (reload, find, reading mode) act on the focused pane.
- [ ] **[manual]** `Ctrl+Alt+←` / `Ctrl+Alt+→` move focus between panes.
- [ ] **[auto]** A split is saved in `session.json.splits` with its axis, sizes and focused pane, and comes back after a relaunch.
- [ ] **[manual]** `Ctrl+W` closes the focused pane and gives its space to the remaining pane. "Separate split tabs" keeps both tabs as normal tabs.

## 3.4 Bookmarks

- [ ] **[manual]** `Ctrl+Shift+B` bookmarks the current page and shows a small confirmation where you can pick a folder or remove the bookmark.
- [ ] **[manual]** The bookmarks panel can be searched, and folders can be rearranged by drag. The bookmarks bar is optional and off by default.
- [ ] **[auto]** `bookmarks.json` round-trips with the tree shape in SPEC §3.
- [ ] **[auto]** Bookmarks appear in the field's suggestions.

## 3.5 History

- [ ] **[auto]** Each navigation records or updates a `Visit` (`url`, `key`, `title`, `count`, `last`). Private tabs record nothing.
- [ ] **[manual]** `Ctrl+Y` opens History as an internal page, grouped by day, searchable, with deletion of single entries or all history.
- [ ] **[auto]** Loading 50,000 visits takes under 300 ms and doesn't block the UI thread.

## 3.6 Downloads

- [ ] **[manual]** `DownloadStarting` saves files to the Downloads folder (or the space's own folder), with no Edge download UI.
- [ ] **[manual]** `Ctrl+Shift+J` lists downloads with progress, pause, resume, cancel, "Show in folder" and drag-out of a finished file.
- [ ] **[manual]** A download that stops receiving data shows "Stalled".

## 3.7 Peek

- [ ] **[manual]** Shift-clicking a link opens it in a panel over the current page, which stays as it was underneath.
- [ ] **[manual]** Esc, a click outside the panel or the × closes the peek. "Keep" turns it into a real tab right after the current one, without reloading it.

## 3.8 Private tabs

- [ ] **[manual]** `Ctrl+Shift+N` opens a private tab using an InPrivate profile, marked in the column.
- [ ] **[auto]** A private tab never appears in `session.json`, history or `Ctrl+Shift+T`. Closing the last private tab wipes its cookies.

---

## Phase 3 exit criteria

- [ ] Every AC above is checked, and `docs/phase-3-check.md` is filled in.
- [ ] Every feature in this phase is off by default, and the app with all of them off looks and behaves exactly like Phase 2.
- [ ] Earlier phases' tests still pass, and performance hasn't regressed by more than 10%.
