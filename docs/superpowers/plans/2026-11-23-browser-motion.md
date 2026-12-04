# Browser Motion Implementation Plan

> **For agentic workers:** Use the assigned coder role for the implementation. The leader reviews the final files and build result.

**Goal:** Add light feedback to browser buttons and settings toggles, and remove omnibox hover/focus flashes.

**Architecture:** Keep motion in the existing shared WPF styles. Use short transforms and opacity for control feedback, remove search-border state triggers, and avoid new layout animations.

**Tech Stack:** WPF XAML, .NET 8.

**Spec:** `docs/superpowers/specs/2026-11-23-browser-motion-design.md`

## Global Constraints

- Keep the current visual system and all button actions.
- Button feedback lasts 100–150 ms; toggle travel lasts 160–180 ms.
- Do not animate layout properties for new control feedback.
- Do not add dependencies, timers, or animation loops.
- Do not commit, publish, or add tests for this XAML-only change.

## Review Focus

- Keyboard focus remains visible inside the omnibox through caret or selection.
- Rapid toggle reversal leaves the thumb at the correct end state.
- Derived button styles and styles with their own templates receive intended feedback.
- Disabled controls do not animate as enabled controls.
- No WebView or page-load animation is introduced.

---

### Task 1: Shared button and toggle motion

**Files:** Modify `src/SearchBrowser/Themes/SharedStyles.xaml`.

- [ ] Add consistent hover/press feedback through the shared button style family using short transforms or opacity.
- [ ] Replace toggle-thumb `Width` keyframes with a transform pulse; preserve 160–180 ms travel and current on/off positions.
- [ ] Check derived styles and custom templates for coverage.

### Task 2: Stable search surfaces

**Files:** Modify `src/SearchBrowser/Views/MainWindow.xaml` and `src/SearchBrowser/Controls/NewTabView.xaml`.

- [ ] Remove omnibox hover and keyboard-focus border/background triggers.
- [ ] Preserve caret, selection, search suggestions, and all input behavior.

### Task 3: Compile and review

- [ ] Review the final XAML changes for layout animation and state reversals.
- [ ] Run `dotnet build src/SearchBrowser/SearchBrowser.csproj -c Release --no-restore` and report its result.
