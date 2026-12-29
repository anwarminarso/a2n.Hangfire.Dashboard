(function () {
    'use strict';

    // Generic, namespaced UI-preference store backed by localStorage.
    // Mirrors the pattern used by themeManager so dashboard components can persist small,
    // non-sensitive view preferences (toggles, expanded/collapsed panels, last-selected tabs).
    // Keys are prefixed to avoid colliding with host-app localStorage entries.

    var PREFIX = 'hf:';

    function safeGet(key) {
        try {
            return localStorage.getItem(PREFIX + key);
        } catch (e) {
            // localStorage can throw in private mode / when disabled — degrade gracefully.
            return null;
        }
    }

    function safeSet(key, value) {
        try {
            localStorage.setItem(PREFIX + key, value);
        } catch (e) {
            // Ignore quota / access errors; the preference simply won't persist.
        }
    }

    window.dashboardPrefs = {
        // Returns the stored string, or the provided fallback when absent.
        get: function (key, fallback) {
            var v = safeGet(key);
            return v === null ? (fallback === undefined ? null : fallback) : v;
        },
        set: function (key, value) {
            safeSet(key, value);
        },
        // Boolean convenience helpers. Stored as "1" / "0".
        getBool: function (key, fallback) {
            var v = safeGet(key);
            if (v === null) return !!fallback;
            return v === '1' || v === 'true';
        },
        setBool: function (key, value) {
            safeSet(key, value ? '1' : '0');
        },
        // Returns the browser's IANA time-zone id (e.g. "Asia/Jakarta"), or an empty
        // string when the runtime cannot report one. Used to seed the heatmap "View TZ"
        // selection on first load before any explicit user choice is persisted.
        getBrowserTimeZone: function () {
            try {
                var tz = Intl.DateTimeFormat().resolvedOptions().timeZone;
                return tz || '';
            } catch (e) {
                return '';
            }
        }
    };

    // The language menu. A cookie, because the server chooses the language while it renders the page.
    // It is limited to the dashboard's path, without the last slash: a cookie for /hangfire/ isn't sent
    // with a request for /hangfire. Without a culture the choice is removed.
    window.dashboardLanguage = {
        set: function (cookie, culture) {
            document.cookie = cookie + '=' + encodeURIComponent(culture || '')
                + '; path=' + (new URL(document.baseURI).pathname.replace(/\/$/, '') || '/')
                + '; max-age=' + (culture ? 31536000 : 0)
                + '; samesite=lax' + (location.protocol === 'https:' ? '; secure' : '');
            location.reload();
        }
    };

    // Generic, eval-free client-side file download helper. Used by dashboard pages (e.g. the
    // Schedule Heatmap CSV export) to save a server-generated text payload as a file without a
    // round-trip download endpoint. Creates a Blob, points a transient <a download> at an object
    // URL, clicks it, and revokes the URL. Returns true on success, false when the browser cannot
    // perform the download so callers can degrade gracefully.
    window.dashboardFile = {
        downloadText: function (filename, text, mime) {
            try {
                var blob = new Blob([text == null ? '' : text], {
                    type: (mime || 'text/plain') + ';charset=utf-8'
                });
                var url = URL.createObjectURL(blob);
                var a = document.createElement('a');
                a.href = url;
                a.download = filename || 'download.txt';
                a.style.display = 'none';
                document.body.appendChild(a);
                a.click();
                document.body.removeChild(a);
                // Revoke on the next tick so the click has a chance to start the download.
                setTimeout(function () { URL.revokeObjectURL(url); }, 0);
                return true;
            } catch (e) {
                return false;
            }
        }
    };
})();
