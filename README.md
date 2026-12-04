# Xer (`Search Browser`) — Windows & Android

A fast, lightweight, local-first, minimalist web browser for **Windows** and **Android**, inspired by [driceroland/Search](https://github.com/driceroland/Search) and Brave Origin's debloated privacy philosophy.

- **Windows Desktop (`Xer.exe`):** Built with **C# / WPF (.NET 10 LTS)**, **Microsoft Edge WebView2**, and the shared Rust `adblock` native engine.
- **Android Mobile (`Xer.Mobile`):** Built with **.NET 10 MAUI (Android)**, Android `WebView` request interception, **Android Keystore** vault encryption, and cross-compiled `libsearch_browser_adblock.so` (`arm64-v8a` & `x86_64`).

---

## Quick Start

- **Windows Launch:** Double-click **`Xer.lnk`** in `C:\Search Browser\` or run **`dist\Xer.exe`** (or install via `SearchBrowserSetup.exe` from [GitHub Releases](https://github.com/Jinzaaaaaaaaa/browser/releases)).
- **Android Install:** Download **`Xer-Android-1.4.7.apk`** (and optional `.sha256`) from [GitHub Releases](https://github.com/Jinzaaaaaaaaa/browser/releases), allow app installs from your file manager/browser if prompted, and open the APK to install **Xer** on Android 8.0+ (API 26+).
- **Cross-Device Backups:** Export a passphrase-encrypted `.xerbackup` bundle on Desktop (`Settings → Import & Backup`) and import it directly on Android (`Settings → Backup & Sync Compatibility`), or vice versa.
- **Local Data:** Settings, Spaces, open/pinned tabs, history, encrypted DPAPI vault (`vault.dat`), filter lists (`FilterLists\`), unpacked extensions (`Extensions\`), favicons (`FaviconCache\`), and isolated per-Space WebView2 profiles (`Profiles\`) live inside `C:\Search Browser\Data\`. The app applies a current-user and SYSTEM access-control list; Settings reports if Windows could not apply it. It has no cloud account or telemetry service.

---

## Features

- **Minimalist Dual-Layout Chrome:** Toggle smoothly between a collapsible **Vertical Sidebar** (`Ctrl+B` / `Ctrl+S`) and a **Top Bar** strip (`Ctrl+Shift+L`).
- **Spaces with Isolated Profiles & Gesture Switching:** Separate workspaces (e.g. *Personal*, *Work*, or custom Spaces) each backed by its own isolated WebView2 profile directory. Switch via the bottom Space dock, `Alt+1..9`, `Ctrl+Alt+Left/Right`, or **horizontal trackpad/wheel swipe** (`Shift+Wheel` or horizontal scroll) over the sidebar.
- **Drag-and-Drop Organization:** Drag tabs to reorder them, drop onto the Pinned Grid to pin, drop onto Folders to organize, drop onto Space icons to migrate across profiles, or drop onto the Split View button to open side-by-side.
- **Link Peek:** Hold `Shift+Click` (configurable to `Alt+Click` in Settings) on any link to preview it in a floating sheet before promoting it to a tab (`Ctrl+O`) or Split View.
- **Element Zapper (`Ctrl+Shift+H`):** Point-and-click mode to hide clutter or banners persistently per site.
- **Command Palette & Instant New Tab (`Ctrl+K` / `Ctrl+L` / `Ctrl+T`):** Instant unified launcher for URLs, web search, `@bang` / `!bang` site searches (`@gh`, `@yt`, `@w`, `@r`, `@so`, `@mdn`, `@npm`, `@ddg`, `@g`, `@amz`, plus custom bangs), open tabs across all Spaces, recent history, `>` commands, **inline `Tab` URL autocomplete**, and **cookieless live search suggestions** (disabled in Private windows).
- **Webpage Right-Click Actions, Tab Hover Previews & 1-Click Tab Mute:** Right-click links or pages in WebView2 to **Open Link in Peek**, **Open Link in Split View**, **Send to Space**, **Zap / Hide Element**, **Reading Mode**, or **PiP**; hover any tab across sidebar, folders, or top bar for a thumbnail & status preview; mute/unmute playing tabs in 1 click across every tab strip.
- **Top-Right Downloads Popover & Controls:** Toolbar Downloads popover with live progress indicator and **Pause**, **Resume**, **Cancel**, **Open**, and **Folder** actions (also available in `Settings → Downloads`).
- **Crash Auto-Save, Recovery Banner & Updates (`Settings → General`):** Periodic 30-second session checkpoints, clean recovery bar after unexpected termination, WebView2 runtime version readout, startup and New Tab release update notices, manual upstream repo check (`driceroland/Search`), and 1-click source rebuild.
- **Split View (`Ctrl+\`):** View up to **4 panes** side-by-side (2-column, 3-column, or 2×2 grid) with resizable splitters.
- **Reading Mode (`Ctrl+Shift+R`):** Distraction-free Shadow DOM reader view with Dark, Light, and Sepia themes, Serif/Sans fonts, and adjustable text size.
- **Picture-in-Picture (`Ctrl+Shift+P`):** Uses native HTML5 video PiP when playing video, or pops out an always-on-top resizable floating PiP window for any page.
- **Privacy Shield, URL Cleaner, HTTPS-Only & Network Hardening:**
  - Request-level blocking + cosmetic hiding using built-in rules plus auto-updated (weekly) **EasyList**, **EasyPrivacy**, **Peter Lowe's List**, **EasyList Cookie List**, and **Fanboy's Annoyances List** (`Settings → Privacy & Ad Blocker`), including `$third-party`, resource-type (`$script`, `$image`, `$xhr`, ...), and `$domain=` scoped rules.
  - Automatic stripping of tracking query parameters (`utm_*`, `fbclid`, `gclid`, `igshid`, `si`, etc.).
  - **HTTPS-Only Mode** automatically upgrades plain HTTP requests (skipping localhost/LAN IPs) with prompt-based per-site HTTP fallback.
  - Automated CSS hiding of common GDPR/cookie-consent banners.
  - **WebView2 Tracking Prevention** (defaults to **Strict**), **Global Privacy Control (`Sec-GPC: 1` & `navigator.globalPrivacyControl`)**, **`DNT: 1`**, cross-site **`Referer` stripping**, **WebRTC IP-leak protection**, hardened Chromium flags, **DNS-over-HTTPS (DoH)** presets/custom templates, optional **per-Space proxy servers**, **Cookie Manager**, and **Clear Cookies / Cache / History on Exit**.
  - Search suggestions are off by default. When enabled, typed terms go to the selected supported provider (DuckDuckGo, Google, Bing, or Brave). Suggestions stay off in Private windows. Remote favicon lookups are off by default and stay off in Private windows.
- **Per-Site Permissions Manager:** Interactive prompt (`Camera`, `Microphone`, `Location`, `Notifications`, etc.) with persistent per-site Allow/Deny rules managed in `Settings → Privacy & Ad Blocker`.
- **Automatic Tab Sleeping & Memory Monitor (`Shift+Esc`):** Inactive background tabs automatically sleep after 10 minutes (`TabSleepMinutes`) via WebView2 suspension (`TrySuspendAsync`), freeing renderer RAM; inspect live per-tab & per-process memory anytime in the Task Manager.
- **Chromium Extensions (`Settings → Extensions`):** Install content-script extensions from a Chrome Web Store URL/ID or load unpacked extension folders into the active Space's profile.
- **Local Encrypted Password Vault (`Ctrl+Shift+U`):** Store logins encrypted at rest with **Windows DPAPI** (`ProtectedData`) and autofill matching sites, alongside optional WebView2 password/autofill prompts.
- **Private & Multi-Window Support:** Open extra windows (`Ctrl+N`) or isolated InPrivate windows (`Ctrl+Shift+N`) with zero history or session persistence.
- **Print (`Ctrl+P`), Save Page As (`Ctrl+Shift+S`), View Source (`Ctrl+U`):** Native WebView2 print/PDF dialog, page saver, and source view.
- **Windows Default Browser Registration & Import/Backup:** Register under per-user Windows settings (`Settings → General & Appearance`), forward external link clicks to the running browser window via single-instance pipe, import bookmarks from Chrome/Edge/Brave/Vivaldi/Arc or HTML, and create portable encrypted backups. Existing DPAPI backups and legacy JSON backups remain importable.

---

## Backup, Recovery, and Sync

- **Portable backups:** In `Settings → Import & Backup`, export a passphrase-encrypted `.searchbackup`. New backups include settings, Spaces, tabs, active Space, and bookmarks. They exclude history, downloads, WebView2 profiles, cookies, extensions, and the password vault. Use a passphrase with at least 12 characters. Anyone restoring the file needs that passphrase; Search Browser cannot recover a forgotten one.
- **Older backups:** Existing DPAPI `.searchbackup` files remain readable only under the Windows user profile that created them. Legacy plaintext JSON imports still require confirmation. Restore clears site permissions and proxies, resets custom DNS/search and filter subscriptions, disables filter auto-updates and remote suggestions/icons, and assigns fresh Space profiles.
- **Local recovery:** Search Browser stores compressed snapshots of settings, session, and bookmarks under `Data\Recovery`. Ordinary saves are throttled to one snapshot per category every 10 minutes. Retention is limited to six snapshots per category and 32 MB total. Restore a selected snapshot in `Settings → Import & Backup`; the current data is snapshotted first.
- **Folder sync:** Choose an existing folder managed by a sync client such as Google Drive, OneDrive, Proton Drive, or Dropbox. A provider free plan can work if its desktop client syncs the chosen folder and has enough space. Search Browser writes one passphrase-encrypted `SearchBrowser.sync` file and makes no provider API calls. The optional remembered passphrase is protected with Windows DPAPI in the local Data folder; it is not copied to the shared folder. First sync and conflicts require a choice. Wait for the provider to show “up to date” and sync one device at a time.
- **Sync scope:** Sync includes settings, Spaces, tabs, active Space, and bookmarks. It excludes history, downloads, WebView2 profiles, cookies, extensions, and the password vault. Cloud storage and transfer are provided by the selected sync client, not Search Browser.

---

## Default Keyboard Shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+L` / `Ctrl+K` | Open Command Palette / Address Bar |
| `Ctrl+T` | New Tab |
| `Ctrl+N` / `Ctrl+Shift+N` | New Window / New Private Window |
| `Ctrl+W` | Close Active Tab / Close Split Pane |
| `Ctrl+Shift+T` | Reopen Last Closed Tab |
| `Ctrl+B` / `Ctrl+S` | Toggle Vertical Sidebar |
| `Ctrl+Shift+L` | Switch Layout (Sidebar / Top Bar) |
| `Ctrl+\` | Add Pane to Split View (up to 4) |
| `Ctrl+Shift+R` | Toggle Reading Mode |
| `Ctrl+Shift+P` | Picture-in-Picture |
| `Ctrl+Shift+H` | Toggle Element Zapper |
| `Ctrl+Shift+U` | Autofill Login from Vault |
| `Ctrl+F` | Find in Page |
| `Ctrl+P` | Print Page / Save as PDF |
| `Ctrl+Shift+S` | Save Page As |
| `Ctrl+U` | View Page Source |
| `Shift+Esc` | Task Manager & Memory Monitor |
| `Ctrl+R` / `F5` | Reload Active Pane |
| `Alt+Left` / `Alt+Right` | Back / Forward |
| `Ctrl+1..9` | Switch to Tab 1..9 |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Next / Previous Tab |
| `Alt+1..9` / `Ctrl+Alt+Arrows` | Switch Spaces |
| `Ctrl++` / `Ctrl+-` / `Ctrl+0` | Zoom In / Out / Reset |
| `Ctrl+H` / `Ctrl+J` / `Ctrl+,` | History / Downloads / Settings |
| `F11` / `F12` | Fullscreen / Developer Tools |
| `Esc` | Exit Zapper / Close Find Bar / Exit Reader / Exit Fullscreen |

---

## Rebuilding from Source

Version **1.4.3** automatically falls back to HTTP once when HTTPS-Only upgrades fail on download links, keeps HTTPS-Only bypasses intact across download redirects without showing the "Secure connection unavailable" page, moves download details/controls to a top-right popover anchored to the Downloads toolbar button, surfaces available GitHub release updates on startup and on the New Tab page, throttles download/ad-block UI updates and background JSON persistence to prevent UI freezes, improves WebView2 browser/render process-failure recovery, optimizes omnibox history filtering, releases the native ad-block mutex during filter compilation/teardown, and fixes non-Visual element click crashes, neutral security icons for local/blank tabs, and stale startup download states.

Version **1.4.2** suppresses the false `ERR_CONNECTION_ABORTED` error page when opening direct file download links in a tab and restores the clean page/tab state after download handoff.

Version **1.4.1** connects user-initiated popups to their opener in the same Space and profile. Popups open as tabs; requested popup window sizes and positions are not applied. Camera and microphone requests can prompt after asynchronous call setup only in the foreground pane at the requesting origin. Capture still requires an explicit permission decision. Background requests remain blocked. WebRTC IP protection uses the public interface when no valid proxy is configured and blocks non-proxied UDP with a valid proxy.

Source and releases: [Jinzaaaaaaaaa/browser](https://github.com/Jinzaaaaaaaaa/browser). Local browser data and generated packages are excluded from source control. These changes have local regression coverage; live Facebook calling still needs account/device verification.

Requires **.NET 10 SDK** (`dotnet`), Cargo with the `x86_64-pc-windows-gnu` Rust target, and a MinGW-w64 GNU linker/compiler available on `PATH`. The native ad blocker builds from its own directory so Cargo applies its checked-in target and linker flags.

```powershell
cd "C:\Search Browser"
.\build.ps1                         # Builds, tests, and publishes a self-contained bundle to dist
.\build.ps1 -SelfContained -OutputDirectory 'dist\portable' # Bundled .NET runtime
.\build.ps1 -Slim -OutputDirectory 'dist\slim'             # Uses an installed .NET runtime
.\build.ps1 -Clean                  # Removes existing dist before publishing
.\build.ps1 -PackageRelease            # Builds Desktop + Android APK release artifacts into dist\release\
.\build.ps1 -PackageMobile             # Builds and packages Xer-Android-<version>.apk + .sha256 only
.\build.ps1 -CreateShortcuts           # Also refreshes project, Start Menu, and Desktop shortcuts
.\build.ps1 -RegisterAppPaths       # Also registers HKCU App Paths entries
```

The default output is self-contained regardless of the installed runtimes. `-Slim` and `-FrameworkDependent` produce the same smaller package and require a discoverable **.NET 10 Windows Desktop Runtime** on the target machine. `-SelfContained` cannot be combined with either option. WebView2 Runtime is required for both packages.

The example builds measured **148.71 MB** for portable and **9.26 MB** for slim on this machine; sizes may vary by build. `-OutputDirectory` accepts `dist` or a directory inside it. Existing output is preserved unless `-Clean` is passed; old files may remain without it. `-Clean` removes the selected output directory, including its contents. Shortcut creation and registry changes are opt-in. The build sets `DOTNET_ROOT` only for its own process when needed; it never changes the user's persistent environment.
