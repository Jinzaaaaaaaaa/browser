# Privacy hardening status — 2026-12-03

This note records the tracker-filtering fix, the opt-in fingerprinting controls, and validation gaps. It does not claim that the public privacy-test results have improved.

## Supplied baseline

The supplied EFF Cover Your Tracks report said tracking ads and invisible trackers were not blocked, and reported a unique fingerprint with 18.41 bits of identifying information. This report was user-provided. It was not independently reproduced in the current packaged executable during this work.

## Tracker-filtering diagnosis

Two request-path defects were confirmed in the app's WebView2 integration:

- WebView2 can report an iframe navigation as a `Document` request without a `Sec-Fetch-Dest` header. The old fallback could mistake it for the pending top-level navigation, so the filter engine did not evaluate it as a subdocument.
- WebViews could be created before asynchronous filter-list initialization completed. Early requests could pass before the compiled lists were ready.

The fix identifies a main-frame document by matching it to the pending or current top-level URI, maps other document requests to `Subdocument`, registers document requests with WebView2 request filters, and waits for filter-list readiness before creating app WebViews. Opt-in diagnostics record a host-only request decision and reason. No EFF test host is hardcoded.

Enabled default subscriptions include EasyList, EasyPrivacy, Peter Lowe's Ad & Tracking List, uBlock Filters — Ads, and uBlock Filters — Privacy. Cookie and annoyance lists remain opt-in. The app's request policy classifies document, script, image, stylesheet, XHR, Fetch, media, font, ping, and WebSocket contexts. The existing native filter engine evaluates applicable rules; this does not make WebView2's interception boundary equivalent to a browser extension engine.

## Fingerprinting policy

Fingerprinting protection is independent of the other shield modes. The global modes are `Disabled`, `Balanced`, and `Strict`; new settings default to `Disabled`. A site override can select a different mode for a host and its subdomains.

The service creates separate 256-bit random keys for normal and private browsing in memory. It derives deterministic values with HMAC-SHA-256 from the profile key, current origin, and surface name. Pages do not receive the keys. The values are stable for the same profile and origin during a process session, differ across origins and profiles, and rotate when the process restarts. The private key is reset when the last private window closes.

The current derivation uses origin and profile context; it does not include an explicit top-level-site or storage-key input. It is not native Chromium farbling. The injected JavaScript is detectable and can be bypassed by code that avoids the wrapped methods.

### Protected surfaces

- Both active modes perturb sparse bytes in `CanvasRenderingContext2D.getImageData` and `OffscreenCanvasRenderingContext2D.getImageData` results. Canvas serialization through `toDataURL`, `toBlob`, and `OffscreenCanvas.convertToBlob` uses a noisy clone, leaving the source canvas unchanged.
- Both modes hide `WEBGL_debug_renderer_info` and return `null` for its vendor and renderer parameters in WebGL and WebGL2.
- `Strict` also perturbs sparse bytes returned through the seven-argument RGBA/UNSIGNED_BYTE `readPixels` form when its destination is a `Uint8Array` or `Uint8ClampedArray`. Other overloads are not changed.

The implementation does not alter visible rendering, normal audio playback, or browser identity. It does not protect AudioContext or OfflineAudioContext, WebGPU, navigator hardware values, user-agent or Client Hints, platform, fonts, time zone, locale, screen metrics, media-device enumeration, timers, plugins, WebRTC, worker globals, or service-worker globals. Worker-based canvas fingerprinting therefore remains outside this protection. Returning `null` for WebGL debug parameters and changing readback bytes may affect applications that inspect those values or compare exact exports.

## Profiles and storage

Normal Spaces use separate WebView2 user-data profiles. Existing runtime coverage confirms cookie separation between Spaces. Private WebViews use WebView2 InPrivate profiles and are not registered as persistent normal profiles. New app settings default WebView2 tracking prevention to `Balanced`; a saved user choice overrides it. Tracking prevention is configured on the WebView2 profile, and WebView2 documents that the setting applies to and persists with a profile when tracking prevention is enabled.

The app adds no custom partitioning layer for LocalStorage, SessionStorage, IndexedDB, Cache Storage, service workers, or third-party iframe storage. Their cross-site behavior was not independently measured here. Cookie clearing and cache clearing remain separate operations; the app does not indiscriminately remove site storage.

## Validation performed

- The complete Release test suite passed: 278/278.
- Local WebView2 integration tests verified that blocked iframe requests are classified as `Subdocument`, form POST method and body are preserved, a 16×16 canvas export keeps its dimensions, the first inline script sees the protection after an app navigation, and a first inline script sees it after a cross-site link.
- The fingerprint script passed `node --check` and a JavaScript mock harness for stable canvas perturbation, unchanged source canvas serialization, hidden WebGL debug extension, and Strict `readPixels` perturbation.
- The Release executable and installer were built with zero reported build warnings or errors. The ZIP SHA-256 matched its checksum file.

The live EFF, BrowserLeaks, CreepJS, AmIUnique, D3ward, and AdBlock Tester runs were not completed. Neither Brave/Firefox comparisons nor performance-overhead measurements were completed. Website compatibility beyond the local WebView2 fixtures remains unverified. The package is a regression-tested build, not a publicly privacy-benchmarked release.

## WebView2 constraints and references

WebView2's document-created script API runs after creation of the page global and before the document is parsed. Registration is asynchronous and must complete before a navigation for reliable injection. It applies to future top-level documents and child frames, but page sandboxing and Content Security Policy can affect script behavior. It does not inject into worker globals. The app tests the supported document and frame paths locally.

`WebResourceRequested` only fires for request types covered by the registered filters and adds cross-process request handling. It should not be treated as an extension-grade interception layer for every browser subsystem. WebView2 tracking prevention is profile-scoped and only takes effect when the environment feature is enabled.

- [AddScriptToExecuteOnDocumentCreatedAsync](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/winrt/microsoft_web_webview2_core/corewebview2?view=webview2-winrt-1.0.4191.47)
- [Custom management of network requests](https://learn.microsoft.com/en-us/microsoft-edge/webview2/how-to/webresourcerequested)
- [CoreWebView2Profile tracking prevention](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/winrt/microsoft_web_webview2_core/corewebview2profile?view=webview2-winrt-1.0.4191.47)
