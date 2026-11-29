using System.IO;
using System.Text.Json;

namespace SearchBrowser.Services;

internal static class AdBlockPageScriptService
{
    private static readonly Lazy<string> ProceduralRuntime = new(LoadProceduralRuntime);

    public static string BuildProceduralRuntimeScript() => ProceduralRuntime.Value;

    public static string BuildDocumentStartRulesScript(string targetUrl, NativeCosmeticResources resources)
    {
        var targetJson = JsonSerializer.Serialize(targetUrl);
        var actionsJson = JsonSerializer.Serialize(resources.ProceduralActions);
        var scriptlets = resources.InjectedScript ?? string.Empty;
        var cosmeticStyle = BuildCosmeticStyleScript(targetUrl, resources.HideSelectors);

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
                                    element.remove();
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
                if (actionRules.length && document.documentElement) {
                    let scheduled = false;
                    new MutationObserver(() => {
                        if (scheduled) return;
                        scheduled = true;
                        setTimeout(() => { scheduled = false; applyProceduralRules(); }, 350);
                    }).observe(document.documentElement, { childList: true, subtree: true, attributes: true });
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
            let pending = [];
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
            const collect = (root) => {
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
                if (root instanceof Element && root.matches('[class], [id]')) add(root);
                if (root.querySelectorAll) {
                    let scanned = 0;
                    for (const element of root.querySelectorAll('[class], [id]')) {
                        if (scanned++ >= maximumElementsPerScan) break;
                        add(element);
                    }
                }
                const classValues = Array.from(classes);
                const idValues = Array.from(ids);
                for (let i = 0; i < Math.max(classValues.length, idValues.length); i += 512) {
                    sendBatch(classValues.slice(i, i + 512), idValues.slice(i, i + 512));
                }
            };
            const stop = () => {
                if (!active) return;
                active = false;
                observer?.disconnect();
                observer = undefined;
                if (timer !== 0) clearTimeout(timer);
                timer = 0;
                pending = [];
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
                if (!document.documentElement) {
                    active = false;
                    return;
                }
                const flush = () => {
                    timer = 0;
                    const batch = pending;
                    pending = [];
                    for (const node of batch) if (node instanceof Element) collect(node);
                };
                observer = new MutationObserver((records) => {
                    for (const record of records) {
                        for (const node of record.addedNodes) {
                            if (node instanceof Element) pending.push(node);
                            if (pending.length >= maximumPendingElements) break;
                        }
                        if (record.type === 'attributes' && record.target instanceof Element) pending.push(record.target);
                        if (pending.length >= maximumPendingElements) break;
                    }
                    if (pending.length > maximumPendingElements)
                        pending.length = maximumPendingElements;
                    if (timer === 0 && pending.length) timer = setTimeout(flush, 250);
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
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "AdBlock", "procedural-filters.js");
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
