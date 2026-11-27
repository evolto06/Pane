# Phase 1 Check (`phases/phase-1-core.md`)

Date: 2026-11-27

## Manual Acceptance Criteria

| Item | Description | Status | Notes |
|---|---|---|---|
| 1.1 | CI is green on a pushed branch | pending manual check | Workflow not yet run on GitHub |
| 1.1 | `dotnet run` opens an empty window with no errors in the debug output | pending manual check | Interactive GUI launch not run in headless verification |
| 1.2 | Window drag from empty title bar/column, double-click maximize, Snap Layouts on hover | pending manual check | |
| 1.2 | Quit and relaunch restores size, position, maximized state (or primary monitor if missing) | pending manual check | |
| 1.2 | Light, dark, and system appearance render SPEC Â§4 colors; live Windows theme switch updates chrome | pending manual check | |
| 1.3 | Click selects tab, middle-click closes, drag reorders; selected=`wash`, hover=`hover` | pending manual check | |
| 1.3 | Long title truncated with ellipsis; favicon appears once loaded (monogram before) | pending manual check | |
| 1.3 | `Ctrl+Shift+S` switches side column / top strip and survives relaunch | pending manual check | |
| 1.3 | Resize column by dragging (180â€“400 px) and width survives relaunch | pending manual check | |
| 1.3 | Side column mode renders page inside an 8 px rounded card on `frame` color | pending manual check | |
| 1.4 | Restored never-loaded tab shows saved title and cached favicon in column | pending manual check | |
| 1.6 | Omnibox draws over page (no airspace gap), centered in card, page does not move | pending manual check | |
| 1.6 | Opening omnibox on a page selects current address so typing replaces it | pending manual check | |
| 1.6 | `Ctrl+Shift+V` (paste and go) navigates directly to clipboard text | pending manual check | |
| 1.7 | Back/forward work with `Ctrl+[`/`]`, `Alt+Left`/`Right`, and mouse buttons 4 and 5 | pending manual check | |
| 1.7 | `Ctrl+R` reloads, `Ctrl+Alt+R` hard-reloads bypassing cache (moved from `Ctrl+Shift+R` in Phase 2, which is now Reading Mode), `Esc` stops active load | pending manual check | |
| 1.7 | 2 px loading line shows progress during load and disappears on finish | pending manual check | |
| 1.7 | Failed load shows internal error page with failed address and Try again button | pending manual check | |
| 1.8 | Pin/unpin work from context menu; pins can be reordered by drag | pending manual check | |
| 1.8 | Double-clicking a pin that navigated away returns to its `home` | pending manual check | |
| 1.9 | Kill process from Task Manager and relaunch restores tabs and selection | pending manual check | |
| 1.10 | Shortcuts work while focus is inside a web page (through the `page_keys.js` bridge, since WinUI 3 does not expose `AcceleratorKeyPressed`) and in the chrome; also check that Ctrl+P / Ctrl+R / Alt+Left each run once, not twice | pending manual check | |
| 1.10 | `Ctrl+K` opens fuzzy list of open tabs and Return switches to chosen tab | pending manual check | |
| 1.10 | `Ctrl+1`â€“`Ctrl+8` jump to tabs 1â€“8 and `Ctrl+9` jumps to last tab | pending manual check | |
| 1.10 | `Ctrl+S` folds column; pointer at left edge slides floating column back over page | pending manual check | |
| 1.11 | `Ctrl+F` opens find bar with `"3 of 17"` count; Enter/Shift+Enter step; Esc clears highlights | pending manual check | |
| 1.12 | App registers in `Clients\StartMenuInternet` + `http`/`https`/`.htm`/`.html` under HKCU; settings link opens Default apps | pending manual check | |
| 1.12 | When set as default, external link opens in new tab of running window | pending manual check | |

## Automated Results

Run locally on 2026-11-27 (Windows 11, .NET SDK 10, tests rolled forward onto the .NET 10 runtime): `dotnet build src/SearchWin -c Debug -p:Platform=x64` clean, `dotnet test tests/SearchWin.Tests` 57 passed, 0 failed. The GUI was not launched, so nothing above is claimed as passing.

## Exit Criteria (Performance & Idle)

| Criterion | Status | Notes |
|---|---|---|
| Cold launch to interactive field < 500 ms; new tab < 50 ms | pending manual check | Requires interactive stopwatch measurement on target machine |
| Idle on `about:blank` for 5 minutes makes no network requests | pending manual check | Requires 5-minute `netstat` / Fiddler observation |
