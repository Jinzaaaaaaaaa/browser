using System.Text.Json;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Standalone legacy scriptlet builder retained for fallback/test verification while runtime tabs use NativeAdBlockEngine and AdBlockPageScriptService.
/// </summary>
public static class ShieldScriptletService
{
    public static string BuildDocumentStartShieldScript(AppSettings settings)
    {
        if (!settings.AdBlockEnabled)
            return "window.__searchShieldActive = false;";

        var allowlist = settings.AdBlockAllowlist
            .Select(AdBlockService.NormalizeHost)
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var encodedAllowlist = JsonSerializer.Serialize(allowlist);

        const string template = """
            (() => {
                const allowlist = __ALLOWLIST_JSON__;
                const host = (location.hostname || '').toLowerCase().replace(/^www\./, '');
                if (!host || allowlist.some(d => host === d || host.endsWith('.' + d))) {
                    window.__searchShieldActive = false;
                    if (window.__searchYtShieldInterval) { clearInterval(window.__searchYtShieldInterval); window.__searchYtShieldInterval = 0; }
                    if (window.__searchFbShieldObserver) { try { window.__searchFbShieldObserver.disconnect(); } catch {} window.__searchFbShieldObserver = null; }
                    return;
                }
                window.__searchShieldActive = true;

                try { Object.defineProperty(window, 'canRunAds', { value: true, configurable: true }); } catch {}
                try { Object.defineProperty(window, 'isAdBlockActive', { value: false, configurable: true }); } catch {}
                try { Object.defineProperty(window, 'adblock', { value: false, configurable: true }); } catch {}

                function injectCss(id, css) {
                    const apply = () => {
                        if (document.getElementById(id)) return;
                        const st = document.createElement('style');
                        st.id = id;
                        st.textContent = css;
                        (document.head || document.documentElement)?.appendChild(st);
                    };
                    if (document.documentElement) apply();
                    else document.addEventListener('DOMContentLoaded', apply, { once: true });
                }

                // 1. YouTube first-party player ad JSON pruner + companion ad hiding + SSAI skipper
                if (host === 'youtube.com' || host.endsWith('.youtube.com')) {
                    const AD_KEYS = new Set([
                        'adPlacements',
                        'playerAds',
                        'adSlots',
                        'bkaEnforcementMessageViewModel',
                        'enforcementMessageViewModel'
                    ]);
                    const AD_RENDERER_KEYS = [
                        'adSlotRenderer',
                        'promotedSparklesWebRenderer',
                        'promotedSparklesTextSearchRenderer',
                        'actionCompanionAdRenderer',
                        'displayAdRenderer',
                        'inFeedAdLayoutRenderer',
                        'bannerPromoRenderer',
                        'statementBannerRenderer',
                        'videoDisplayFullButtonedRenderer',
                        'promotedVideoRenderer',
                        'compactPromotedItemRenderer',
                        'brandVideoShelfRenderer',
                        'merchandiseShelfRenderer',
                        'playerLegacyDesktopWatchAdsRenderer'
                    ];

                    function isAdObject(val) {
                        if (!val || typeof val !== 'object') return false;
                        for (let i = 0; i < AD_RENDERER_KEYS.length; i++) {
                            if (Object.prototype.hasOwnProperty.call(val, AD_RENDERER_KEYS[i])) return true;
                        }
                        const r = val.richItemRenderer?.content;
                        if (r && (r.adSlotRenderer || r.displayAdRenderer || r.inFeedAdLayoutRenderer || r.promotedVideoRenderer)) {
                            return true;
                        }
                        return false;
                    }

                    function pruneYouTubeObj(root, depth) {
                        if (!root || typeof root !== 'object' || depth > 28) return root;
                        if (Array.isArray(root)) {
                            let write = 0;
                            for (let i = 0; i < root.length; i++) {
                                const item = root[i];
                                if (isAdObject(item)) continue;
                                if (item && typeof item === 'object') pruneYouTubeObj(item, depth + 1);
                                root[write++] = item;
                            }
                            root.length = write;
                            return root;
                        }
                        const keys = Object.keys(root);
                        for (let i = 0; i < keys.length; i++) {
                            const k = keys[i];
                            if (AD_KEYS.has(k)) {
                                if (Array.isArray(root[k])) root[k] = [];
                                else delete root[k];
                                continue;
                            }
                            const v = root[k];
                            if (v && typeof v === 'object') {
                                if (isAdObject(v)) delete root[k];
                                else pruneYouTubeObj(v, depth + 1);
                            }
                        }
                        return root;
                    }

                    function hookYtGlobal(propName) {
                        let current = window[propName];
                        if (current && typeof current === 'object') pruneYouTubeObj(current, 0);
                        try {
                            Object.defineProperty(window, propName, {
                                configurable: true,
                                enumerable: true,
                                get() { return current; },
                                set(val) {
                                    if (val && typeof val === 'object') pruneYouTubeObj(val, 0);
                                    current = val;
                                }
                            });
                        } catch {}
                    }

                    if (!window.__searchYtHooksInstalled) {
                        window.__searchYtHooksInstalled = true;
                        hookYtGlobal('ytInitialPlayerResponse');
                        hookYtGlobal('ytInitialData');

                        const origJsonParse = JSON.parse;
                        const isPlayerApiUrl = url => typeof url === 'string' &&
                            (url.indexOf('/youtubei/v1/player') !== -1 ||
                             url.indexOf('/youtubei/v1/get_watch') !== -1);
                        const prunePlayerResponseText = raw => {
                            if (typeof raw !== 'string' || raw.length < 40) return raw;
                            try {
                                const obj = origJsonParse.call(JSON, raw);
                                if (obj && typeof obj === 'object') {
                                    pruneYouTubeObj(obj, 0);
                                    return JSON.stringify(obj);
                                }
                            } catch {}
                            return raw;
                        };
                        JSON.parse = function (text) {
                            const parsed = origJsonParse.apply(this, arguments);
                            if (typeof text === 'string' && text.length > 40 && (
                                text.indexOf('adPlacements') !== -1 ||
                                text.indexOf('playerAds') !== -1 ||
                                text.indexOf('adSlots') !== -1 ||
                                text.indexOf('adSlotRenderer') !== -1 ||
                                text.indexOf('promotedSparkles') !== -1 ||
                                text.indexOf('actionCompanionAdRenderer') !== -1 ||
                                text.indexOf('enforcementMessageViewModel') !== -1)) {
                                pruneYouTubeObj(parsed, 0);
                            }
                            return parsed;
                        };

                        if (typeof Response !== 'undefined' && Response.prototype) {
                            if (Response.prototype.json) {
                                const origRespJson = Response.prototype.json;
                                Response.prototype.json = function () {
                                    const shouldInspect = isPlayerApiUrl(this.url || '');
                                    return origRespJson.apply(this, arguments).then(data => {
                                        if (shouldInspect || (data && typeof data === 'object' && (
                                            'adPlacements' in data ||
                                            'playerAds' in data ||
                                            'adSlots' in data ||
                                            'contents' in data ||
                                            'onResponseReceivedActions' in data))) {
                                            pruneYouTubeObj(data, 0);
                                        }
                                        return data;
                                    });
                                };
                            }
                            if (Response.prototype.text) {
                                const origRespText = Response.prototype.text;
                                Response.prototype.text = function () {
                                    const shouldInspect = isPlayerApiUrl(this.url || '');
                                    return origRespText.apply(this, arguments).then(raw => {
                                        return shouldInspect ? prunePlayerResponseText(raw) : raw;
                                    });
                                };
                            }
                        }

                        if (typeof XMLHttpRequest !== 'undefined' && XMLHttpRequest.prototype) {
                            const origXhrOpen = XMLHttpRequest.prototype.open;
                            const origRespTextDesc = Object.getOwnPropertyDescriptor(XMLHttpRequest.prototype, 'responseText');
                            const origRespDesc = Object.getOwnPropertyDescriptor(XMLHttpRequest.prototype, 'response');
                            XMLHttpRequest.prototype.open = function (method, url) {
                                try { this.__searchXhrUrl = typeof url === 'string' ? url : String(url || ''); } catch {}
                                return origXhrOpen.apply(this, arguments);
                            };
                            const isPlayerXhr = (xhr) => {
                                const u = xhr && xhr.__searchXhrUrl;
                                return isPlayerApiUrl(u);
                            };
                            if (origRespTextDesc && origRespTextDesc.get) {
                                Object.defineProperty(XMLHttpRequest.prototype, 'responseText', {
                                    configurable: true,
                                    get() {
                                        const raw = origRespTextDesc.get.call(this);
                                        if (this.readyState !== 4 || !isPlayerXhr(this))
                                            return raw;
                                        return prunePlayerResponseText(raw);
                                    }
                                });
                            }
                            if (origRespDesc && origRespDesc.get) {
                                Object.defineProperty(XMLHttpRequest.prototype, 'response', {
                                    configurable: true,
                                    get() {
                                        const raw = origRespDesc.get.call(this);
                                        if (this.readyState !== 4 || !isPlayerXhr(this))
                                            return raw;
                                        if (typeof raw === 'string') {
                                            return prunePlayerResponseText(raw);
                                        } else if (raw && typeof raw === 'object' && !(raw instanceof ArrayBuffer) && !(typeof Blob !== 'undefined' && raw instanceof Blob)) {
                                            try { pruneYouTubeObj(raw, 0); } catch {}
                                        }
                                        return raw;
                                    }
                                });
                            }
                        }

                        try {
                            const origPromiseThen = Promise.prototype.then;
                            Promise.prototype.then = function (onFulfilled, onRejected) {
                                if (typeof onFulfilled === 'function' && onFulfilled.toString().indexOf('onAbnormalityDetected') !== -1) {
                                    onFulfilled = function () {};
                                }
                                return origPromiseThen.call(this, onFulfilled, onRejected);
                            };
                        } catch {}
                    }

                    injectCss('__search_yt_shield', `
                        ytd-ad-slot-renderer,
                        ytd-in-feed-ad-layout-renderer,
                        ytd-display-ad-renderer,
                        ytd-promoted-sparkles-web-renderer,
                        ytd-promoted-video-renderer,
                        ytd-action-companion-ad-renderer,
                        ytd-companion-slot-renderer,
                        ytd-banner-promo-renderer,
                        ytd-statement-banner-renderer,
                        #masthead-ad,
                        #player-ads,
                        ytd-player-legacy-desktop-watch-ads-renderer,
                        ytd-engagement-panel-section-list-renderer[target-id="engagement-panel-ads"],
                        ytd-merch-shelf-renderer,
                        .ytp-ad-module,
                        .ytp-ad-overlay-container,
                        .ytp-ad-message-container,
                        .ytp-ad-player-overlay-layout,
                        tp-yt-paper-dialog:has(ytd-enforcement-message-view-model),
                        #companion {
                            display: none !important;
                        }
                    `);

                    if (window.__searchYtShieldInterval) clearInterval(window.__searchYtShieldInterval);
                    window.__searchYtShieldInterval = setInterval(() => {
                        if (!window.__searchShieldActive) {
                            clearInterval(window.__searchYtShieldInterval);
                            window.__searchYtShieldInterval = 0;
                            return;
                        }

                        const enforcement = document.querySelector('tp-yt-paper-dialog ytd-enforcement-message-view-model');
                        if (enforcement) {
                            enforcement.closest('tp-yt-paper-dialog')?.remove();
                            const vid = document.querySelector('video.html5-main-video');
                            if (vid && vid.paused) {
                                try { vid.play().catch(() => {}); } catch {}
                            }
                        }

                        const player = document.querySelector('.html5-video-player.ad-showing, .html5-video-player.ad-interrupting');
                        const video = document.querySelector('.html5-video-player video.html5-main-video');
                        if (player && video) {
                            if (!video.__searchSavedMute) {
                                video.__searchSavedMute = { muted: video.muted };
                            }
                            video.muted = true;
                            const skipBtn = document.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-ad-skip-button-slot button');
                            if (skipBtn) skipBtn.click();
                            if (video.readyState >= 1 && Number.isFinite(video.duration) && video.duration > 0.25 && video.currentTime < video.duration - 0.1) {
                                video.currentTime = video.duration - 0.05;
                            }
                            if (video.playbackRate < 16) video.playbackRate = 16;
                        } else if (video && video.__searchSavedMute) {
                            video.muted = !!video.__searchSavedMute.muted;
                            video.playbackRate = 1;
                            delete video.__searchSavedMute;
                        }

                        const errEl = document.querySelector('#movie_player .ytp-error');
                        const moviePlayer = document.getElementById('movie_player');
                        if (errEl && moviePlayer && typeof moviePlayer.loadVideoById === 'function') {
                            const vid = new URLSearchParams(location.search).get('v');
                            if (vid && moviePlayer.__searchRecoveredVid !== vid) {
                                moviePlayer.__searchRecoveredVid = vid;
                                try { moviePlayer.loadVideoById(vid); } catch {}
                            }
                        }
                    }, 250);
                }

                // 2. Facebook Sponsored right-rail & feed hiding (DOM observer)
                if (host === 'facebook.com' || host.endsWith('.facebook.com')) {
                    let fbTimer = null;
                    const hideSponsored = () => {
                        if (!window.__searchShieldActive) return;

                        const rail = document.querySelector('div[role="complementary"]');
                        if (rail) {
                            const spans = rail.querySelectorAll('span, h2, h3');
                            for (const el of spans) {
                                if ((el.textContent || '').trim() !== 'Sponsored') continue;
                                let box = el.parentElement;
                                for (let i = 0; i < 6 && box && box !== rail; i++) {
                                    const txt = box.textContent || '';
                                    if (txt.length > 800 || /Contacts|Group chats|Birthdays/i.test(txt)) break;
                                    if (box.querySelector('a[href^="http"], a[href*="/ads/"], img')) {
                                        const parent = box.parentElement;
                                        if (!parent || parent === rail || (parent.textContent || '').length > 900 || /Contacts/i.test(parent.textContent || '')) {
                                            box.style.setProperty('display', 'none', 'important');
                                            break;
                                        }
                                    }
                                    box = box.parentElement;
                                }
                            }
                        }

                        const markers = document.querySelectorAll('div[role="article"] a[href*="/ads/about"], div[role="article"] a[aria-label="Sponsored"]');
                        for (const m of markers) {
                            const article = m.closest('div[role="article"]');
                            if (article) article.style.setProperty('display', 'none', 'important');
                        }
                    };

                    const scheduleHide = () => {
                        if (fbTimer) return;
                        fbTimer = setTimeout(() => {
                            fbTimer = null;
                            hideSponsored();
                        }, 250);
                    };

                    const attachFb = () => {
                        hideSponsored();
                        if (window.__searchFbShieldObserver) {
                            try { window.__searchFbShieldObserver.disconnect(); } catch {}
                            window.__searchFbShieldObserver = null;
                        }
                        if (document.body) {
                            const obs = new MutationObserver(scheduleHide);
                            obs.observe(document.body, { childList: true, subtree: true });
                            window.__searchFbShieldObserver = obs;
                        }
                    };
                    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', attachFb, { once: true });
                    else attachFb();
                }

                // 3. Reddit & X promoted slots
                if (host === 'reddit.com' || host.endsWith('.reddit.com')) {
                    injectCss('__search_reddit_shield', `
                        shreddit-ad-post,
                        shreddit-comments-page-ad,
                        shreddit-dynamic-ad-link,
                        .promotedlink {
                            display: none !important;
                        }
                    `);
                }

                if (host === 'x.com' || host.endsWith('.x.com') || host === 'twitter.com' || host.endsWith('.twitter.com')) {
                    injectCss('__search_x_shield', `
                        [data-testid="cellInnerDiv"]:has([data-testid="placementTracking"]) {
                            display: none !important;
                        }
                    `);
                }
            })();
            """;

        return template.Replace("__ALLOWLIST_JSON__", encodedAllowlist, StringComparison.Ordinal);
    }
}
