# Provider-Neutral Folder Sync Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Sync encrypted browser state through a user-selected folder handled by an existing cloud sync client.

**Architecture:** Search Browser stores a local-only sync configuration and a passphrase-protected snapshot in the selected folder. A manual sync state machine compares local and shared revisions, applies remote changes only after a recovery point, and asks the user to resolve divergent changes.

**Tech Stack:** C# 14, .NET 10 WPF, `System.Security.Cryptography`, local file system, xUnit.

**Spec:** `docs/superpowers/specs/2026-11-26-encrypted-sync-and-recovery-design.md`

**Dependency:** Complete `docs/superpowers/plans/2026-11-26-portable-backup-and-recovery.md` first. This plan consumes its versioned encryption service, bundle, and local recovery API.

## Global Constraints

- Sync is opt-in and runs only through the user-selected folder; no cloud APIs, provider credentials, or network requests.
- Encrypt payload before writing it to the provider folder.
- Sync settings, Spaces/tabs, bookmarks, and active Space only.
- Exclude history, downloads, WebView2 profiles, cookies, extensions, and the password vault.
- First sync and divergent revisions require an explicit user choice; never silently overwrite either side.
- Save a local recovery point before applying shared state.
- Treat provider synchronization as eventual; tell the user to wait for the provider client to show “up to date” and sync one device at a time.

## Review Focus

- Empty shared folder: require explicit publish-local choice; test first-run assessment.
- Wrong passphrase or partial provider write: preserve local and shared files; test failed decrypt and corrupt file cases.
- Local-only changes: publish atomically only if shared revision still matches the inspected revision; test stale-revision abort.
- Shared-only changes: return validated state for explicit apply after recovery capture; test no live state changes inside the service.
- Divergent changes: stop before writes and offer keep-device/use-shared; test both resolution choices and verify local state is recoverable before applying shared state.

---

### Task 1: Sync state model and service

**Files:**
- Create: `src/SearchBrowser/Models/BrowserSyncConfig.cs`
- Create: `src/SearchBrowser/Models/BrowserSyncResult.cs`
- Create: `src/SearchBrowser/Services/BrowserSyncService.cs`
- Modify: `src/SearchBrowser/Services/StorageService.cs`
- Test: `tests/SearchBrowser.Tests/BrowserSyncServiceTests.cs`

**Interfaces:**
- Consumes: `SearchBackupBundle`, `PortableBackupCodec`, and `LocalRecoveryService` from the portable backup/recovery plan.
- Produces: `BrowserSyncService(StorageService storage)`, `Configure(string folderPath, bool rememberPassphrase, string? passphrase)`, `Inspect(SearchBackupBundle local, string passphrase) -> BrowserSyncResult`, `Resolve(BrowserSyncResolution resolution, SearchBackupBundle local, string passphrase, string? expectedSharedFingerprint) -> BrowserSyncResult`, and `CompleteSharedApply(string fingerprint)`.
- `BrowserSyncResult` contains `BrowserSyncStatus Status`, nullable `string SharedFingerprint`, nullable `SearchBackupBundle SharedBundle`, and nullable `string Error`.
- `Inspect` has no side effects. `Resolve(PublishLocal, ...)` re-reads and verifies the inspected shared fingerprint before atomic publish. `Resolve(UseShared, ...)` returns a validated bundle but does not mutate app state or record a completed sync. Call `CompleteSharedApply` only after the host successfully applies that bundle.
- Store `BrowserSyncConfig` locally at `Data\sync-config.json`; it contains selected folder, last shared hash, and an optional DPAPI-protected passphrase. Never include this config in the shared bundle.
- Use one canonical `SearchBrowser.sync` file with v2 encryption. Write through a unique temp file and atomic move. Re-read the shared hash immediately before publish and abort if it changed.
- Result statuses: `FirstSyncChoiceRequired`, `NoChange`, `PublishLocal`, `ApplyShared`, `ConflictChoiceRequired`, and `Failed`. Return `RemoteBundle` only after complete decrypt and validation.
- Resolution values: `PublishLocal` and `UseShared`. `UseShared` returns a bundle to the UI; it does not mutate live app state.

- [x] **Step 1: Write failing tests** for first sync, no change, local-only publish, shared-only apply plus explicit completion, divergent choice, stale shared hash, malformed envelope, and failed write preserving local data.
- [x] **Step 2: Run** `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test tests/SearchBrowser.Tests/SearchBrowser.Tests.csproj --filter FullyQualifiedName~BrowserSyncServiceTests`; verify new tests fail.
- [x] **Step 3: Implement** local sync config, revision/hash assessment, conflict resolution, and atomic encrypted file writes.
- [x] **Step 4: Re-run** the focused sync tests; verify every state transition passes. (13/13.)

### Task 2: Sync setup and conflict UI

**Files:**
- Modify: `src/SearchBrowser/Views/SettingsHistoryWindow.xaml`
- Modify: `src/SearchBrowser/Views/SettingsHistoryWindow.xaml.cs`
- Modify: `src/SearchBrowser/Views/MainWindow.Workspace.cs`
- Reuse: `src/SearchBrowser/Views/BackupPassphraseWindow.xaml` and `.xaml.cs`

**Interfaces:**
- Consumes: `BrowserSyncService.Inspect`, `Resolve`, and `CompleteSharedApply` from Task 1; backup/recovery apply event from the portable backup/recovery plan.
- Add folder selection, passphrase entry, optional `Remember on this PC`, `Sync now`, last-sync status, and conflict-choice prompts.
- On `ApplyShared`, create and confirm local recovery points before raising the existing restore/apply event. On cancel or snapshot failure, do not change live state.
- Explain that cloud transfer comes from the selected provider’s desktop app and that Search Browser does not contact the provider. Warn users to sync one device at a time.

- [x] **Step 1: Add a focused integration test** for `UseShared` requiring recovery capture before the restore event.
- [x] **Step 2: Run** the focused sync test; verify it fails before integration.
- [x] **Step 3: Implement** folder selection, passphrase flow, first-run/conflict prompts, and status updates.
- [x] **Step 4: Build** `SearchBrowser.sln`; verify XAML and event handlers compile. (Release build: 0 warnings, 0 errors.)

### Task 3: Documentation and final verification

**Files:**
- Modify: `README.md`
- Verify: `SearchBrowser.sln` and `tests/SearchBrowser.Tests/SearchBrowser.Tests.csproj`

- [x] **Step 1: Document** provider-neutral setup, free-provider folder usage, passphrase recovery limits, synced data, exclusions, and one-device-at-a-time behavior.
- [x] **Step 2: Run** `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test tests/SearchBrowser.Tests/SearchBrowser.Tests.csproj`. (222/222 passed.)
- [x] **Step 3: Build** `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" build SearchBrowser.sln -c Release`. (0 warnings, 0 errors.)
- [x] **Step 4: Review** each edited file and the build output for provider network calls, cloud credentials, and unsafe overwrite paths. (No provider calls or credentials; folder paths reject reparse points; one low-priority config-reporting issue deferred.)
