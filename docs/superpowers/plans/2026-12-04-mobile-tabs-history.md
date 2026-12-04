# Mobile tabs and history implementation

User authorization: implement the supplied enhancement specification in the existing application, plus dismiss the keyboard after mobile search/navigation submission. Continue in the current checkout; preserve all preexisting uncommitted work. No new publishing request is assumed for this feature.

## Design and approach

Extend MAUI CollectionView-based screens and the existing MobileBrowserState rather than creating another tab manager or framework. Native Android WebView supplies real snapshots and favicons. Keep previews ephemeral with a byte-budgeted LRU and stable navigation revision checks. Use neutral private previews and platform app-switcher protection. Never create WebViews for cards.

Use a compact persistent mode/search/Spaces area above a responsive visual tab grid, with reachable bottom layout/new-tab/overflow actions. Normal and private mode have distinct counts and search scopes. Private tabs cannot move into normal Spaces. Persist layout preference only. Reuse theme resources and icon controls with accessible touch targets.

History remains on the standalone History route. Use compact toolbar search, local date groups, paged rows, real visit deletion, and confirmed history-only time-range clearing. Keep the shared JSON storage format compatible with desktop. Add mobile-specific checked repository operations if shared permissive APIs cannot surface errors without changing desktop behavior. Navigation lifecycle identity prevents duplicate callback writes and allows deliberate revisits and late title updates.

Alternatives considered: a database rewrite adds migration and desktop risk; screenshots on disk add privacy risk; live WebViews per card add memory and lifecycle risk. Existing state, bounded memory, and paged queries solve the specified scope with fewer changes.

## Work and ownership

One designated coder writes application and regression-test files in this checkout. A read-only analyst audits lifecycle/history/privacy edge cases. Root coordinates, runs independent verification, stages an APK, and writes the final implementation report. Read-only review follows a frozen implementation. No parallel writers or destructive resets.

## Ordered tasks

1. Audit engine lifecycle, history errors and persistence, stable tab selection and Spaces behavior. Record baseline checks and runtime availability.
2. Extend stable-ID tab actions and normal/private presentation scopes, bounded preview/cache plumbing, and mobile history operations with tests.
3. Implement tabs grid/list, mode/search/counts/Spaces, supported tab actions and bulk confirmation.
4. Integrate real Android snapshots/favicons, navigation identity, failed-load exclusion, title updates and keyboard dismissal.
5. Implement grouped paged history, debounce/cancellation, single/range deletion, refresh and honest load/error states.
6. Run meaningful regression tests, desktop tests and Android Release build. Review final changes, repair confirmed blockers, verify APK signature and contents, and write report.

## Verification limits

Record actual host-side benchmarks separately from Android device latency, scrolling and memory. No attached device or emulator is available at kickoff. Do not manufacture screenshots, UI validation, or before/after device measurements. Test helper policies with 0/1/15/50/100 tabs and 0/1/100/10000 history records where feasible. Preserve shared desktop storage limits unless a mobile-specific compatible path is required.
