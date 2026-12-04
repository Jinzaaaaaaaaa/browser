# Android tab switcher simplification

## Scope and changed files

- `src/Xer.Mobile/TabsSpacesPage.xaml`: removed Space chips, Add Space, result-count row, list details, layout toggle, and bottom overflow. Retained compact normal/private selector, search, real cached previews, favicons, titles, selected outline, 48 dp close actions, and one centered bottom new-tab button. The bottom action occupies a separate auto-sized row above existing safe insets; it does not overlay the grid.
- `src/Xer.Mobile/TabsSpacesPage.xaml.cs`: filters the current stable Space ID and selected mode before local title/URL search. Counts use that Space. Keeps card instances across search changes; clears old-scope cards and query when Space changes. Refreshes on the UI thread. Guards tab activation, close, and delayed context actions against stale scope. Returning to the browser cannot restore an origin tab in another Space. Keeps cached image decoding and private-preview suppression. Portrait always uses two preview columns; landscape can use two to four. The old `xer.mobile.tabs.grid` preference is ignored without changing unrelated preferences.
- `src/Xer.Mobile/Services/MobileBrowsingPolicies.cs`: private mode no longer bypasses Space filtering when current-Space scope is requested.
- `src/Xer.Mobile/MainPage.xaml.cs`: moved Space selection/create/rename/delete access into the existing browser menu. Inspection found no separate existing mobile Space-management destination; removing the old controls without this move would strand that functionality. Existing unrelated working-tree edits were preserved.
- `tests/SearchBrowser.Tests/MobileBrowsingTests.cs`: added Space/mode/search isolation, Personal three / Work two counts, and renamed custom-Space JSON restoration coverage.
- `tests/SearchBrowser.Tests/MobileTabChromeTests.cs`: verifies removed controls, retained previews, close/context actions and centered bottom action.

No desktop source was edited by this task. Existing unrelated desktop, settings, updater and history/download changes remain in the working tree.

## State and privacy

Private tabs already carry Space IDs and use the existing in-memory private-ID set. Private screenshots and favicons remain suppressed. No persistence or WebView lifecycle code changed. Tab creation uses the existing current-Space service and selected mode. Activation and close use stable tab IDs. The existing close policy creates a normal New Tab when the Space loses its final tab, or selects an existing neighbor within that same Space. It never selects another Space. This policy was inspected, not exercised on Android.

## Android build

`dotnet build src/Xer.Mobile/Xer.Mobile.csproj -c Debug --no-restore`

Passed: 0 warnings, 0 errors. SDK executable: `%LOCALAPPDATA%/Microsoft/dotnet/dotnet.exe`.
Build log: `outputs-tab-switcher-build.log`.
APK: `src/Xer.Mobile/bin/Debug/net10.0-android/com.xer.browser-Signed.apk` (development build; not published or installed).

## Tests

`dotnet test tests/SearchBrowser.Tests/SearchBrowser.Tests.csproj --no-restore --filter FullyQualifiedName~Mobile`

Passed: 56; failed: 0; skipped: 0. These are host-side mobile policy and source/XAML regression tests, not Android instrumentation tests.
Test log: `outputs-tab-switcher-tests.log`.

## Acceptance evidence and remaining checks

Automated coverage proves Space/mode filtering, case-insensitive title/URL search, result order, Personal three / Work two filtering, stable custom identity through rename/serialization, removed switcher controls, centered bottom action, and preserved preview bindings. Source inspection confirms current-Space tab creation, stable-ID action guards, final-tab same-Space fallback, private-preview suppression, legacy preference removal, and external Space-management access.

No Android device was connected (`adb devices` returned an empty list). Android emulator binaries are absent from the installed SDK. Before/after app screenshots could not be captured. User-supplied images are design references, not runtime evidence.

The following remain unverified on Android: actual webpage thumbnail rendering, activation/close/new-tab interactions, external Space refresh while open, restored sessions end to end, system Back and accessibility gestures, small screens, landscape, large text, light/dark appearance, gesture navigation, three-button navigation, and access to the final grid row. Compilation and host tests do not establish these visual or runtime acceptance criteria.

## Session skill check

Ponytail installed package 5.3.3 matches the official latest release: https://github.com/DietrichGebert/ponytail/releases/tag/v5.3.3 . Caveman official latest is 5.1.0: https://github.com/JuliusBrussee/caveman/releases/tag/v5.1.0 . The local Caveman skill lacks version metadata, so an exact installed/latest comparison could not be completed. No skills were updated.
