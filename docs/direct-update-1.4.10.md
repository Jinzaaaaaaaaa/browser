# Xer v1.4.10 — direct update action

## Changes

- Desktop update banner, new-tab notice and Settings update action now say **Update**. They invoke the updater rather than opening a release webpage.
- Existing compatible setup executables are reused. Otherwise, the official versioned GitHub installer is downloaded, size-bounded and checked against the release asset's SHA-256 digest before execution. Missing or invalid verification metadata produces an error while keeping Xer open.
- The installer runs from a separate cache location. Download and launch states disable the clicked action; failures restore it. Session/settings writes complete before shutdown is requested.
- In-place updates target the running copy's application directory. They preserve the actual data directory and unrelated files, back up overwritten files, and roll back when copying fails. Failed rollback retains its recovery backup. In-place mode does not recreate shortcuts, change registration, or expose the installer's uninstall action.
- Installers older than v1.4.10 are not used for this in-place update route because they cannot honor its application/data directory arguments.
- Android's notice now says **Update** and immediately starts the existing native APK update flow on its Updates page. Existing mobile-data confirmation, APK signature/package/version/architecture checks and Android installation confirmation remain in place.
- Desktop, Core, installer and Android versions are v1.4.10. Android versionCode is 150.

The previous desktop chrome/flyout/drag patch remains included. No release was published, no running installation was replaced, and no user data was migrated by this build task.

## Verification

- Full test project against final source: 395 passed, zero failed/skipped. Focused release/update/UI checks also passed (11 tests).
- Regression coverage includes official installer URL/digest selection, digest parsing, actual downloaded-byte verification and failed-file cleanup, portable profile/unrelated-file preservation, rollback after a locked-file failure, and the WPF new-tab Update action/busy state.
- Windows x64 self-contained application and installer published successfully.
- Android Release APK published successfully for arm64-v8a and x86_64, including both native ad-block libraries.
- Android APK signature verification passed. Its signing certificate matches the prior v1.4.9 APK (the existing Android debug certificate); no signing identity was changed. Manifest reports `com.xer.browser`, versionName `1.4.10`, versionCode `150`, minimum Android API 26.
- Desktop ZIP contents were compared with the published assembly. Release artifacts have SHA-256 sidecars.
- No real installer execution, live upgrade, Android device installation, or store publication was performed. The updater's download tests use a controlled HTTP handler and non-executable fixture bytes; they do not claim an end-to-end installed upgrade.

## Artifacts

- `dist/Update-1.4.10/desktop/Xer.exe` — unpacked Windows application; keep its directory together.
- `dist/Update-1.4.10/release/SearchBrowser-win-x64.zip` — portable Windows package.
- `dist/Update-1.4.10/release/SearchBrowserSetup.exe` — self-contained Windows installer.
- `dist/Update-1.4.10/release/Xer-Android-1.4.10.apk` — signed Android package.
- `tests/SearchBrowser.Tests/TestResults/direct-update-1.4.10.trx` — complete suite evidence.

Direct updates still require a published compatible release. Building these files locally does not make v1.4.10 appear in existing users' update feeds. The old v1.4.7 executable shown in the supplied screenshot keeps its original behavior until replaced with the new build.

## Files changed for this follow-up

`AppUpdateService.cs`; `NewTabView.xaml.cs`; `BrowserPaneHost.cs`; `MainWindow.xaml.cs`; `MainWindow.Workspace.cs`; `SettingsHistoryWindow.xaml.cs`; installer `App.xaml.cs`, `MainWindow.xaml.cs`, `InstallerEngine.cs`, new `PortableUpdateFiles.cs`; Android `MainPage.xaml`, `MainPage.xaml.cs`, `SettingsPage.xaml.cs`; the four project/version definitions and `PlatformSecurity.cs`; `DirectUpdateTests.cs`, `ReleaseVersionTests.cs`, `DesktopSurfaceTests.cs`, and the test project link to the portable file-update helper.

Reference: [GitHub release asset API and digest metadata](https://docs.github.com/en/rest/releases/assets#get-a-release-asset).
