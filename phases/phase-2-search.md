# Phase 2: What makes it Search

**Goal:** add the features that set Search apart from a plain browser: the ad blocker, Hide Elements, reading mode, sleeping tabs, theming and a settings page.

**Depends on:** Phase 1 exit criteria met.

**Upstream files to read:** `Shield.swift`, `YouTubeAds.swift`, `Curtain.swift` (the `picker` script around line 399), `Hidden.swift`, `Reader.swift`, `Markdown.swift`, `Sleep.swift`, `Tab.swift` (`sleep`, `wake`), `Settings.swift`, `SettingsIndex.swift`, `Prefs.swift`.

AC tags work as in Phase 1: **[auto]** is a test and **[manual]** is recorded in `docs/phase-2-check.md`.

---

## 2.1 Shield: network blocking

Copy `Shield.unwanted` verbatim into `Shield/Lists.cs`. Register a `WebResourceRequested` filter for all requests, and answer a blocked request with an empty 403 response.

- [ ] **[auto]** The matcher blocks a request when its host is the listed domain or a subdomain of it (`^https?://([^/]+\.)?<domain>[:/]`) **and** the request is third-party (its registrable domain differs from the page's).
- [ ] **[auto]** `https://www.googletagmanager.com/gtm.js` from `news.example` is blocked, and the same URL loaded with `googletagmanager.com` as the top page is **not** blocked.
- [ ] **[auto]** `https://notdoubleclick.net/x` is not blocked, because only whole labels match.
- [ ] **[auto]** Matching a URL takes under 50 µs on average over 10,000 URLs (a benchmark test using a HashSet over registrable domains).
- [ ] **[manual]** On a news site with ads (for example theguardian.com), the network log shows the listed ad requests blocked, and the page still works.

## 2.2 Shield: cosmetic hiding and YouTube

- [ ] **[auto]** The generated stylesheet contains every selector in `Shield.slots`, plus `slotsBySite` and `reddit` only for their domains.
- [ ] **[manual]** On reddit.com, promoted posts are hidden and normal posts are not.
- [ ] **[manual]** The YouTube rules ported from `YouTubeAds.swift` stop pre-roll ads on three test videos, and playback still works.
- [ ] **[auto]** The CSS is injected at document creation, so a test page shows no `.adsbygoogle` element at `DOMContentLoaded`.

## 2.3 Shield: per-site pause and startup

- [ ] **[manual]** The site menu has "Turn off blocker for this site". Turning it off takes effect on the next navigation, and the host is saved in `settings.json` under `shield.paused`.
- [ ] **[auto]** At launch, the first navigation waits until the blocker is ready, but for no more than 1 s (port `Shield.whenReady`).
- [ ] **[auto]** When Shield is turned off globally in settings, nothing is blocked from the next request on, with no restart needed.
- [ ] Shield has no counter, badge or notification.

## 2.4 Hide Elements

Port the picker into `Assets/Scripts/curtain-picker.js`.

- [ ] **[manual]** `Ctrl+Shift+H` turns on picker mode: hovering outlines an element, clicking hides it, and Esc leaves picker mode.
- [ ] **[auto]** A hidden element is saved as a `Veil` (SPEC §3 shape) under its host in `hidden.json`.
- [ ] **[auto]** On a reload, the saved selectors are injected at document creation. A test page proves the element has `display:none` before first paint, using a `MutationObserver` that records no visible state.
- [ ] **[manual]** Hiding something in one tab hides it immediately in every other open tab of the same site.
- [ ] **[manual]** `Ctrl+Shift+U` lists what's hidden on this site with each item's label and date, and Undo brings an item back right away.
- [ ] **[auto]** A selector that no longer matches anything never throws, and the rest of the site's selectors still apply.

## 2.5 Reading mode

Port the heuristic and `Reader.sheet` into `Assets/Scripts/reader.js` and `reader.css`, with Segoe UI Variable and Georgia in place of the Apple fonts.

- [ ] **[manual]** `Ctrl+Shift+R` on five sample articles (a news site, a blog, Wikipedia, Medium, a docs page) shows the article text with the title, byline and images, and without the navigation, sidebars or comments.
- [ ] **[manual]** `Ctrl+Shift+R` again, or Esc, restores the original page at its scroll position.
- [ ] **[manual]** Reading mode follows the light or dark theme, and the corner toggle overrides it.
- [ ] **[auto]** On a page without an article (a search results page), it shows a "No article on this page" note instead of an empty page.

## 2.6 Sleeping tabs

Port the rules from `Sleep.swift`. The timer counts from the moment a tab was last left.

- [ ] **[auto]** A background tab sleeps after 30 minutes on Normal, 2 hours on Later or 10 minutes on Sooner. Test this with an injectable clock.
- [ ] **[auto]** A tab never sleeps while it is visible, is a pin in the current space, is playing audio, has the camera or microphone in use, is downloading, or has unsent typed text (reported by `dirty.js`, which listens for input events).
- [ ] **[auto]** The first stage of sleep is `TrySuspendAsync`. At the full wait, the tab takes a screenshot with `CapturePreviewAsync` and disposes its WebView2 controller.
- [ ] **[manual]** Waking a disposed tab shows its screenshot until the first paint, then returns to the same URL, back and forward entries and scroll position.
- [ ] **[manual]** With 20 tabs open and 19 asleep, the total memory of `msedgewebview2.exe` processes is under 40% of the memory with all 20 awake. Record both numbers.
- [ ] **[auto]** When Windows reports low memory (`MemoryManager.AppMemoryUsageLimitChanging` or a WebView2 memory target), the wait drops to 5 minutes.

## 2.7 Theming

- [ ] **[manual]** Appearance (Light, Dark or System) sets both the chrome and `CoreWebView2Profile.PreferredColorScheme`. A test page with `prefers-color-scheme` follows it, and changing it takes effect without a reload.

## 2.8 Settings page

Settings is an internal page in a tab at `search://settings`, served from the app's assets.

- [ ] **[manual]** `Ctrl+,` opens Settings in a tab, or switches to it if it's already open.
- [ ] **[manual]** It has the sections General, Tabs, Search engine, Shield and Appearance, and a search box that filters settings by name.
- [ ] **[auto]** Changing a setting writes `settings.json` and takes effect without a restart (engine, Shield, sleep timing, appearance and tab position).
- [ ] **[auto]** A page loaded from the web can't open or script `search://` pages. A test navigates to it from an `https` page and checks that it's refused.

---

## Phase 2 exit criteria

- [ ] Every AC above is checked, and `docs/phase-2-check.md` is filled in.
- [ ] Phase 1 tests still pass, and the Phase 1 performance numbers haven't regressed by more than 10%.
- [ ] `THIRD_PARTY_NOTICES.md` credits upstream (MIT) for the ported picker, reader and blocker lists.
