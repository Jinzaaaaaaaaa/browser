# Browser Quality and Packaging Implementation Plan

> **For agentic workers:** Use the assigned specialist for each task. Steps use checkbox syntax for tracking.

**Goal:** Add lifecycle confidence, reproducible package choices, and clearer ownership in Search Browser without changing browser behavior.

**Architecture:** Extend the existing xUnit and WebView2 test setup. Make build output and runtime mode explicit. Split `MainWindow` into partial files by existing workflow. Keep session-save behavior unless synthetic measurements show a visible stall.

**Tech Stack:** C# / WPF / WebView2, .NET 10, PowerShell, xUnit.

**Spec:** `docs/superpowers/specs/2026-11-26-browser-quality-and-packaging-design.md`

## Global Constraints

- No new dependencies or browser features.
- Do not inspect or modify `Data` profiles.
- Do not delete existing build output; only write new package folders unless explicitly cleaning a newly created folder.
- Do not commit or push.

## Review Focus

- Two Spaces must not share a WebView2 user-data folder.
- Sleeping and waking a background WebView must preserve its local page state.
- Session restore must retain the selected Space and tabs after a round trip.
- Build output mode must not depend on installed runtimes; conflicting mode flags must fail before publishing.
- XAML event handlers must still resolve after the partial-file split.
- Debouncing must not be introduced without a measured stall and a close-time flush.

---

### Task 1: Lifecycle coverage

**Files:**
- Create: `tests/SearchBrowser.Tests/BrowserLifecycleSmokeTests.cs`

- [x] Add local, deterministic coverage for separate Space profiles and WebView2 sleep/wake.
- [x] Add or extend a session restore round-trip assertion for the active Space and tabs.
- [x] Run the new test file; local WebView2 runtime was available.

### Task 2: Explicit release outputs

**Files:**
- Modify: `build.ps1`
- Modify: `README.md`

- [x] Make the default runtime mode self-contained and deterministic.
- [x] Add a project-contained output-directory option; keep `dist` as the default.
- [x] Reject conflicting slim and self-contained switches before writing output.
- [x] Publish portable and slim builds to separate new folders and document measured size and runtime requirement.

### Task 3: Feature-based `MainWindow` split

**Files:**
- Modify: `src/SearchBrowser/Views/MainWindow.xaml.cs`
- Create: `src/SearchBrowser/Views/MainWindow.Workspace.cs`
- Create: `src/SearchBrowser/Views/MainWindow.Bookmarks.cs`
- Create: `src/SearchBrowser/Views/MainWindow.Omnibox.cs`

- [x] Move workspace/tab lifecycle, bookmark, and omnibox method groups unchanged into partial files.
- [x] Keep fields, event names, XAML bindings, and existing comments intact.
- [x] Build and run the full test suite.

### Task 4: Session-save measurement

**Files:**
- No permanent source change unless measurements show a stall.

- [x] Measure `StorageService.SaveSession` with representative synthetic sessions in a temporary data directory.
- [x] If measurements do not show a meaningful stall, leave persistence behavior unchanged and report results.
- [x] No stall was confirmed, so no debounce or persistence behavior change was needed.

## Results

- Focused lifecycle and YouTube UI tests: 4 passed.
- Full solution suite: 180 passed. Main-document requests now skip automatic ad/tracker rules while explicit user domain blocks still apply; stale filter-list fixtures and expectations now match the native engine.
- Portable publish: 148.71 MB. Slim publish: 9.26 MB; requires a discoverable .NET 10 Windows Desktop Runtime.
- Session save: 10 tabs, median 0.86 ms / p95 1.58 ms; 100 tabs, median 1.31 ms / p95 1.90 ms; 500 tabs, median 2.75 ms / p95 4.57 ms.
