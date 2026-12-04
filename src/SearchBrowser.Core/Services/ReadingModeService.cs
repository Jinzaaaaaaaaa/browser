namespace SearchBrowser.Services;

/// <summary>
/// Generates JavaScript payloads to extract clean article content into an isolated Shadow DOM reading view.
/// </summary>
public static class ReadingModeService
{
    public static string GetToggleReadingModeScript(bool enable, bool isDarkTheme)
    {
        if (!enable)
        {
            return """
                (() => {
                    const existing = document.getElementById('__search_reader_overlay');
                    if (existing) {
                        if (typeof existing.__searchCleanup === 'function') existing.__searchCleanup();
                        existing.remove();
                    }
                    if (document.documentElement.dataset.__searchPrevOverflow !== undefined) {
                        document.documentElement.style.overflow = document.documentElement.dataset.__searchPrevOverflow;
                        delete document.documentElement.dataset.__searchPrevOverflow;
                    } else {
                        document.documentElement.style.overflow = '';
                    }
                    return JSON.stringify({ status: 'exited' });
                })();
                """;
        }

        var initialTheme = isDarkTheme ? "dark" : "light";
        return $$"""
            (() => {
                const existing = document.getElementById('__search_reader_overlay');
                if (existing) return JSON.stringify({ status: 'entered' });

                const pickBestRoot = () => {
                    const direct = document.querySelector('article')
                        || document.querySelector('[role="main"] article')
                        || document.querySelector('main article')
                        || document.querySelector('main')
                        || document.querySelector('[role="main"]');

                    if (direct && (direct.innerText || '').trim().length >= 300) {
                        return direct;
                    }

                    let best = null;
                    let bestScore = 0;
                    const candidates = document.querySelectorAll('div, section');
                    for (const el of candidates) {
                        if (el.closest('nav, header, footer, aside')) continue;
                        const paragraphs = el.querySelectorAll('p');
                        if (paragraphs.length < 2) continue;
                        let textLen = 0;
                        for (const p of paragraphs) {
                            textLen += (p.innerText || '').trim().length;
                        }
                        if (textLen > bestScore) {
                            bestScore = textLen;
                            best = el;
                        }
                    }
                    return best || document.body;
                };

                const root = pickBestRoot();
                if (!root) return JSON.stringify({ status: 'empty' });

                const clone = root.cloneNode(true);
                const removeSelectors = [
                    'script', 'style', 'noscript', 'iframe', 'svg', 'form', 'button', 'input',
                    'video', 'audio', 'source', 'track', 'object', 'embed', 'applet', 'base',
                    'link', 'meta', 'canvas', 'select', 'textarea', 'template', 'dialog',
                    'nav', 'footer', 'aside', '[role="navigation"]', '[role="banner"]',
                    '[role="complementary"]', '.ad', '.ads', '.advertisement', '.social-share',
                    '.share-buttons', '.comments', '#comments', '.related-posts'
                ];
                for (const sel of removeSelectors) {
                    clone.querySelectorAll(sel).forEach(n => n.remove());
                }

                clone.querySelectorAll('*').forEach(el => {
                    for (const attr of Array.from(el.attributes)) {
                        const name = attr.name.toLowerCase();
                        if (name.startsWith('on') || name === 'srcdoc' || name === 'formaction') {
                            el.removeAttribute(attr.name);
                        }
                    }
                });

                clone.querySelectorAll('img').forEach(img => {
                    const src = img.getAttribute('src') || img.getAttribute('data-src');
                    if (!src) { img.remove(); return; }
                    try {
                        const resolved = new URL(src, document.baseURI);
                        if (resolved.protocol !== 'https:' && resolved.protocol !== 'http:') {
                            img.remove();
                            return;
                        }
                        img.src = resolved.href;
                        img.removeAttribute('srcset');
                        img.removeAttribute('width');
                        img.removeAttribute('height');
                        img.removeAttribute('loading');
                    } catch { img.remove(); }
                });

                clone.querySelectorAll('a[href]').forEach(a => {
                    try {
                        const resolved = new URL(a.getAttribute('href'), document.baseURI);
                        if (resolved.protocol !== 'https:' && resolved.protocol !== 'http:' && resolved.protocol !== 'mailto:') {
                            a.removeAttribute('href');
                            return;
                        }
                        a.href = resolved.href;
                        a.target = '_blank';
                        a.rel = 'noopener noreferrer';
                    } catch {
                        a.removeAttribute('href');
                    }
                });

                const plainText = (clone.innerText || '').trim();
                if (plainText.length < 80) {
                    return JSON.stringify({ status: 'empty' });
                }

                const words = plainText.split(/\s+/).filter(Boolean).length;
                const readMinutes = Math.max(1, Math.round(words / 220));
                const pageTitle = (document.querySelector('h1')?.innerText || document.title || 'Article').trim();
                const byline = (
                    document.querySelector('meta[name="author"]')?.getAttribute('content') ||
                    document.querySelector('[rel="author"]')?.innerText ||
                    ''
                ).trim();
                const siteName = (
                    document.querySelector('meta[property="og:site_name"]')?.getAttribute('content') ||
                    location.hostname.replace(/^www\./, '')
                ).trim();

                const host = document.createElement('div');
                host.id = '__search_reader_overlay';
                host.style.cssText = 'position:fixed;inset:0;z-index:2147483647;display:block;';
                const shadow = host.attachShadow({ mode: 'open' });

                let theme = '{{initialTheme}}';
                let fontMode = 'sans';
                let fontSize = 18;
                let measureWidth = 680;

                const styleEl = document.createElement('style');
                const applyThemeVars = () => {
                    const themes = {
                        dark: {
                            bg: '#121414', surface: '#1E2020', glass: 'rgba(26, 28, 28, 0.86)',
                            fg: '#E3E2E2', muted: '#767777', border: '#2A2C2C',
                            pillActiveBg: '#343535', accent: '#3450D1', link: '#90B1FF'
                        },
                        light: {
                            bg: '#FAF9F9', surface: '#FFFFFF', glass: 'rgba(238, 238, 237, 0.88)',
                            fg: '#1A1C1C', muted: '#767777', border: '#DFDFDF',
                            pillActiveBg: '#E6E6E6', accent: '#3450D1', link: '#3450D1'
                        },
                        sepia: {
                            bg: '#F6F0E4', surface: '#EFE6D5', glass: 'rgba(239, 230, 213, 0.88)',
                            fg: '#3B2F23', muted: '#7A6855', border: '#DECDB6',
                            pillActiveBg: '#E2D2BA', accent: '#9A5B25', link: '#8B4513'
                        }
                    };
                    const t = themes[theme];
                    const family = fontMode === 'serif'
                        ? 'Georgia, "Times New Roman", serif'
                        : '-apple-system, BlinkMacSystemFont, "Segoe UI Variable Text", "Segoe UI", sans-serif';
                    styleEl.textContent = `
                        :host { all: initial; }
                        .progress {
                            position: fixed; top: 0; left: 0; height: 2.5px; width: 0%;
                            z-index: 20; background: linear-gradient(90deg, ${t.accent}, ${t.link});
                            transition: width 80ms linear; pointer-events: none;
                        }
                        .wrap {
                            position: fixed; inset: 0; overflow-y: auto;
                            background: ${t.bg}; color: ${t.fg};
                            font-family: ${family};
                            -webkit-font-smoothing: antialiased;
                            padding: 24px 28px 110px 28px;
                            box-sizing: border-box;
                            scrollbar-width: thin;
                            scrollbar-color: ${t.border} transparent;
                        }
                        .wrap::-webkit-scrollbar { width: 8px; }
                        .wrap::-webkit-scrollbar-thumb { background: ${t.border}; border-radius: 4px; }
                        .toolbar {
                            position: sticky; top: 14px; z-index: 10;
                            max-width: ${measureWidth}px; margin: 0 auto 42px auto;
                            display: flex; align-items: center; justify-content: space-between; gap: 8px;
                            flex-wrap: wrap;
                            padding: 7px 10px; border-radius: 10px;
                            background: ${t.glass};
                            backdrop-filter: blur(16px); -webkit-backdrop-filter: blur(16px);
                            border: 1px solid ${t.border};
                            box-shadow: 0 8px 24px rgba(0,0,0,0.18);
                            font-family: "Segoe UI Variable Text", "Segoe UI", sans-serif;
                            font-size: 12px;
                        }
                        .group { display: flex; align-items: center; gap: 4px; }
                        .sep { width: 1px; height: 16px; background: ${t.border}; margin: 0 4px; }
                        button {
                            background: transparent; color: ${t.muted}; border: 1px solid transparent;
                            border-radius: 7px; padding: 5px 10px; cursor: pointer;
                            font-size: 12px; font-weight: 500; transition: all 120ms ease;
                        }
                        button:hover { color: ${t.fg}; background: ${t.surface}; }
                        button.active {
                            color: ${t.fg}; background: ${t.pillActiveBg};
                            border-color: ${t.border}; font-weight: 600;
                        }
                        button.close-btn { color: ${t.fg}; border-color: ${t.border}; }
                        .article {
                            max-width: ${measureWidth}px; margin: 0 auto;
                            font-size: ${fontSize}px; line-height: 1.76;
                            transition: max-width 180ms ease;
                        }
                        .meta-row {
                            display: flex; align-items: center; gap: 10px; flex-wrap: wrap;
                            margin-bottom: 14px;
                            font-family: "Segoe UI Variable Text", "Segoe UI", sans-serif;
                            font-size: 12.5px; color: ${t.muted};
                        }
                        .site-badge {
                            background: ${t.surface}; border: 1px solid ${t.border};
                            color: ${t.fg}; border-radius: 6px; padding: 3px 9px;
                            font-weight: 600; font-size: 11.5px;
                        }
                        .title {
                            font-size: 2.1em; line-height: 1.18; letter-spacing: -0.025em;
                            font-weight: 700; margin: 0 0 18px 0;
                        }
                        .byline {
                            color: ${t.muted}; font-size: 14px; margin-bottom: 30px;
                            padding-bottom: 20px; border-bottom: 1px solid ${t.border};
                        }
                        .body p { margin: 0 0 1.25em 0; }
                        .body h1, .body h2, .body h3 { line-height: 1.3; letter-spacing: -0.015em; margin: 1.65em 0 0.65em 0; }
                        .body a { color: ${t.link}; text-decoration: underline; text-underline-offset: 3px; }
                        .body img {
                            max-width: 100%; height: auto; border-radius: 8px;
                            margin: 22px 0; display: block;
                            box-shadow: 0 8px 24px rgba(0,0,0,0.16);
                        }
                        .body pre, .body code {
                            font-family: "Cascadia Code", Consolas, monospace;
                            background: ${t.surface}; border: 1px solid ${t.border}; border-radius: 7px;
                        }
                        .body pre { padding: 15px; overflow-x: auto; font-size: 0.85em; }
                        .body code { padding: 2px 6px; font-size: 0.9em; }
                        .body blockquote {
                            margin: 1.5em 0; padding: 6px 20px;
                            border-left: 3px solid ${t.accent}; color: ${t.muted};
                        }
                    `;
                };
                applyThemeVars();

                const progressBar = document.createElement('div');
                progressBar.className = 'progress';
                progressBar.id = '__search_reader_progress';

                const wrap = document.createElement('div');
                wrap.className = 'wrap';
                wrap.addEventListener('scroll', () => {
                    const maxScroll = Math.max(1, wrap.scrollHeight - wrap.clientHeight);
                    const pct = Math.min(100, Math.max(0, (wrap.scrollTop / maxScroll) * 100));
                    progressBar.style.width = pct.toFixed(1) + '%';
                }, { passive: true });

                const toolbar = document.createElement('div');
                toolbar.className = 'toolbar';

                const themeGroup = document.createElement('div');
                themeGroup.className = 'group';
                for (const opt of ['dark', 'light', 'sepia']) {
                    const btn = document.createElement('button');
                    btn.textContent = opt[0].toUpperCase() + opt.slice(1);
                    if (opt === theme) btn.classList.add('active');
                    btn.onclick = () => {
                        theme = opt;
                        themeGroup.querySelectorAll('button').forEach(b => b.classList.remove('active'));
                        btn.classList.add('active');
                        applyThemeVars();
                    };
                    themeGroup.appendChild(btn);
                }

                const fontGroup = document.createElement('div');
                fontGroup.className = 'group';
                const btnSans = document.createElement('button');
                btnSans.textContent = 'Sans';
                btnSans.classList.add('active');
                const btnSerif = document.createElement('button');
                btnSerif.textContent = 'Serif';
                btnSans.onclick = () => { fontMode = 'sans'; btnSans.classList.add('active'); btnSerif.classList.remove('active'); applyThemeVars(); };
                btnSerif.onclick = () => { fontMode = 'serif'; btnSerif.classList.add('active'); btnSans.classList.remove('active'); applyThemeVars(); };

                const btnDec = document.createElement('button');
                btnDec.textContent = 'A-';
                btnDec.onclick = () => { fontSize = Math.max(14, fontSize - 2); applyThemeVars(); };
                const btnInc = document.createElement('button');
                btnInc.textContent = 'A+';
                btnInc.onclick = () => { fontSize = Math.min(28, fontSize + 2); applyThemeVars(); };

                const btnWidth = document.createElement('button');
                btnWidth.textContent = 'Wide';
                btnWidth.onclick = () => {
                    measureWidth = measureWidth === 680 ? 820 : 680;
                    btnWidth.textContent = measureWidth === 820 ? 'Narrow' : 'Wide';
                    btnWidth.classList.toggle('active', measureWidth === 820);
                    applyThemeVars();
                };

                fontGroup.append(btnSans, btnSerif, btnDec, btnInc, btnWidth);

                const closeOverlay = () => {
                    document.removeEventListener('keydown', onEsc, true);
                    host.remove();
                    if (document.documentElement.dataset.__searchPrevOverflow !== undefined) {
                        document.documentElement.style.overflow = document.documentElement.dataset.__searchPrevOverflow;
                        delete document.documentElement.dataset.__searchPrevOverflow;
                    } else {
                        document.documentElement.style.overflow = '';
                    }
                    try { window.chrome?.webview?.postMessage({ type: 'close-reader' }); } catch {}
                };

                const onEsc = (ev) => {
                    if (ev.key === 'Escape') {
                        ev.preventDefault();
                        closeOverlay();
                    }
                };
                document.addEventListener('keydown', onEsc, true);
                host.__searchCleanup = () => document.removeEventListener('keydown', onEsc, true);

                const closeBtn = document.createElement('button');
                closeBtn.className = 'close-btn';
                closeBtn.textContent = 'Close Reader';
                closeBtn.onclick = closeOverlay;

                const sep1 = document.createElement('div');
                sep1.className = 'sep';
                const sep2 = document.createElement('div');
                sep2.className = 'sep';
                toolbar.append(themeGroup, sep1, fontGroup, sep2, closeBtn);

                const article = document.createElement('div');
                article.className = 'article';

                const metaEl = document.createElement('div');
                metaEl.className = 'meta-row';
                const siteBadge = document.createElement('span');
                siteBadge.className = 'site-badge';
                siteBadge.textContent = siteName;
                const readInfo = document.createElement('span');
                readInfo.textContent = `${readMinutes} min read · ${words.toLocaleString()} words`;
                metaEl.append(siteBadge, readInfo);

                const h1El = document.createElement('h1');
                h1El.className = 'title';
                h1El.textContent = pageTitle;

                article.append(metaEl, h1El);

                if (byline) {
                    const byEl = document.createElement('div');
                    byEl.className = 'byline';
                    byEl.textContent = byline;
                    article.appendChild(byEl);
                }

                const bodyEl = document.createElement('div');
                bodyEl.className = 'body';
                bodyEl.appendChild(clone);
                article.appendChild(bodyEl);

                wrap.append(toolbar, article);
                shadow.append(styleEl, progressBar, wrap);

                document.documentElement.dataset.__searchPrevOverflow = document.documentElement.style.overflow || '';
                document.documentElement.style.overflow = 'hidden';
                document.documentElement.appendChild(host);

                return JSON.stringify({ status: 'entered' });
            })();
            """;
    }
}
