# Portable Backup and Recovery Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make browser backups portable and recover settings, Spaces, tabs, and bookmarks without silently losing current data.

**Architecture:** Add a versioned passphrase-encrypted backup envelope, retain import support for existing DPAPI and legacy JSON files, and include bookmarks plus active Space in new backups. Add compressed, bounded local snapshots for settings, session, and bookmarks; require a valid recovery point before restoring imported data.

**Tech Stack:** C# 14, .NET 10 WPF, `System.Security.Cryptography`, `System.IO.Compression`, xUnit.

**Spec:** `docs/superpowers/specs/2026-11-26-encrypted-sync-and-recovery-design.md`

## Global Constraints

- Encrypt backups inside Search Browser with a passphrase before writing them.
- New backups include settings, Spaces/tabs, bookmarks, active Space, schema version, and export time.
- Keep import support for current DPAPI backups and legacy JSON safeguards.
- Exclude history, downloads, WebView2 profiles, cookies, extensions, and the password vault.
- Keep at most 6 snapshots per data file and 32 MB total under `Data\Recovery`.
- Never apply a restore until its full payload validates and current data has a recovery point.
- Do not commit changes unless the user explicitly asks.

## Review Focus

- Wrong passphrase, modified tag, truncated envelope, or unsupported version: reject without exposing plaintext or changing files; test each case in `PortableBackupCodecTests`.
- Missing bookmark field in old backups: preserve existing bookmarks; pin this in `BrowserImportServiceTests`.
- Malformed imported Space, tab URL, or profile ID: sanitize or reject before restore; extend `BrowserImportServiceTests`.
- Snapshot quota or write failure before restore: abort restore and keep local files; test through `LocalRecoveryServiceTests`.
- Repeated session saves: throttle snapshots and enforce rotation/size caps; test using an injected `TimeProvider`.

---

### Task 1: Versioned portable encryption envelope

**Files:**
- Create: `src/SearchBrowser/Services/PortableBackupCodec.cs`
- Test: `tests/SearchBrowser.Tests/PortableBackupCodecTests.cs`

**Interfaces:**
- Produces: `PortableBackupCodec.Encode(SearchBackupBundle bundle, string passphrase) -> byte[]`, `Decode(ReadOnlySpan<byte> envelope, string passphrase) -> SearchBackupBundle`, and `GetFingerprint(SearchBackupBundle bundle) -> string`. Fingerprint canonical JSON with ordinally sorted dictionaries; exclude `ExportedUtc` and `AppVersion` so identical browser state has the same fingerprint.
- Envelope: header `SEARCHBACKUP\0\x02`, PBKDF2-HMAC-SHA256 with 600,000 iterations and a 32-byte key, random 16-byte salt, random 12-byte AES-GCM nonce, and 16-byte authentication tag. Authenticate the fixed header and parameters as associated data.
- Require passphrases of at least 12 characters. Reject envelopes larger than 32 MiB, unsupported parameters, invalid lengths, wrong passphrases, and authentication failures. Zero plaintext and derived key buffers after use.

- [x] **Step 1: Write failing tests** for round-trip and stable fingerprint, passphrase length bounds, wrong passphrase, single-byte tampering, truncation, unsupported version, and oversize input.
- [x] **Step 2: Run** `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test tests/SearchBrowser.Tests/SearchBrowser.Tests.csproj --filter FullyQualifiedName~PortableBackupCodecTests`; verify the new tests fail before implementation.
- [x] **Step 3: Implement** the versioned bundle codec using the static `Rfc2898DeriveBytes.Pbkdf2` API and `AesGcm`.
- [x] **Step 4: Re-run** the focused test command; verify all envelope tests pass.

### Task 2: Portable backup payload and legacy migration

**Files:**
- Modify: `src/SearchBrowser/Models/SearchBackupBundle.cs`
- Modify: `src/SearchBrowser/Services/BrowserImportService.cs`
- Modify: `tests/SearchBrowser.Tests/BrowserImportServiceTests.cs`

**Interfaces:**
- Consumes: `PortableBackupCodec.Encode`, `Decode`, and `GetFingerprint` from Task 1.
- Produces: `ExportBackup(string filePath, AppSettings settings, SessionState session, IEnumerable<BookmarkItem> bookmarks, string passphrase)`, `ImportBackup(string filePath, string? passphrase = null)`, and `RequiresPassphrase(string filePath) -> bool` for UI format detection.
- Add nullable `Bookmarks` to distinguish old backups with no bookmark field from new backups with an intentionally empty list. Add `ActiveSpaceId` and a bundle schema version.
- Import the v2 envelope, the existing DPAPI v1 envelope, and legacy plaintext JSON. Only v2 uses the passphrase.

- [x] **Step 1: Write failing tests** for portable round-trip of settings, active Space, tabs, and bookmarks; passphrase-required detection; old DPAPI import; legacy JSON sanitization; and missing-bookmarks preservation.
- [x] **Step 2: Run** `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test tests/SearchBrowser.Tests/SearchBrowser.Tests.csproj --filter FullyQualifiedName~BrowserImportServiceTests`; verify new cases fail.
- [x] **Step 3: Implement** serialization, v2 export/import, bookmark validation, and backward-compatible v1/plaintext dispatch.
- [x] **Step 4: Re-run** the focused test command; verify all backup migration cases pass. (Combined codec/importer filter: 20/20.)

### Task 3: Bounded local recovery snapshots

**Files:**
- Create: `src/SearchBrowser/Models/RecoverySnapshot.cs`
- Create: `src/SearchBrowser/Services/LocalRecoveryService.cs`
- Modify: `src/SearchBrowser/Services/StorageService.cs`
- Test: `tests/SearchBrowser.Tests/LocalRecoveryServiceTests.cs`
- Test: `tests/SearchBrowser.Tests/StorageServiceTests.cs`

**Interfaces:**
- Produces: `LocalRecoveryService(string dataDirectory)`, `ListSnapshots()`, `Capture(RecoveryDataKind kind, bool force = false)`, and `Restore(RecoverySnapshot snapshot)`. Resolve source and destination paths internally from the category allowlist.
- Snapshot only `settings.json`, `session.json`, and `bookmarks.json`; compress with GZip under `Data\Recovery`.
- Capture at most once per category per 10 minutes during ordinary saves; force capture before restore. Retain at most 6 per category and 32 MiB total, evicting oldest snapshots first.
- Make `TimeProvider` injectable for deterministic throttle tests. Accept only enum categories and generated snapshot IDs; never accept caller-supplied source or destination paths from UI or serialized data.

- [x] **Step 1: Write failing tests** for compressed round-trip, ordinary-save throttling, forced capture, rotation, aggregate cap, invalid snapshot ID, and restore preserving a pre-restore snapshot.
- [x] **Step 2: Run** `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test tests/SearchBrowser.Tests/SearchBrowser.Tests.csproj --filter FullyQualifiedName~LocalRecoveryServiceTests`; verify new cases fail.
- [x] **Step 3: Implement** the recovery service and hook `StorageService.SaveJsonAtomic` before replacing eligible files. Keep ordinary save behavior if snapshot capture fails, but make explicit restore fail closed.
- [x] **Step 4: Re-run** recovery and storage tests; verify existing session/settings round-trips still pass. (Focused recovery/storage filter: 12/12.)

### Task 4: Backup and recovery UI with safe live restore

**Files:**
- Create: `src/SearchBrowser/Views/BackupPassphraseWindow.xaml`
- Create: `src/SearchBrowser/Views/BackupPassphraseWindow.xaml.cs`
- Modify: `src/SearchBrowser/Views/SettingsHistoryWindow.xaml`
- Modify: `src/SearchBrowser/Views/SettingsHistoryWindow.xaml.cs`
- Modify: `src/SearchBrowser/Views/MainWindow.Workspace.cs`
- Modify: `src/SearchBrowser/App.xaml.cs`

**Interfaces:**
- Consumes: portable bundle APIs from Task 2 and recovery APIs from Task 3.
- Before restore, validate/decrypt completely, display what will be replaced, then require explicit confirmation. Create required recovery points before raising `RestoreBackupRequested`.
- Apply settings, Spaces, active Space, and bookmarks through the existing host event path. For old backups with no bookmark field, leave current bookmarks unchanged.
- Show local recovery snapshots by category and timestamp; restore selected item only after confirmation, then reload the live app state.
- Clear password-box contents when the dialog closes. Do not log passphrases or plaintext payloads.

- [x] **Step 1: Confirm** Task 2 and Task 3 tests cover malformed imports, missing-bookmark preservation, and fail-closed restore. Keep cancellation before the apply event in the UI handler.
- [x] **Step 2: Run** the focused backup/recovery tests; verify validation and recovery preflight pass before UI integration. (33/33 focused tests pass.)
- [x] **Step 3: Implement** the passphrase dialog, portable export/import prompts, recovery picker, and live state refresh.
- [x] **Step 4: Build** `SearchBrowser.sln`; verify the new WPF XAML compiles and existing event flows remain connected. (Release build: 0 warnings, 0 errors.)

### Task 5: User-facing backup guidance and final verification

**Files:**
- Modify: `README.md`
- Verify: `SearchBrowser.sln` and `tests/SearchBrowser.Tests/SearchBrowser.Tests.csproj`

- [x] **Step 1: Update** README to explain portable passphrase backups, legacy DPAPI import, included data, and exclusions.
- [x] **Step 2: Run** `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test tests/SearchBrowser.Tests/SearchBrowser.Tests.csproj`. (222/222 passed.)
- [x] **Step 3: Build** `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" build SearchBrowser.sln -c Release`. (0 warnings, 0 errors.)
- [x] **Step 4: Review** each edited file and the build output for unintended data paths, plaintext logging, and compile warnings introduced by this work. (Recovery snapshots remain local; passphrases are not logged; reviewed sync/apply failure paths.)
