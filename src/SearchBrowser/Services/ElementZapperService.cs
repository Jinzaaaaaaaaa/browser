using System.Text.Json;

namespace SearchBrowser.Services;

/// <summary>
/// Generates JS payloads for interactive Element Zapper and persistent per-site CSS hiding.
/// </summary>
public static class ElementZapperService
{
    public static List<string> SanitizeSelectors(IEnumerable<string>? selectors)
    {
        if (selectors == null)
            return [];

        return selectors
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Where(s => s.Length <= 300 &&
                        !s.Contains('{') &&
                        !s.Contains('}') &&
                        !s.Contains(';') &&
                        !s.Contains('@') &&
                        !s.Contains('\r') &&
                        !s.Contains('\n') &&
                        !s.Contains('\0') &&
                        !s.Contains("/*", StringComparison.Ordinal) &&
                        !s.Contains("*/", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public static string GetApplyHiddenSelectorsScript(IEnumerable<string>? selectors)
    {
        var clean = SanitizeSelectors(selectors);
        if (clean.Count == 0)
        {
            return """
                (() => {
                    const el = document.getElementById('__search_zapped_styles');
                    if (el) el.remove();
                })();
                """;
        }

        var css = string.Join(", ", clean) + " { display: none !important; }";
        var encodedCss = JsonSerializer.Serialize(css);
        return $$"""
            (() => {
                let style = document.getElementById('__search_zapped_styles');
                if (!style) {
                    style = document.createElement('style');
                    style.id = '__search_zapped_styles';
                    (document.head || document.documentElement).appendChild(style);
                }
                style.textContent = {{encodedCss}};
            })();
            """;
    }

    public static string GetInteractiveZapperScript(bool enable)
    {
        if (!enable)
        {
            return """
                (() => {
                    if (window.__searchZapperCleanup) {
                        window.__searchZapperCleanup();
                    }
                })();
                """;
        }

        return """
            (() => {
                if (window.__searchZapperCleanup) {
                    window.__searchZapperCleanup();
                }

                const uiHost = document.createElement('div');
                uiHost.id = '__search_zapper_ui';
                uiHost.style.cssText = 'position:fixed;inset:0;z-index:2147483647;pointer-events:none;';

                const box = document.createElement('div');
                box.style.cssText = 'position:fixed;pointer-events:none;border:2px solid #EF4444;background:rgba(239,68,68,0.14);border-radius:4px;display:none;transition:all 40ms ease;';

                const banner = document.createElement('div');
                banner.style.cssText = 'position:fixed;top:14px;left:50%;transform:translateX(-50%);pointer-events:auto;background:#17171A;color:#F4F4F5;border:1px solid #3A3A44;border-radius:999px;padding:7px 14px;font:500 12px/1.2 "Segoe UI",sans-serif;display:flex;align-items:center;gap:10px;box-shadow:0 8px 24px rgba(0,0,0,0.45);';
                banner.innerHTML = '<span>Element Zapper — Click any element to hide · Esc to exit</span>';

                const doneBtn = document.createElement('button');
                doneBtn.textContent = 'Done';
                doneBtn.style.cssText = 'background:#2F2F38;color:#F4F4F5;border:1px solid #4A4A56;border-radius:999px;padding:3px 10px;cursor:pointer;font-size:11.5px;';
                banner.appendChild(doneBtn);

                uiHost.appendChild(box);
                uiHost.appendChild(banner);
                (document.body || document.documentElement).appendChild(uiHost);

                const escCss = (s) => {
                    if (window.CSS && CSS.escape) return CSS.escape(s);
                    return s.replace(/[^a-zA-Z0-9_-]/g, '\\$&');
                };

                const buildSelector = (el) => {
                    if (!el || el.nodeType !== 1) return null;
                    if (el.id && !/^\d/.test(el.id)) {
                        return '#' + escCss(el.id);
                    }
                    const testId = el.getAttribute('data-testid');
                    if (testId) {
                        return `[data-testid="${testId.replace(/"/g, '\\"')}"]`;
                    }
                    const parts = [];
                    let cur = el;
                    for (let depth = 0; cur && cur.nodeType === 1 && cur !== document.body && cur !== document.documentElement && depth < 4; depth++) {
                        let part = cur.tagName.toLowerCase();
                        if (cur.id && !/^\d/.test(cur.id)) {
                            parts.unshift('#' + escCss(cur.id));
                            break;
                        }
                        const classes = Array.from(cur.classList || []).filter(c => c && c.length <= 40 && !c.includes(':')).slice(0, 2);
                        if (classes.length > 0) {
                            part += '.' + classes.map(escCss).join('.');
                        } else if (cur.parentElement) {
                            const siblings = Array.from(cur.parentElement.children).filter(s => s.tagName === cur.tagName);
                            if (siblings.length > 1) {
                                part += `:nth-of-type(${siblings.indexOf(cur) + 1})`;
                            }
                        }
                        parts.unshift(part);
                        cur = cur.parentElement;
                    }
                    return parts.join(' > ');
                };

                let hovered = null;
                const onMove = (e) => {
                    const target = document.elementFromPoint(e.clientX, e.clientY);
                    if (!target || uiHost.contains(target) || target === document.body || target === document.documentElement) {
                        box.style.display = 'none';
                        hovered = null;
                        return;
                    }
                    hovered = target;
                    const r = target.getBoundingClientRect();
                    box.style.display = 'block';
                    box.style.left = r.left + 'px';
                    box.style.top = r.top + 'px';
                    box.style.width = r.width + 'px';
                    box.style.height = r.height + 'px';
                };

                const onClick = (e) => {
                    if (uiHost.contains(e.target)) return;
                    e.preventDefault();
                    e.stopPropagation();
                    e.stopImmediatePropagation();
                    const target = hovered || e.target;
                    const sel = buildSelector(target);
                    if (sel) {
                        let style = document.getElementById('__search_zapped_styles');
                        if (!style) {
                            style = document.createElement('style');
                            style.id = '__search_zapped_styles';
                            (document.head || document.documentElement).appendChild(style);
                        }
                        style.textContent += `\n${sel} { display: none !important; }`;
                        box.style.display = 'none';
                        try {
                            window.chrome?.webview?.postMessage({ type: 'zap-add', host: location.hostname, selector: sel });
                        } catch {}
                    }
                };

                const cleanup = (notify) => {
                    document.removeEventListener('mousemove', onMove, true);
                    document.removeEventListener('click', onClick, true);
                    document.removeEventListener('keydown', onKeyDown, true);
                    uiHost.remove();
                    delete window.__searchZapperCleanup;
                    if (notify) {
                        try { window.chrome?.webview?.postMessage({ type: 'zap-exit' }); } catch {}
                    }
                };

                const onKeyDown = (e) => {
                    if (e.key === 'Escape') {
                        e.preventDefault();
                        e.stopPropagation();
                        cleanup(true);
                    }
                };

                doneBtn.onclick = () => cleanup(true);
                window.__searchZapperCleanup = () => cleanup(false);

                document.addEventListener('mousemove', onMove, true);
                document.addEventListener('click', onClick, true);
                document.addEventListener('keydown', onKeyDown, true);
            })();
            """;
    }
}
