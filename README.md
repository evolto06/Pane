# Pane

A minimal Windows browser built on WinUI 3, WebView2, and .NET 8, modeled after [driceroland/Search](https://github.com/driceroland/Search).

## Download

Get the zip for your machine (x64 or ARM64) from the [Releases](../../releases) page, unzip it anywhere, and run `Pane.exe`. It carries its own .NET runtime; only the WebView2 Runtime is needed. Builds are not code-signed yet, so Windows SmartScreen may warn the first time.

The source folders and namespaces still use the old working name `SearchWin`, and settings live in `%LOCALAPPDATA%\SearchWin\`.

## Requirements

- Windows 10 21H2+ or Windows 11 (x64 / ARM64)
- .NET SDK (8.0+ or 10.0)
- Microsoft Edge WebView2 Runtime (pre-installed on Windows 10 21H2+ and 11)

## Build, Run, and Test

```powershell
# Build the app (Debug, x64)
dotnet build src/SearchWin -c Debug -p:Platform=x64

# Run the app
dotnet run --project src/SearchWin -p:Platform=x64

# Run the automated xUnit suite
dotnet test tests/SearchWin.Tests
# ARM64 build
dotnet build src/SearchWin -c Debug -p:Platform=arm64
```

The tests target .NET 8 but roll forward to a newer installed runtime, so a machine with only .NET 9 or 10 can run them.

## Layout

- `src/SearchWin/` — WinUI 3 unpackaged application
  - `Design/` — `Palette.cs` (only place colors/themes live), `Metrics.cs`, `Motion.cs`
  - `Omnibox/` — `Address.cs`, `Engine.cs`, `Keyword.cs`, `InternalPage.cs`
  - `Store/` — Atomic JSON persistence (`settings.json`, `session.json`, `pins.json`, `history.json`, `spaces.json`, `bookmarks.json`, `pin-folders.json`) and `DefaultBrowser.cs`
  - `Downloads/` — the downloads list (`DownloadsManager.cs`, `DownloadItem.cs`)
  - `Tabs/` — `Tab.cs`, `ITabHost.cs`, `TabHost.cs` (lazy WebView2 lifecycle), `TabGroup.cs`, `TabSplit.cs`, `ProfilePolicy.cs`, `MemoryReport.cs` (the memory readout in Settings > Tabs: Pane plus every WebView2 process, by kind and by tab), `WebViewArguments.cs` (the "Share one page process for all tabs" switch, off by default, applied after a restart)
  - `Shell/` — `Browser.cs`, `Commands.cs`, `SingleInstance.cs`, `MainWindow.xaml(.cs)`
  - `Shield/` — ad and tracker blocking (`Lists.cs`, `ShieldMatcher.cs`, `ShieldPolicy.cs`)
  - `Curtain/` — Hide Elements (`Veil.cs`, `CurtainStore.cs`, `hidden.json`)
  - `Assets/Scripts/` — Embedded JS and CSS injected into pages (find, shortcut bridge, Shield, Hide Elements picker, Reader, dirty/media state)
  - `Assets/Pages/` — the `search://settings`, `search://history` and `search://bookmarks` pages
- `tests/SearchWin.Tests/` — xUnit tests covering the Phase 1, Phase 2, Phase 3 and Phase 4 `[auto]` acceptance criteria
- `phases/` — Phase specifications
- `docs/` — Manual verification checklists
