# Phase 4: Extras

**Goal:** add the remaining features, each one independent. Build them in any order. Each item is shipped on its own (its own branch and PR) and is off by default unless noted.

**Depends on:** Phase 3 exit criteria met (Phase 2 is enough for most items).

AC tags work as in Phase 1. Record manual results in `docs/phase-4-check.md` under the item's heading.

---

## 4.1 Chrome extensions (upstream: `Crx.swift`, `Extensions.swift`, `ExtensionsUI.swift`)

- [ ] **[manual]** Pasting a Chrome Web Store link in Settings › Extensions installs the extension.
- [ ] **[auto]** The CRX is fetched from the store's public update URL, and its CRX3 signature is checked against the extension id **before** unpacking. A tampered CRX is rejected with a clear message.
- [ ] **[manual]** Extensions load with `AddBrowserExtensionAsync` (and `AreBrowserExtensionsEnabled = true`). uBlock Origin Lite, Bitwarden and Dark Reader install and work.
- [ ] **[manual]** A puzzle button lists installed extensions, opens their popups, and lets you pin an extension next to it.
- [ ] **[manual]** Extensions can be removed and turned off. An unpacked folder can be loaded for development, with a Reload button.

## 4.2 Passwords (upstream: `Vault.swift`, `Passwords.swift`, `Forms.swift`)

- [ ] **[auto]** Credentials are stored only in Credential Manager (`PasswordVault`), tagged with the app's resource name. No password ever goes into JSON or logs.
- [ ] **[manual]** The app offers to save only after a sign-in actually succeeds: a navigation after the form is submitted, or a single-page app removing the form, without the form coming back. A failed sign-in (the form comes back) is dropped and does not prompt; a question already shown is withdrawn when the form comes back.
- [ ] **[auto]** A sign-in that stalls (the form is still there after the wait) is dropped; a later navigation on the same site does not prompt.
- [ ] **[auto]** A save question is withdrawn when the page reports the form came back, and an older attempt cannot withdraw a newer one.
- [ ] **[manual]** Saved accounts are offered under a focused password or username field for **that site only**, and nothing is filled until you pick one.
- [ ] **[auto]** A saved password is never offered to a different registrable domain or inside a cross-origin iframe (port upstream's security tests).
- [ ] **[manual]** Passwords can be imported from a Chrome or Edge CSV export. Copying a saved password requires Windows Hello.

## 4.3 Float video (`Float.swift`)

- [ ] **[manual]** `Ctrl+Shift+P` puts the largest playing video into picture-in-picture. It stays above other apps, and pressing the shortcut again brings it back.

## 4.4 Darken this site (`Dusk.swift`, `DuskColours.swift`)

- [ ] **[manual]** `Ctrl+Shift+D` darkens a light page using its own colors (not a plain inversion). Images and SVG drawings are left as they are, and the choice is remembered per site.

## 4.5 Site styles (`SiteStyles.swift`)

- [ ] **[manual]** "Edit site style…" opens a CSS editor for the current site. The CSS is injected at document creation on every visit and can be turned off per site.

## 4.6 Capture (`Snap.swift`, `Screenshots.swift`)

- [ ] **[manual]** Capture takes a picture of the visible page, the whole page or a selected region, copies it to the clipboard, and can save it to Downloads.

## 4.7 Site card and permissions (`SiteCard.swift`)

- [ ] **[manual]** Clicking the tab's icon opens a card with the site, whether the connection is secure (`safe`/`unsafe` colors), copy address, zoom, and the camera, microphone, location and notification permissions.
- [ ] **[auto]** `PermissionRequested` asks once per site, and the answer is saved and applied without asking again.

## 4.8 Blocked pop-ups (`BlockedPopups.swift`)

- [ ] **[auto]** A pop-up opened without a user gesture is blocked.
- [ ] **[manual]** A blocked pop-up shows a note beside the tab's title with Open and Always Allow.

## 4.9 Bring Things Over (`Import*.swift`)

- [ ] **[manual]** The app imports bookmarks, history and open tabs from Chrome and Edge (their profile folders), and bookmarks from Firefox. It also brings in Arc's spaces and pins if `StorableSidebar.json` exists.
- [ ] **[auto]** Running an import twice doesn't create duplicates.

## 4.10 Live Folders and Send links to a space (`LiveFolders.swift`, `SpaceRoutes.swift`)

- [ ] **[manual]** A pin folder can follow a feed (RSS or Atom) and refreshes on its own.
- [ ] **[manual]** You can set rules so links to chosen sites from other apps open in a chosen space.

## 4.11 Updater (`Updater.swift`)

- [ ] **[auto]** The app checks once a day (one request to the GitHub Releases API for the latest release, with no identifiers). Releases whose page is not on `https://github.com`, drafts and pre-releases are never offered.
- [ ] **[auto]** Nothing is downloaded until the person presses "Update and restart". Then the release file for this architecture is downloaded from GitHub and checked against the release's `SHA256SUMS.txt`; a mismatch, or a zip without `Pane.exe`, is deleted and Pane stays open. A helper waits for Pane to exit, then either runs the new setup silently (a copy installed by the setup wizard, recognised by `unins000.exe`; Windows asks for administrator approval) or copies the unpacked zip over the folder (a portable copy), and starts Pane again as the person, never elevated. A folder that is neither (no `LICENSE` beside `Pane.exe`) or a portable folder that cannot be written is never updated in place; the release page is offered instead. Releases are not code-signed, so the checksum from the same release is the only check.
- [ ] **[auto]** Each release has a setup wizard per architecture (`installer/Pane.iss`, Inno Setup): it installs under Program Files with administrator approval, adds Start menu (and optional desktop) shortcuts and an uninstaller, waits for or asks to close a running Pane, launches Pane as the person, and its uninstaller removes the files, the shortcuts and Pane's browser registration but keeps settings, tabs and passwords.
- [ ] **[manual]** It shows "Pane X is available" once per launch. "Update and restart" shows progress, closes Pane, and Pane reopens on the new version with its tabs; "What's new" opens the release page; "Later" hides it. Pane never restarts on its own.

---

## Phase 4 exit criteria (per item)

- [ ] The item's AC are checked and recorded.
- [ ] It's off by default (except the updater and the site card), and turning it off returns the app to its earlier behavior.
- [ ] Earlier phases' tests still pass.
