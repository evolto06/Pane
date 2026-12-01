# Phase 4 Check (`phases/phase-4-extras.md`)

Date: 2026-11-28

Nothing below has been checked by hand. Every row stays "pending manual check" until someone runs the app and
records the result (date, and numbers where asked). The app was only launched, not driven, while this was written.

Every Phase 4 feature is off until it is turned on in Settings, except the site card and the updater. Turn on the one
being checked first (Settings > General for most, Settings > Tabs for Live folders and Send links to a space,
Settings > Extensions for extensions). Turning Chrome extensions on or off needs a restart of SearchWin, because the
WebView2 environment is made once.

## Manual Acceptance Criteria

| Item | Description | Status | Notes |
|---|---|---|---|
| 4.1 | Pasting a Chrome Web Store link in Settings > Extensions installs the extension | pending manual check | Needs the network. The CRX signature check itself is an automated test |
| 4.1 | Extensions load with `AddBrowserExtensionAsync` (and `AreBrowserExtensionsEnabled = true`). uBlock Origin Lite, Bitwarden and Dark Reader install and work | pending manual check | Record each of the three. Restart after turning the setting on |
| 4.1 | A puzzle button lists installed extensions, opens their popups, and lets you pin an extension next to it | pending manual check | A popup opens in a tab at `chrome-extension://<id>/<popup>`, not in a floating panel |
| 4.1 | Extensions can be removed and turned off. An unpacked folder can be loaded for development, with a Reload button | pending manual check | "Load unpacked" is in Settings > Extensions; the Reload button is on an unpacked extension's row and in the puzzle menu |
| 4.2 | The app offers to save only after a sign-in actually succeeds (a navigation after the form is submitted, or a single-page app removing the form, without the form coming back) | pending manual check | Try a wrong password first: the form comes back and nothing should be offered. Also try a login that never reloads the page, and one that hides the form behind a spinner then shows it again; the question should be withdrawn |
| 4.2 | Saved accounts are offered under a focused password or username field for that site only, and nothing is filled until you pick one | pending manual check | Also check a page with an iframe of another site |
| 4.2 | Passwords can be imported from a Chrome or Edge CSV export. Copying a saved password requires Windows Hello | pending manual check | Settings > General > Passwords. With no Windows Hello set up, copying is refused |
| 4.3 | `Ctrl+Shift+P` puts the largest playing video into picture-in-picture. It stays above other apps, and pressing the shortcut again brings it back | pending manual check | Uses `Runtime.evaluate` with a user gesture so Chromium allows it |
| 4.4 | `Ctrl+Shift+D` darkens a light page using its own colors (not a plain inversion). Images and SVG drawings are left as they are, and the choice is remembered per site | pending manual check | Check a few sites; a page that is already dark is left alone |
| 4.5 | "Edit site style..." opens a CSS editor for the current site. The CSS is injected at document creation on every visit and can be turned off per site | pending manual check | In the site menu (the three dots) |
| 4.6 | Capture takes a picture of the visible page, the whole page or a selected region, copies it to the clipboard, and can save it to Downloads | pending manual check | In the site menu. Region: drag over the page |
| 4.7 | Clicking the tab's icon opens a card with the site, whether the connection is secure (`safe`/`unsafe` colors), copy address, zoom, and the camera, microphone, location and notification permissions | pending manual check | Also in the site menu as "Site information". Zoom is CSS zoom on the page, not the browser's own page zoom |
| 4.8 | A blocked pop-up shows a note beside the tab's title with Open and Always Allow | pending manual check | Settings > General > Show blocked pop-ups |
| 4.9 | The app imports bookmarks, history and open tabs from Chrome and Edge (their profile folders), and bookmarks from Firefox. It also brings in Arc's spaces and pins if `StorableSidebar.json` exists | pending manual check | Open tabs are read from Chromium's session file, best effort, and have only been tested against a made-up file. Run each import twice and check nothing doubles |
| 4.10 | A pin folder can follow a feed (RSS or Atom) and refreshes on its own | pending manual check | Needs Folders in pinned tabs and Live folders on. Folder menu > "Follow a feed...". Refreshes every 30 minutes |
| 4.10 | You can set rules so links to chosen sites from other apps open in a chosen space | pending manual check | Needs Spaces and Send links to a space on. Links a page opens in a new tab are not routed |
| 4.11 | "Pane X is available" once per launch; "Update and restart" closes Pane and reopens it on the new version with its tabs; "What's new" opens the release page; "Later" hides it; never restarts on its own | pending manual check | Needs two published releases with the updater (0.2.0 installed, a newer one on GitHub). The helper script was run by hand on 2026-12-01 against a test folder: it waited for the process, copied the files (path with a space, existing files kept), removed the staging folder and started the exe. On 2026-12-01 a per-user build of the setup (same script, PrivilegesRequired=lowest, test AppId) was installed silently, updated by the helper over a running Pane (it waited, ran the setup, restarted Pane from the install folder), and uninstalled: files, Start menu shortcut and browser registration gone, settings kept. The Program Files install with its administrator prompt still needs a manual run. One-click by decision (2026-12-01); releases are unsigned, so only the release checksum is checked |

## Automated criteria

Each `[auto]` item of the phase is a test in `tests/SearchWin.Tests/Phase4ExtrasTests.cs`, named after its item
(`P4_01_...`, `P4_02_...`, `P4_07_...`, `P4_08_...`, `P4_09_...`, `P4_11_...`), plus `P4_Off_...` for the exit criterion
that each item is off by default.
