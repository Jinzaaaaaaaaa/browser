# Encrypted Sync and Recovery Design

**Status:** Approved by user, 2026-11-26  
**Scope:** Provider-neutral device sync, portable backups, and bounded local recovery

## Context

Search Browser stores settings, session state, bookmarks, history, downloads, and the password vault as separate local files. The current `.searchbackup` contains settings and Spaces, uses Windows-user-bound DPAPI, and omits bookmarks. Session checkpoints overwrite `session.json`; there is no version history for recovery.

The user approved implementing sync and backup/recovery first, and chose a provider-neutral synced folder.

## Goals

- Sync browser data through a folder chosen by the user and already synchronized by a cloud provider.
- Encrypt data inside Search Browser before it enters that folder. Store no provider credentials in Search Browser.
- Make backups portable across Windows user profiles and devices with a user passphrase.
- Include bookmarks in backup and sync.
- Recover earlier local settings, session, and bookmarks after accidental or corrupt writes.
- Never silently replace divergent local and shared data.
- Bound local recovery storage and avoid copying WebView2 profiles.

## Non-goals

- Provider-specific OAuth, cloud APIs, accounts, or upload code.
- Syncing browsing history, download metadata, WebView2 profiles, cookies, extension files, or the DPAPI password vault.
- Merging two divergent full browser states automatically.
- Syncing the same live WebView2 profile between devices.

## Proposed design

### Shared encrypted state

Add an opt-in `Sync & Recovery` section under Settings → Import & Backup. The user selects a local folder and configures a passphrase. Search Browser reads and writes one versioned encrypted snapshot in that folder; OneDrive, Google Drive, Proton Drive, Dropbox, or another folder-sync client handles cloud transport.

The shared snapshot contains normalized settings, Spaces and tabs, bookmarks, schema version, export time, and revision metadata. It excludes machine-specific window bounds and all non-goal data above. The passphrase is never written to the shared folder. If the user chooses “remember on this PC,” store the passphrase only as a DPAPI-protected local secret; another device must receive the passphrase separately.

Use a versioned authenticated encryption envelope with a random salt and nonce. Format v2 uses PBKDF2-HMAC-SHA256 with 600,000 iterations, a 32-byte key, a random 16-byte salt, and AES-256-GCM with a random 12-byte nonce and 16-byte tag. A local .NET benchmark derived the key in 97 ms. Reject unsupported versions, oversized inputs, invalid payloads, wrong passphrases, and authentication failures without modifying local data. Keep import support for existing DPAPI `.searchbackup` files.

### Sync and conflicts

Sync runs only after the user configures the folder, through an explicit `Sync now` action. The app does not make network requests. Track the last shared revision locally.

- First sync asks whether to publish this device’s state or restore the existing shared state.
- If only the shared state changed since the last sync, show its timestamp and ask before applying it. Save a local recovery point first.
- If only this device changed, write a new snapshot atomically.
- If both sides changed, stop and offer `Keep this device` or `Use shared state`. Save a local recovery point before either action.
- Never resolve conflicts by silently choosing a side. Ignore temporary, malformed, or unauthenticated files.

### Portable backup and restore

Upgrade new exports to a passphrase-encrypted, versioned backup containing settings, Spaces/tabs, and bookmarks. Ask for the passphrase on export and import. Keep the existing DPAPI backup importer for backward compatibility. Do not include the password vault, history, downloads, or WebView2 profiles.

Before restoring or applying shared state, write an immediate local recovery point. Validate and decrypt the complete payload before changing any live state. If validation fails or the user cancels, leave local data untouched.

### Local recovery

Before replacing `session.json`, `settings.json`, or `bookmarks.json`, create compressed snapshots when content changed. Throttle frequent session snapshots, retain a small bounded set per file, and enforce a total storage cap. Also create an immediate snapshot before restore or sync apply. Store snapshots under `Data\Recovery`; never snapshot profiles, caches, or extensions.

Add a recovery picker under Settings → Import & Backup. It shows file category and timestamp, and restores only after explicit selection. Restoring a snapshot first preserves the current state as another recovery point.

## Data safety and compatibility

- Never overwrite local data during initial setup or conflict resolution without an explicit user choice.
- Preserve current settings, Spaces, and bookmarks in local recovery before any restore.
- Keep existing plaintext legacy JSON import safeguards and DPAPI `.searchbackup` import support.
- Validate URLs, IDs, Space/profile identifiers, and payload size before applying imported data.
- Do not include keys or passphrases in logs, errors, backups, or sync metadata.
- If writing the shared file fails, keep the local state and report the error; retry must be safe.

## UI changes

- Explain that Search Browser encrypts the snapshot before the provider syncs it.
- Provide folder selection, passphrase setup, optional local DPAPI-protected passphrase storage, `Sync now`, and last-sync/conflict status.
- Clarify excluded data: vault, history, downloads, cookies, extensions, and WebView2 profiles.
- Update backup copy to explain portable passphrase protection and legacy DPAPI restore support.
- Add a recovery list and restore action.

## Validation

- Unit tests for encrypted backup round-trip with bookmarks, wrong passphrase, tampering, unsupported versions, and legacy backup import.
- Unit tests for sync first-run choices, unchanged/local-only/shared-only/divergent revisions, and failed writes preserving local state.
- Unit tests for recovery compression, deduplication/throttling, rotation/size cap, and restore rollback points.
- Build the application and run the focused test suite after implementation.

Keep the algorithm and parameters in the versioned envelope so future formats can migrate without breaking existing backups.
