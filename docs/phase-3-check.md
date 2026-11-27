# Phase 3 Check (`phases/phase-3-organizing.md`)

Date: 2026-11-28

Nothing below has been checked by hand. The app could not be launched while this was written (the
startup crash in `App.InitializeComponent` is open), so every row stays "pending manual check" until
someone runs the app and records the result (date, and numbers where asked).

Every Phase 3 feature is off until it is turned on in Settings (Tabs: Spaces, Tab groups, Folders in
pinned tabs, Split View, Peek, Private tabs. General: Bookmarks, Bookmarks bar, History page, Downloads
list). Turn on the one being checked first.

## Manual Acceptance Criteria

| Item | Description | Status | Notes |
|---|---|---|---|
| 3.1 | Switching with `Ctrl+Alt+1`–`9`, by clicking a space's icon at the bottom of the column, or with a two-finger horizontal swipe on a precision touchpad takes under 100 ms with 50 tabs in each space | pending manual check | Record the time for each of the three ways. The swipe is read from horizontal wheel events over the chrome (column, title bar), not over a page, because a page's WebView2 does not pass them on |
| 3.1 | A space's color washes the column and frame faintly (SPEC §4) and never the page | pending manual check | Check all six colors in light and dark |
| 3.1 | Deleting a space asks first, closes its tabs and removes its files | pending manual check | Look in `%LOCALAPPDATA%\SearchWin\` for `session-<id>.json` and the entry in `pins.json` afterward |
| 3.1 | (Extra, for the auto item on separate profiles) With a test page that sets a cookie, a space made without "Share sign-ins with Personal" does not see the cookie set in Personal, and one made with it does | pending manual check | The unit test checks which profile name each tab's page is given, not a live cookie jar |
| 3.1 | (Extra) Deleting a space with its own profile removes that profile's data on disk | pending manual check | Done through a hidden WebView2 calling `Profile.Delete()` |
| 3.2 | You can create a group from selected tabs (Ctrl+click picks tabs, then "New group from N selected tabs" in the tab menu), rename it, give it a color, collapse and expand it, and ungroup it | pending manual check | |
| 3.2 | Pins can go in folders, which can be collapsed. Dragging a pin in or out of a folder works | pending manual check | Drop a pin on a folder's header to put it in, on the loose pins to take it out; the menu has "Move to folder" too |
| 3.3 | `Ctrl+Alt+N` splits the current tab with the next one. Dragging a tab onto the left, right, top or bottom edge of the page splits it there | pending manual check | While a tab is dragged a transparent cover goes over the page to catch the drop, and a tinted half shows where it would go |
| 3.3 | The view holds up to 4 panes with draggable dividers, and the focused pane is outlined. Page commands (reload, find, reading mode) act on the focused pane | pending manual check | A click inside a pane's page focuses it |
| 3.3 | `Ctrl+Alt+←` / `Ctrl+Alt+→` move focus between panes | pending manual check | |
| 3.3 | `Ctrl+W` closes the focused pane and gives its space to the remaining pane. "Separate split tabs" keeps both tabs as normal tabs | pending manual check | |
| 3.4 | `Ctrl+Shift+B` bookmarks the current page and shows a small confirmation where you can pick a folder or remove the bookmark | pending manual check | |
| 3.4 | The bookmarks panel (`search://bookmarks`, "Show Bookmarks…") can be searched, and folders can be rearranged by drag. The bookmarks bar is optional and off by default | pending manual check | Drop on a folder's middle to go inside it, on a row's top or bottom half to go before or after it |
| 3.5 | `Ctrl+Y` opens History as an internal page, grouped by day, searchable, with deletion of single entries or all history | pending manual check | |
| 3.5 | (Extra, for the auto item "doesn't block the UI thread") With a large `history.json` the window opens and takes input while history is still loading | pending manual check | The unit test checks the file is read on another thread and in under 300 ms |
| 3.6 | `DownloadStarting` saves files to the Downloads folder (or the space's own), with no Edge download UI | pending manual check | Needs the Downloads list setting on; with it off WebView2 handles downloads as it did in Phase 2 |
| 3.6 | `Ctrl+Shift+J` lists downloads with progress, pause, resume, cancel, "Show in folder" and drag-out of a finished file | pending manual check | |
| 3.6 | A download that stops receiving data shows "Stalled" | pending manual check | Stalled means no data for 10 seconds; the unit test uses a fake clock |
| 3.7 | Shift-clicking a link opens it in a panel over the current page, which stays as it was underneath | pending manual check | |
| 3.7 | Esc, a click outside the panel or the × closes the peek. "Keep" turns it into a real tab right after the current one, without reloading it | pending manual check | |
| 3.8 | `Ctrl+Shift+N` opens a private tab using an InPrivate profile, marked in the column | pending manual check | A small lock marks it. Check that a cookie set in it is gone after the last private tab closes |
| Exit | With every Phase 3 feature off, the app looks and behaves exactly like Phase 2 | pending manual check | Look at the column and frame in light and dark: the column's own background is now transparent over a full-window layer that is empty while spaces are off |
| Exit | Phase 1 performance numbers have not regressed by more than 10% | pending manual check | Needs the Phase 1 measurements taken on the same machine. Launch now also starts a background read of `history.json` |

## Automated Results

Run locally on 2026-11-28 (Windows 11, .NET SDK 10, tests rolled forward onto the .NET 10 runtime):
`dotnet build src/SearchWin -c Debug -p:Platform=x64` and `-p:Platform=arm64` clean (0 warnings, 0 errors),
`dotnet test tests/SearchWin.Tests` 156 passed, 0 failed (108 from Phases 1 and 2, 48 new for Phase 3).
The GUI was not launched, so nothing above is claimed as passing.

`[auto]` items and the tests that cover them (all in `tests/SearchWin.Tests/Phase3OrganizingTests.cs`):

| Item | Tests |
|---|---|
| 3.1 `spaces.json` round trip, Personal first | `P3_01_SpacesJsonRoundTripsAndPersonalAlwaysExistsFirst` |
| 3.1 own session file and pins, switching swaps the column | `P3_01_EachSpaceHasItsOwnSessionFileAndPinsAndSwitchingSwapsTheColumn` |
| 3.1 shared or own profile | `P3_01_ASpaceSharesPersonalSignInsOrGetsAProfileOfItsOwn` (partly: see the extra manual row) |
| 3.2 groups through `session.json.groups`, folders through `PinDef.folder` | `P3_02_GroupsSurviveARelaunchThroughSessionJsonGroups`, `P3_02_PinFoldersSurviveARelaunchThroughPinDefFolder` |
| 3.3 split in `session.json.splits` | `P3_03_ASplitIsSavedWithItsAxisSizesAndFocusedPaneAndComesBackAfterARelaunch` |
| 3.4 `bookmarks.json` tree, suggestions | `P3_04_BookmarksJsonRoundTripsWithTheTreeShapeOfSpec3`, `P3_04_BookmarksAppearInTheFieldsSuggestions` |
| 3.5 visits, private tabs record nothing, 50,000 visits | `P3_05_EachNavigationRecordsOrUpdatesAVisitAndAPrivateTabRecordsNothing`, `P3_05_Loading50000VisitsTakesUnder300msOffTheCallersThread` |
| 3.8 private tab never in session, history or reopen; wipe | `P3_08_APrivateTabNeverAppearsInSessionHistoryOrReopenAndTheLastOneClosingWipesCookies` |

The 50,000-visit load took about 195 to 210 ms on the development laptop (the limit is 300 ms), so a
slower machine can come close to the limit. Record the number on the checking machine.

## Notes for the checker

- Settings: the new switches sit in the existing Tabs and General sections. Phase 2's test fixes the five
  section names, so no "Organizing" section was added.
- Switching spaces lets go of the other space's pages (they are addresses in its session file again, as
  restored tabs are), so scroll position and back history of a tab in another space are not kept.
  Private tabs belong to no space and come along.
- History keeps up to 50,000 places (upstream keeps 2,000) because History is a page here, and it is now
  written compactly (no indentation) and after a short delay instead of on every navigation. It is read on a
  background thread at launch.
- `Ctrl+Alt+1`–`9` switch spaces (upstream: ⌃1–⌃9, with ⌘1–⌘9 picking tabs). `Ctrl+1`–`9` still pick tabs.
- Downloads: the list is a panel over the page (not a page of its own) so a finished file can be dragged
  out as the file itself. A private tab's downloads are saved but not listed.
- Shortcut keys of a feature that is off are not given to the page key bridge, so a page keeps `Ctrl+Y`,
  `Ctrl+Alt+Left` and the rest exactly as in Phase 2; turning a feature on or off re-registers the key
  script (the page picks it up from its next document). Check this on a page that uses `Ctrl+Y` (redo).
