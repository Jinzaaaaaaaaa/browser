# Browser Quality and Packaging Design

## Intent

Strengthen Search Browser's release reliability and maintainability while reducing avoidable package weight. The feature set is already broad; prioritize confidence in browser lifecycle behavior and make performance changes only when measurements justify them.

## Goals

- Add deterministic local WebView2 coverage for profile isolation and sleep/wake, plus session restore coverage.
- Make self-contained and framework-dependent publishing explicit and reproducible, with separate output folders for comparison.
- Split the large `MainWindow.xaml.cs` by existing feature boundaries without changing behavior.
- Measure synchronous session-save cost using synthetic sessions before changing save timing.

## Non-goals

- Add browser features or dependencies.
- Change private browsing, profile, session, or tab-sleep behavior without a failing test and a measured reason.
- Replace WebView2, rewrite the UI, or change the existing release default from portable self-contained output.
- Inspect or modify the user's `Data` profiles.

## Approaches

- **Selected: small, existing-stack changes.** Use the current xUnit/WebView2 test harness, add an output-directory option and fixed self-contained default, move cohesive method groups into `MainWindow` partial files, and keep session persistence unchanged unless measurements show a user-visible stall. This preserves the current app contract and avoids new dependencies.
- **Rejected: new test framework and new browser architecture.** These add setup and behavior risk beyond the approved recommendations.
- **Rejected: unconditional save debouncing.** It can delay crash-recovery checkpoints, and no runtime evidence yet shows synchronous saves are a bottleneck.

## Design calls

- Publish to caller-selected directories under the project root. Keep `dist` as the default output and do not clean it unless `-Clean` is supplied.
- Default to self-contained publishing on every machine. `-Slim` and `-FrameworkDependent` select runtime-dependent output; conflicting flags fail early.
- Use partial `MainWindow` files for workspace lifecycle, bookmarks, and omnibox code. Keep event names and method bodies unchanged.
- Run save measurements against temporary data and synthetic tab counts. Preserve current writes if they remain below a visible UI-stall budget.

## Acceptance

- New lifecycle tests use local pages and temporary profiles; they do not read the user's browser data or need external network access.
- Existing and new tests pass, and the solution builds.
- Portable and slim builds land in separate directories; measured sizes and runtime requirements are documented.
- The `MainWindow` split is behavior-preserving and all XAML event handlers still resolve.
- Any save-path change has a regression test and retains a close-time flush; otherwise the code stays unchanged.
