# SPEC: Search for Windows

This document is written from a read of [driceroland/Search](https://github.com/driceroland/Search) at commit `3728cde` (27 Nov 2026). Paths like `Shield.swift` mean `Sources/Search/Shield.swift` in that repo. The stack and repo rules are in `CLAUDE.md`.

## 1. What the app is

It's a browser with nothing in the way: a column of tabs (on the left by default, or a strip across the top), one field for addresses and searches, and the page. There's no toolbar, start page, account or telemetry. It's built on the engine the OS already ships (WebKit on Mac, **WebView2/Chromium** here), so the app stays tiny and opens instantly.

## 2. Mac → Windows mapping

| Upstream (Mac) | Here (Windows) | Notes |
|---|---|---|
| WKWebView | `CoreWebView2` in WinUI 3 `WebView2` | One environment per profile, one controller per awake tab |
| `WKContentRuleList` (Shield.swift) | `CoreWebView2.AddWebResourceRequestedFilter("*", All)` + `WebResourceRequested` → `Response = 403` for blocked; cosmetic CSS via `AddScriptToExecuteOnDocumentCreatedAsync` | Keep the domain list in a HashSet; test by registrable domain + third-party |
| `WKUserScript(atDocumentStart)` | `AddScriptToExecuteOnDocumentCreatedAsync` | Used by Curtain, site styles, Reader helpers |
| Tab sleep (Sleep.swift, `Tab.sleep`) | `CoreWebView2.TrySuspendAsync()` first; after a longer wait, dispose the WebView2 and keep URL + screenshot (`CapturePreviewAsync`) | Also set `MemoryUsageTargetLevel = Low` on background tabs |
| `WKWebsiteDataStore` per space/private | `CoreWebView2Profile` (`CreateCoreWebView2ControllerOptions().ProfileName`, `IsInPrivateModeEnabled`) | Private tab = InPrivate profile |
| WKWebExtension + ExtensionShims.swift (7.5k lines) | `CoreWebView2Profile.AddBrowserExtensionAsync` (needs `AreBrowserExtensionsEnabled`) | Chromium already has the Chrome APIs, so **none of the shims are needed** |
| Keychain (Vault.swift) | `PasswordVault` (Credential Manager), optionally DPAPI for blobs | Passkeys come from Windows Hello in WebView2 |
| Reader (Reader.swift) | Same JS heuristic + CSS injected into the page | Port the heuristic and sheet as-is |
| Float video / PiP (Float.swift) | The page's own `requestPictureInPicture()` (Chromium supports it) | Call it via `ExecuteScriptAsync` on the largest playing `<video>` |
| SwiftUI/AppKit views | WinUI 3 XAML | Mica backdrop + custom title bar (`ExtendsContentIntoTitleBar`) |
| UserDefaults (Prefs.swift) | `settings.json` | |
| iCloud sync, Handoff, AppleScript, Touch ID, Apple Passwords, Sparkle-style updater, the AI engine | **Out of scope** for v1 | |
| Bench socket (Bench.swift) | WebView2 `--remote-debugging-port` in Debug builds + Playwright for .NET | For automated tests only |

## 3. Data files (`%LOCALAPPDATA%\SearchWin\`)

Use upstream's shapes so a later importer from a Mac is trivial. Field names are camelCase as in upstream's Codable structs.

- `session.json` (`session-<spaceId>.json` for other spaces). Taken from `Session.swift`:
  `{ tabs: [{ url, title, pin?, name?, home?, groupID?, pinID?, touched?, muted }], active: int, groups?: [...], splits: [{ tabs:[int], axis, sizes:[double], focused? }] }`
- `pins.json`. Pins by space id, plus a `shared` key. `PinDef = { id, letter, home, title, name?, listed?, folder?, pair?, titled? }` (`Pins.swift`)
- `spaces.json`. `Space = { id, name, colour:int, icon?, sharesSignIns?, downloads?, profile? }` (`Spaces.swift`). The first space has id `00000000-0000-0000-0000-000000000001`, named "Personal".
- `history.json`. `Visit = { url, key, title, count, last }` (`History.swift`)
- `bookmarks.json`. A tree of `{ id, title, url?, children? }` where a folder has no url (`Bookmarks.swift`)
- `hidden.json`. Per host, a list of `Veil = { selector, label, note?, date, print?, family?, shape? }` (`Curtain.swift`)
- `settings.json`. Every preference, with the defaults listed in §6.

## 4. Look (Design.swift)

Every color is a light and dark pair, stored as white levels unless noted.

| Token | Light | Dark | Use |
|---|---|---|---|
| ground | 1.00 | 0.11 | page and panel background |
| ink | 0.09 | 0.93 | text |
| muted | 0.55 | 0.58 | inactive tab titles |
| faint | 0.83 | 0.32 | placeholder, "New tab" |
| hairline | 0.91 | 0.20 | dividers |
| wash | 0.937 | 0.175 | selected tab |
| hover | 0.965 | 0.15 | hovered row |
| frame | 0.955 | 0.075 | column and gaps around the page "card" |
| safe | rgb(.08,.50,.24) | rgb(.29,.87,.50) | secure connection |
| unsafe | rgb(.71,.33,.04) | rgb(.98,.75,.14) | insecure connection |

- With tabs down the side, the page sits as a **card** with rounded corners inside the `frame` color, and the column shares that color.
- Space colors (`Spaces.swift`): none (0.45,0.47,0.52), blue (.26,.52,.96), green (.20,.66,.45), orange (.96,.62,.20), red (.90,.33,.40) and violet (.62,.40,.90). Apply them as a *faint* wash on the chrome and never on the page.
- Appearance can be Light, Dark or System. System follows Windows.
- Use the Segoe UI Variable font. Default the column width to about 240 px and let it be resized.
- Keep motion short and quiet. Upstream's `Motion` lives in Design.swift.

## 5. Phases

The build is done in four phases. Each phase has its own file with numbered items, acceptance criteria (marked **[auto]** for a test or **[manual]** for a recorded hand check) and exit criteria. Finish a phase's exit criteria before starting the next one.

| Phase | File | What it delivers |
|---|---|---|
| 1 | [phases/phase-1-core.md](phases/phase-1-core.md) | Window, column of tabs, lazy tabs, the field and address parsing, navigation, pins, session restore, shortcuts, find, default browser |
| 2 | [phases/phase-2-search.md](phases/phase-2-search.md) | Ad and tracker blocker, Hide Elements, reading mode, sleeping tabs, theming, the Settings page |
| 3 | [phases/phase-3-organizing.md](phases/phase-3-organizing.md) | Spaces, tab groups and pin folders, Split View, bookmarks, history, downloads, peek, private tabs |
| 4 | [phases/phase-4-extras.md](phases/phase-4-extras.md) | Independent extras: Chrome extensions, passwords, floating video, darken pages, site styles, capture, site card, blocked pop-ups, importers, live folders, updater |

## 5a. Out of scope
These are Apple-specific: iCloud sync, Handoff, AppleScript, Apple Passwords, Contacts autofill, Touch ID gates, the on-device AI engine (`Engine/`, llama.cpp + Metal), the Developer Tools packages (Chromium's DevTools come free with `OpenDevToolsWindow()`), and the iPhone beta.

## 6. Default settings

| Setting | Default |
|---|---|
| Tabs | Down the left |
| Appearance | System |
| Search engine | Google (user can change) |
| Shield | On |
| Tab sleep | Normal (30 min) |
| Spaces, groups, split view, peek, bookmarks bar | Off until turned on (upstream ships most features off) |
| Links from other apps | Open in a new tab in the front window |

## 7. Quality bar

- Cold launch to an interactive window in under 500 ms on a modern laptop, and a new tab in under 50 ms.
- 30 restored tabs cost one WebView2 at launch.
- With no tabs awake, the app process stays under 100 MB (WebView2's browser process is extra).
- Nothing makes a network request at idle.
