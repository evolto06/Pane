# Phase 2 Check (`phases/phase-2-search.md`)

Date: 2026-11-27

Nothing below has been checked by hand. Every row stays "pending manual check" until someone runs the
app and records the result (date, and numbers where asked).

## Manual Acceptance Criteria

| Item | Description | Status | Notes |
|---|---|---|---|
| 2.1 | On a news site with ads (for example theguardian.com), the network log shows the listed ad requests blocked, and the page still works | pending manual check | |
| 2.2 | On reddit.com, promoted posts are hidden and normal posts are not | pending manual check | |
| 2.2 | The YouTube rules stop pre-roll ads on three test videos, and playback still works | pending manual check | Record the three video URLs |
| 2.2 | (Extra, for the auto item "CSS injected at document creation") A test page with an `.adsbygoogle` element shows it hidden at `DOMContentLoaded` | pending manual check | The unit test checks the registration contract, not a live DOM |
| 2.3 | The site menu has "Turn off blocker for this site". Turning it off takes effect on the next navigation, and the host is saved in `settings.json` under `shield.paused` | pending manual check | |
| 2.4 | `Ctrl+Shift+H` turns on picker mode: hovering outlines an element, clicking hides it, and Esc leaves picker mode | pending manual check | |
| 2.4 | Hiding something in one tab hides it immediately in every other open tab of the same site | pending manual check | |
| 2.4 | `Ctrl+Shift+U` lists what is hidden on this site with each item's label and date, and Undo brings an item back right away | pending manual check | |
| 2.4 | (Extra) A hidden element is `display:none` before first paint on reload, watched with a `MutationObserver` on a test page | pending manual check | The unit test checks the rule is in the document-created script |
| 2.5 | `Ctrl+Shift+R` on five sample articles (a news site, a blog, Wikipedia, Medium, a docs page) shows the article text with the title, byline and images, and without the navigation, sidebars or comments | pending manual check | Record the five URLs |
| 2.5 | `Ctrl+Shift+R` again, or Esc, restores the original page at its scroll position | pending manual check | |
| 2.5 | Reading mode follows the light or dark theme, and the corner toggle overrides it | pending manual check | |
| 2.5 | (Extra) On a search results page it shows a "No article on this page" note instead of an empty page | pending manual check | The unit test checks the script's none branch and the host flow, not a live page |
| 2.6 | Waking a disposed tab shows its screenshot until the first paint, then returns to the same URL, back and forward entries and scroll position | pending manual check | Back and forward entries use a fallback list (see below) |
| 2.6 | With 20 tabs open and 19 asleep, the total memory of `msedgewebview2.exe` processes is under 40% of the memory with all 20 awake | pass (measured 2026-11-29) | Awake 1,383 MB, asleep 236 MB (17%). x64 Debug build, 20 local test pages (each about 3,000 paragraphs, a canvas and 200k JS objects), `SEARCHWIN_SLEEP_SECONDS=60`, private bytes of the app's `msedgewebview2.exe` processes. Renderers went from 20 to 1. |
| 2.6 | (Extra) `CapturePreviewAsync` returns a picture for a hidden (collapsed) tab and a suspended tab is resumed for the shot | pending manual check | Falls back to no picture after 3 s |
| 2.7 | Appearance (Light, Dark or System) sets both the chrome and `CoreWebView2Profile.PreferredColorScheme`. A test page with `prefers-color-scheme` follows it, and changing it takes effect without a reload | pending manual check | |
| 2.8 | `Ctrl+,` opens Settings in a tab, or switches to it if it is already open | pending manual check | |
| 2.8 | It has the sections General, Tabs, Search engine, Shield and Appearance, and a search box that filters settings by name | pending manual check | Phase 4 adds an Extensions section after Appearance (Settings > Extensions, as phase 4.1 names it) |
| 2.8 | (Extra) `search://settings` loads in a real tab (custom scheme served from assets), and an https page's link to it is refused | pending manual check | |
| Exit | Phase 1 performance numbers have not regressed by more than 10% | pending manual check | Needs the Phase 1 measurements taken on the same machine |

## Notes for the checker

- `Ctrl+Shift+R` is now Reading Mode, as the phase asks. Reload from origin (cache bypass), which Phase 1
  put on `Ctrl+Shift+R`, moved to `Ctrl+Alt+R` (upstream's option+command+R).
- WebView2 cannot hand a session history to a new controller, so a woken tab's Back and Forward use the
  list of URLs the tab kept when it fell asleep. Check this against real sites.
