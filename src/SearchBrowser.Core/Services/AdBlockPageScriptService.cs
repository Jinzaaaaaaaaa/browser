using System.IO;
using System.Text.Json;

namespace SearchBrowser.Services;

internal static class AdBlockPageScriptService
{
    private static readonly Lazy<string> ProceduralRuntime = new(LoadProceduralRuntime);

    public static string BuildProceduralRuntimeScript() => ProceduralRuntime.Value;

    public static string BuildDocumentStartRulesScript(
        string targetUrl,
        NativeCosmeticResources resources,
        bool allowDestructiveDomRemoval = false)
    {
        var targetJson = JsonSerializer.Serialize(targetUrl);
        var actionsJson = JsonSerializer.Serialize(resources.ProceduralActions);
        var scriptlets = resources.InjectedScript ?? string.Empty;
        var cosmeticStyle = BuildCosmeticStyleScript(targetUrl, resources.HideSelectors);
        var allowRemoveFlag = allowDestructiveDomRemoval ? "true" : "false";

        return $$"""
            (() => {
                let expected;
                try { expected = new URL({{targetJson}}); } catch { return; }
                const actual = new URL(location.href);
                expected.hash = '';
                actual.hash = '';
                if (expected.origin !== actual.origin || expected.pathname !== actual.pathname || expected.search !== actual.search)
                    return;

                {{cosmeticStyle}}

                {{scriptlets}}

                const actionRules = {{actionsJson}};
                const allowDestructiveRemove = {{allowRemoveFlag}};
                const hideNonDestructive = (element) => {
                    element.style.setProperty('display', 'none', 'important');
                    element.style.setProperty('visibility', 'hidden', 'important');
                    element.style.setProperty('pointer-events', 'none', 'important');
                    if (!element.hasAttribute('aria-hidden'))
                        element.setAttribute('aria-hidden', 'true');
                };
                const applyProceduralRules = () => {
                    const runtime = globalThis.SearchBrowserProceduralFilters;
                    if (!runtime) return;
                    for (const encoded of actionRules) {
                        try {
                            const rule = JSON.parse(encoded);
                            const compiled = runtime.compileProceduralSelector(rule.selector);
                            for (const element of runtime.applyCompiledSelector(compiled)) {
                                const action = rule.action;
                                if (!action) {
                                    element.style.setProperty('display', 'none', 'important');
                                } else if (action.type === 'remove') {
                                    if (allowDestructiveRemove) element.remove();
                                    else hideNonDestructive(element);
                                } else if (action.type === 'style' && typeof action.arg === 'string') {
                                    element.style.cssText += ';' + action.arg;
                                } else if (action.type === 'remove-attr' && typeof action.arg === 'string') {
                                    element.removeAttribute(action.arg);
                                } else if (action.type === 'remove-class' && typeof action.arg === 'string') {
                                    try { element.classList.remove(action.arg); } catch {}
                                }
                            }
                        } catch {}
                    }
                };
                applyProceduralRules();
                try { globalThis.__searchProceduralCleanup?.(); } catch {}
                if (actionRules.length && document.documentElement) {
                    let scheduled = false;
                    let timer = 0;
                    let observer;
                    const runProcedural = () => {
                        timer = 0;
                        scheduled = false;
                        if (!observer) return;
                        observer?.disconnect();
                        try {
                            applyProceduralRules();
                        } finally {
                            if (observer && document.documentElement) {
                                observer.observe(document.documentElement, {
                                    childList: true,
                                    subtree: true,
                                    attributes: true,
                                    attributeFilter: ['class', 'id'],
                                });
                            }
                        }
                    };
                    observer = new MutationObserver(() => {
                        if (scheduled) return;
                        scheduled = true;
                        timer = setTimeout(runProcedural, 350);
                    });
                    observer.observe(document.documentElement, {
                        childList: true,
                        subtree: true,
                        attributes: true,
                        attributeFilter: ['class', 'id'],
                    });
                    globalThis.__searchProceduralCleanup = () => {
                        if (timer) { clearTimeout(timer); timer = 0; }
                        scheduled = false;
                        const activeObserver = observer;
                        observer = undefined;
                        activeObserver?.disconnect();
                    };
                }
            })();
            """;
    }

    public static string BuildCosmeticStyleScript(string targetUrl, IEnumerable<string> selectors)
    {
        var targetJson = JsonSerializer.Serialize(targetUrl);
        var selectorsJson = JsonSerializer.Serialize(selectors
            .Where(FilterListService.IsSafeNativeCosmeticSelector)
            .Distinct(StringComparer.Ordinal));
        return $$"""
            (() => {
                let expected;
                try { expected = new URL({{targetJson}}); } catch { return; }
                const actual = new URL(location.href);
                expected.hash = '';
                actual.hash = '';
                if (expected.href !== actual.href) return;

                document.getElementById('__search_cosmetic_adblock')?.remove();
                document.getElementById('__search_easylist_cosmetic')?.remove();
                let style = document.getElementById('__search_native_cosmetic');
                if (!style) {
                    style = document.createElement('style');
                    style.id = '__search_native_cosmetic';
                    (document.head || document.documentElement)?.appendChild(style);
                }
                style.textContent = '';
                const sheet = style.sheet;
                if (!sheet) return;
                for (const selector of {{selectorsJson}}) {
                    try { sheet.insertRule(selector + ' { display: none !important; }', sheet.cssRules.length); } catch {}
                }
            })();
            """;
    }

    public static string BuildGenericCosmeticBootstrapScript() => """
        (() => {
            if (window.top !== window || !window.chrome?.webview || window.__searchGenericCosmeticReady) return;
            window.__searchGenericCosmeticReady = true;
            const webview = window.chrome.webview;
            const seenClasses = new Set();
            const seenIds = new Set();
            const maximumValues = 8192;
            const maximumElementsPerScan = 5000;
            const maximumPendingElements = 1000;
            let sequence = 0;
            let style;
            let observer;
            let pending = new Set();
            let timer = 0;
            let active = false;
            const appliedSelectors = new Set();
            const pendingRequests = new Set();
            const sameDocument = (candidate) => {
                try {
                    const expected = new URL(candidate);
                    const actual = new URL(location.href);
                    expected.hash = '';
                    actual.hash = '';
                    return expected.href === actual.href;
                } catch { return false; }
            };
            const addRules = (selectors) => {
                if (!Array.isArray(selectors) || selectors.length === 0) return;
                if (!style) {
                    style = document.getElementById('__search_generic_cosmetic');
                    if (!style) {
                        style = document.createElement('style');
                        style.id = '__search_generic_cosmetic';
                        (document.head || document.documentElement)?.appendChild(style);
                    }
                }
                const sheet = style.sheet;
                if (!sheet) return;
                for (const selector of selectors) {
                    if (typeof selector !== 'string' || selector.length > 4096 || appliedSelectors.has(selector)) continue;
                    appliedSelectors.add(selector);
                    try { sheet.insertRule(selector + ' { display: none !important; }', sheet.cssRules.length); } catch {}
                }
            };
            webview.addEventListener('message', (event) => {
                const message = event.data;
                if (message?.type === 'adblock-generic-mode' && typeof message.enabled === 'boolean') {
                    if (message.enabled) {
                        if (active) stop();
                        start();
                    }
                    else stop();
                    return;
                }
                if (!active || message?.type !== 'adblock-generic-response' ||
                    typeof message.requestId !== 'string' || !pendingRequests.has(message.requestId)) return;
                pendingRequests.delete(message.requestId);
                if (Array.isArray(message.selectors) && sameDocument(message.url)) addRules(message.selectors);
            });
            const sendBatch = (classes, ids) => {
                if (classes.length === 0 && ids.length === 0) return;
                const requestId = String(++sequence);
                pendingRequests.add(requestId);
                webview.postMessage({
                    type: 'adblock-generic',
                    requestId,
                    classes,
                    ids,
                });
            };
            const collect = (root, maxElements = maximumElementsPerScan) => {
                if (seenClasses.size >= maximumValues && seenIds.size >= maximumValues) return 0;
                const classes = new Set();
                const ids = new Set();
                const add = (element) => {
                    if (element === style) return;
                    for (const value of element.classList || []) {
                        if (seenClasses.size < maximumValues && !seenClasses.has(value)) {
                            seenClasses.add(value);
                            classes.add(value);
                        }
                    }
                    if (element.id && seenIds.size < maximumValues && !seenIds.has(element.id)) {
                        seenIds.add(element.id);
                        ids.add(element.id);
                    }
                };
                let scanned = 0;
                if (root instanceof Element && root.matches('[class], [id]')) {
                    add(root);
                    scanned++;
                }
                if (root.querySelectorAll && scanned < maxElements) {
                    for (const element of root.querySelectorAll('[class], [id]')) {
                        if (scanned++ >= maxElements) break;
                        add(element);
                    }
                }
                const classValues = Array.from(classes);
                const idValues = Array.from(ids);
                for (let i = 0; i < Math.max(classValues.length, idValues.length); i += 512) {
                    sendBatch(classValues.slice(i, i + 512), idValues.slice(i, i + 512));
                }
                if (seenClasses.size >= maximumValues && seenIds.size >= maximumValues) {
                    observer?.disconnect();
                    observer = undefined;
                    pending.clear();
                }
                return scanned;
            };
            const stop = () => {
                if (!active) return;
                active = false;
                observer?.disconnect();
                observer = undefined;
                if (timer !== 0) clearTimeout(timer);
                timer = 0;
                pending.clear();
                pendingRequests.clear();
                style?.remove();
                style = undefined;
                seenClasses.clear();
                seenIds.clear();
                appliedSelectors.clear();
            };
            const start = () => {
                if (active) return;
                active = true;
                collect(document);
                if (!document.documentElement || (seenClasses.size >= maximumValues && seenIds.size >= maximumValues)) {
                    active = !!document.documentElement;
                    return;
                }
                const flush = () => {
                    timer = 0;
                    const batch = Array.from(pending);
                    pending.clear();
                    let remaining = maximumElementsPerScan;
                    for (const node of batch) {
                        if (remaining <= 0) break;
                        if (!(node instanceof Element) || !node.isConnected) continue;
                        remaining -= collect(node, remaining);
                    }
                };
                observer = new MutationObserver((records) => {
                    if (seenClasses.size >= maximumValues && seenIds.size >= maximumValues) {
                        observer?.disconnect();
                        observer = undefined;
                        pending.clear();
                        return;
                    }
                    for (const record of records) {
                        for (const node of record.addedNodes) {
                            if (node instanceof Element) pending.add(node);
                            if (pending.size >= maximumPendingElements) break;
                        }
                        if (record.type === 'attributes' && record.target instanceof Element) pending.add(record.target);
                        if (pending.size >= maximumPendingElements) break;
                    }
                    if (timer === 0 && pending.size > 0) timer = setTimeout(flush, 250);
                });
                observer.observe(document.documentElement, {
                    childList: true,
                    subtree: true,
                    attributes: true,
                    attributeFilter: ['class', 'id'],
                });
            };
        })();
        """;

    public static string BuildGenericCosmeticModeMessage(bool enabled) =>
        JsonSerializer.Serialize(new { type = "adblock-generic-mode", enabled });

    private static string LoadProceduralRuntime()
    {
        try
        {
            if (PlatformSecurityDefaults.ReadBundledAsset?.Invoke("AdBlock/procedural-filters.js") is { Length: > 0 } assetText)
                return assetText;

            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "AdBlock", "procedural-filters.js");
            return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
