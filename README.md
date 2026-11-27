# SearchWin

A minimal Windows browser built on WinUI 3, WebView2, and .NET 8, modeled after [driceroland/Search](https://github.com/driceroland/Search).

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
  - `Store/` — Atomic JSON persistence (`settings.json`, `session.json`, `pins.json`, `history.json`) and `DefaultBrowser.cs`
  - `Tabs/` — `Tab.cs`, `ITabHost.cs`, `TabHost.cs` (lazy WebView2 lifecycle)
  - `Shell/` — `Browser.cs`, `Commands.cs`, `SingleInstance.cs`, `MainWindow.xaml(.cs)`
  - `Assets/Scripts/` — Embedded JS resources (`page_find.js`, `page_keys.js`, the shortcut bridge for keys pressed inside a page)
- `tests/SearchWin.Tests/` — xUnit tests covering Phase 1 `[auto]` acceptance criteria
- `phases/` — Phase specifications
- `docs/` — Manual verification checklists
