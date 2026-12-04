# Xer desktop corrective patch — 5 December 2026

## Result and scope

The desktop patch adds shared custom auxiliary-window chrome, monochrome row and switch templates, safe vector file-type icons, corrected Downloads popup placement, and native file-drag lifecycle handling. Customize toolbar now has visibility switches, reorder grips, keyboard-accessible arrow buttons, a live preview, and the existing transactional persistence path.

The self-contained Windows x64 build is in `dist/desktop-corrective-20261205/Xer.exe`. Keep the whole output directory together. The previously installed distribution was not overwritten. No commit, push, release upload, installation, browser-profile migration, telemetry, or new dependency was introduced.

**Acceptance is not fully closed:** the intermittent owner-minimize report could not be reproduced or assigned a confirmed cause. Physical multi-DPI, Windows high-contrast, and Android-device verification remain outstanding. Passing compilation is not used as evidence for those checks.

## Root-cause investigation

### Auxiliary chrome and owner state

History, Downloads, and Customize toolbar were ordinary owned, modeless WPF windows retaining default native captions and taskbar behavior. Their content also contained headings and dismissal controls. This directly explains the duplicate chrome.

The existing dismissal handlers called the child window's `Close()`. Inspection covered management-window construction, `Owner`, main-window `WndProc`, `Closing`, `StateChanged`, `LocationChanged`, `Deactivated`, transient-overlay dismissal, and explicit minimize handlers. No child-to-owner minimize command or owner-state mutation was found. The main native hook handles horizontal wheel input, not close/minimize system commands.

The new shared host uses `WindowStyle.None`, `ShowInTaskbar=false`, resize-only `WindowChrome`, one custom header, and a surface-local X. Escape and closing respect native drag state. It does not force the owner's state back to Normal/Maximized. Focus restoration checks owner activation instead of activating another application over the user's work. Window size is bounded to monitor work area using actual DPI.

Actual MainWindow harness tests opened and dismissed each surface 30 times in restored mode and 30 times maximized: **180 total cycles**, alternating custom X and Escape. They assert successful dismissal, unchanged active-tab object and window state, and zero owner `Closing`/unexpected `StateChanged` events. These passed. They establish current behavior; they do not prove the original intermittent minimize cause.

### Downloads flyout placement

Confirmed cause: XAML retained `HorizontalOffset="-320"` and `VerticalOffset="6"` after code switched to custom right-aligned placement. WPF applies the target offsets before adding the custom placement point. The old horizontal shift therefore remained, and vertical spacing was applied twice in different units.

The patch removes stale offsets, uses the rendered visible Downloads button (or visible main-menu fallback), applies one DPI-converted six-DIP gap, clamps against browser/monitor bounds, and explicitly repositions after layout, movement, size, state, and DPI changes. Geometry checks passed after movement, resize, reorder, and hiding Downloads. Popup state remains independent of transfer state.

References: [WPF placement documentation](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/controls/popup-placement-behavior), [WPF owning implementation](https://source.dot.net/PresentationFramework/System/Windows/Controls/Primitives/Popup.cs.html).

### Native file dragging

The original implementation already used `DataFormats.FileDrop` and Copy-only effects. The installed WPF WebView2 host already set `AllowExternalDrop=true`; neither a missing CF_HDROP payload nor disabled external drops explains the source defect.

The source lacked explicit mouse capture while crossing the drag threshold, allowed ListBox selection/capture to compete, and kept the popup row/visual as the drag source. Its popup stayed over website destinations. The corrective lifecycle captures eligible non-action row presses, suppresses competing selection capture, validates the manager's final completed path again, and starts OLE drag from a stable Window. After native `QueryContinueDrag` begins, the popup visual closes while the native source remains alive. Preparation, lost capture, unload, cancellation, exceptions, and completion clear state and release capture. Buttons do not enter the file-drag preparation path.

Uninstrumented baseline attempts delivered no files. After the patch, actual native-loop events and page receipts show successful transfers. The evidence supports the repaired capture/source/popup lifecycle together; it does not isolate one of those changes as the sole cause of every earlier failed attempt. No JavaScript drop simulation, path injection, automatic upload, or site-specific workaround was added.

## Modified files

Paths below are relative to the repository root.

| Files | Change |
| --- | --- |
| `src/SearchBrowser/Helpers/DesktopSurfaceHost.cs` | Shared custom header, local dismissal, ownership-friendly focus, high-contrast resource overrides, DPI/work-area size limits. |
| `src/SearchBrowser/Services/Win32WindowHelper.cs` | Native monitor work-area query. |
| `src/SearchBrowser/Controls/SurfaceIcon.cs` | Frozen vector geometry and safe extension-based file icons; document fallback. |
| `src/SearchBrowser/Themes/SharedStyles.xaml` | Surface row, focus and switch templates; shared monochrome text selection. |
| `src/SearchBrowser/Views/HistoryWindow.xaml`, `.xaml.cs` | Custom host, compact aligned rows, group headings outside selection, themed actions and readable metadata. |
| `src/SearchBrowser/Views/DownloadsWindow.xaml`, `.xaml.cs` | Custom host, full-width search, compact filters/actions and shared rows. |
| `src/SearchBrowser/Controls/DownloadRow.xaml`, `.xaml.cs` | Shared file/action vectors, compact metadata, threshold/capture and native-drag lifecycle. |
| `src/SearchBrowser/Services/DesktopDownloadActions.cs` | Authoritative native file-drop DataObject, Copy-only operation and finally cleanup. |
| `src/SearchBrowser/Views/MainWindow.xaml`, `.xaml.cs` | Actual-trigger popup anchoring, reanchoring, work-area clamp and drag-safe popup lifetime. |
| `src/SearchBrowser/Views/ToolbarCustomizationWindow.cs` | Switches, lock explanation, icon preview, compact reorder controls, retained save/failure/reset behavior. |
| `tests/SearchBrowser.Tests/DesktopSurfaceTests.cs` | Custom surfaces, owner dismissal, toolbar preview/save failure, file icons and dark/light text contrast. |
| `tests/SearchBrowser.Tests/DesktopDownloadActionsTests.cs` | Actual native file-drop payload and eligibility. |
| `tests/SearchBrowser.Tests/DesktopHistoryPolicyTests.cs` | 1,009- and 10,000-visit identity, ordering, search and empty-result checks. |
| `tools/SearchBrowser.BenchHarness/DesktopManagementEvaluator.cs` | Isolated desktop lifecycle/geometry checks, local native drop page, SHA-256 receipts and bounded fixture-only drag instrumentation. |
| `docs/desktop-corrective-2026-12-05.md` | This report. |

Pre-existing untracked `PRODUCT.md` and the mobile plan were preserved. Shared Core, Android source, privacy policy, download-manager storage, extensions, Spaces and browser-data schemas were not changed.

## Build and automated checks

- Desktop Release build: passed, zero warnings/errors.
- Windows x64 self-contained publish: passed.
- Entire desktop test project: **388 passed, zero failed/skipped**. Evidence: `tests/SearchBrowser.Tests/TestResults/desktop-corrective-final.trx`.
- Android `net10.0-android` Debug build: passed, zero warnings/errors. This is compilation, not a device test.
- Actual WPF/MainWindow harness: passed. Evidence: `outputs/desktop-corrective-verified/desktop-management-smoke.json`.
- Large history policy tests: 1,009 and 10,000 visits passed. Render captures use small deterministic fixtures; a large-list interactive performance benchmark was not run.
- Dark/light placeholder and row metadata contrast checks: at least 4.5:1 across the tested theme tokens. An existing muted color measured 4.38:1 on selection and 3.45:1 on hover; affected History metadata now uses the secondary text brush. Search fields use card backgrounds to preserve placeholder contrast.
- OCR delegation preview/rules and a source review covered native lifetime, ownership, persistence and XAML changes. OCR does not select XAML automatically; it was inspected separately. No independent completed final reviewer pass is claimed.

## Actual file-drop checks

The isolated harness uses the real browser MainWindow, WPF WebView2 and installed WebView2 Runtime `158.0.4370.45`. Test files are generated locally; the receipt page does not upload them.

| Source / destination | Result |
| --- | --- |
| Flyout to same-window webpage, `.md`, `.png`, `.zip` | Passed: DataTransfer.files names, sizes and SHA-256 content matched originals. |
| Full Downloads to same-window webpage, `.md`, `.png`, `.zip` | Passed with matching names, sizes and SHA-256 content. |
| Full Downloads to native HTML file input, `.md` | Passed: actual input selection and matching SHA-256 receipt. |
| 1 MiB binary fixture to webpage | Passed with matching SHA-256 content. |
| Repeated successful drags | Passed in the same running browser. |
| Escape/rejected-target attempts | Native-loop evidence includes Escape and None-effect attempts followed by cleanup and successful subsequent drags. |
| Explorer and chat attachment reception | User explicitly reported “they receive it.” This is user verification, not an independently captured automated cross-process receipt. No sent chat message is claimed. |
| Explorer-to-same-page control | Attempted; the automation tool rejected the destination because it belonged to another process. Not counted as passed. |
| Source integrity after tests | All four generated source files still existed and matched their original receipt hashes. |

Evidence: `outputs/desktop-corrective-final/desktop-native-drop-results.json`, `desktop-native-drag-events.json`, `source-file-integrity.json`, and `user-native-drop-confirmation.png`. Events and filenames concern only generated fixtures. Production has no added drag telemetry.

## Acceptance gaps and limits

- The intermittent owner-minimize cause remains unconfirmed despite inspection and 180 passing post-patch dismissal cycles. No owner-state-reset workaround was added.
- Actual popup geometry was verified at the available scale (1.0). Physical 125%, 150%, 200% and mixed-DPI monitors were not tested. DPI-aware code is not equivalent to those hardware checks.
- High-contrast resource handling exists, and dark/light color contrast tests pass. Real Windows high-contrast, screen-reader operation, and full light-mode visual interaction were not manually exercised.
- Toolbar save success/failure, order, preview, cross-window synchronization and storage reload were checked. A complete installed-browser shutdown/restart with the user's profile was deliberately not performed.
- User data were excluded from fixture testing. This preserves the profile but does not constitute an exhaustive live audit of all privacy, extension and Space behavior.
- Android source was untouched and its build passed. No physical Android runtime was tested.
- No automated proof is claimed for every entry point, interrupted-transfer retry server behavior, action-button click/drag combination, full keyboard-focus route, or separate-browser-window upload. Actual transfer actions retain their existing state/handler checks.

## Before and after

These are actual application captures, not proposed mockups. WPF surface images show rendered controls; the native baseline capture includes the OS caption.

Before — redundant native caption and content Close:

![Baseline Downloads](../outputs/desktop-corrective-before/native-downloads-window.jpg)

Before — detached flyout:

![Baseline flyout](../outputs/desktop-corrective-before/native-flyout.jpg)

After — shared custom Downloads surface:

![Corrected Downloads](../outputs/desktop-corrective-verified/desktop-downloads-test-fixtures.png)

After — History:

![Corrected History](../outputs/desktop-corrective-verified/desktop-history-test-fixtures.png)

After — Customize toolbar:

![Corrected toolbar customization](../outputs/desktop-corrective-verified/desktop-customize-toolbar.png)

After — corrected flyout rendered from its actual popup:

![Corrected flyout](../outputs/desktop-corrective-verified/desktop-downloads-popup-test-fixtures.png)

User-supplied native file receipt:

![User file-drop receipt](../outputs/desktop-corrective-final/user-native-drop-confirmation.png)

## Separate approved skill update

The existing Caveman, Ultracave and Megacave voice-skill files in the two existing skill locations were refreshed from official `JuliusBrussee/caveman` tag `v5.1.0`, with matching SKILL.md hashes. Backups and staged official files are under `outputs/caveman-update-*`. This did not upgrade runtime hooks, unrelated Caveman helper skills, or change global activation settings. Updated voice skills are available on the next turn. Ponytail v5.3.3 already matched its latest release.
