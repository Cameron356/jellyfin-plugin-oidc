using System;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using Jellyfin.Plugin.Oidc.Auth;

namespace Jellyfin.Plugin.Oidc.Web;

/// <summary>
/// Renders the small standalone pages served by the plugin (callback, TV link,
/// plain messages). All markup is generated here; there are no external assets.
/// Templates are plain raw strings with %%PLACEHOLDER%% markers so that the
/// JavaScript and CSS braces need no escaping.
/// </summary>
public static class Pages
{
    private const string SharedStyle = """
        :root { color-scheme: dark; }
        * { box-sizing: border-box; }
        body {
            margin: 0; min-height: 100vh; display: flex; align-items: center; justify-content: center;
            background: #0f1014; color: #e6e6e6;
            font-family: system-ui, -apple-system, "Segoe UI", Roboto, sans-serif;
            padding: 1.25rem;
        }
        .card {
            width: 100%; max-width: 26rem; background: #191b21; border: 1px solid #2b2f39;
            border-radius: 14px; padding: 1.5rem; box-shadow: 0 10px 30px rgba(0,0,0,.35);
        }
        h1 { font-size: 1.35rem; margin: 0 0 .75rem; }
        p { line-height: 1.5; color: #c3c7d1; margin: .6rem 0; }
        .muted { color: #8b91a0; font-size: .9rem; }
        .ok h1 { color: #6ee7a8; }
        .bad h1 { color: #ff8b8b; }
        a { color: #8ab4ff; }
        .button {
            display: inline-block; background: #4f6ef7; color: #fff; text-decoration: none;
            border: 0; border-radius: 10px; padding: .85rem 1.1rem; font-size: 1rem; font-weight: 600;
            cursor: pointer; text-align: center; width: 100%;
        }
        .button.secondary { background: #2b2f39; color: #e6e6e6; }
        .button:disabled { opacity: .5; cursor: default; }
        .button.block { display: block; width: 100%; }
        .code-input {
            width: 100%; margin: 1rem 0 .5rem; padding: .9rem 1rem; font-size: 2rem;
            letter-spacing: .6rem; text-align: center; font-variant-numeric: tabular-nums;
            border-radius: 12px; border: 2px solid #3a3f4c; background: #101218; color: #fff;
        }
        .code-input:focus { outline: none; border-color: #4f6ef7; }
        .row { display: flex; gap: .6rem; margin-top: 1rem; }
        .row > * { flex: 1; }
        .notice { border-radius: 10px; padding: .8rem 1rem; margin-top: 1rem; font-size: .95rem; white-space: pre-wrap; }
        .notice.info { background: #1d2536; color: #bcd0ff; }
        .notice.bad { background: #35201f; color: #ffb3b3; }
        .device { font-weight: 600; color: #fff; }
        code { background: #101218; padding: .1rem .35rem; border-radius: 5px; }
        """;

    /// <summary>
    /// Serializer used for values placed inside a script block. The encoder is
    /// stated explicitly so that a change to the default encoder cannot quietly
    /// reintroduce a script breakout.
    /// </summary>
    private static readonly JsonSerializerOptions ScriptJson = new()
    {
        Encoder = JavaScriptEncoder.Default,
    };

    /// <summary>
    /// Turns a value into a JavaScript string literal that cannot end the
    /// surrounding script block.
    /// </summary>
    /// <param name="value">The value to embed.</param>
    /// <returns>A quoted, HTML-safe JSON string.</returns>
    public static string ScriptString(string value) =>
        JsonSerializer.Serialize(value ?? string.Empty, ScriptJson);

    /// <summary>
    /// A plain message page.
    /// </summary>
    /// <param name="title">Page heading.</param>
    /// <param name="message">Body text.</param>
    /// <param name="success">Whether to style it as success.</param>
    /// <param name="buttonText">Optional button text.</param>
    /// <param name="buttonUrl">Optional button URL.</param>
    /// <returns>HTML.</returns>
    public static string Message(string title, string message, bool success = false, string? buttonText = null, string? buttonUrl = null)
    {
        const string template = """
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>%%TITLE%%</title><style>%%STYLE%%</style></head>
            <body><main class="card %%CLASS%%">
            <h1>%%TITLE%%</h1>
            <p>%%MESSAGE%%</p>
            %%BUTTON%%
            </main></body></html>
            """;

        var button = string.IsNullOrEmpty(buttonText) || string.IsNullOrEmpty(buttonUrl)
            ? string.Empty
            : $"<p><a class=\"button block\" href=\"{Encode(buttonUrl)}\">{Encode(buttonText)}</a></p>";

        return template
            .Replace("%%STYLE%%", SharedStyle, StringComparison.Ordinal)
            .Replace("%%TITLE%%", Encode(title), StringComparison.Ordinal)
            .Replace("%%MESSAGE%%", Encode(message), StringComparison.Ordinal)
            .Replace("%%CLASS%%", success ? "ok" : "bad", StringComparison.Ordinal)
            .Replace("%%BUTTON%%", button, StringComparison.Ordinal);
    }

    /// <summary>
    /// The page the provider redirects back to. It borrows the Jellyfin web
    /// client's localStorage initialisation and then asks the server to finish
    /// the sign-in, so no token ever appears in a URL.
    /// </summary>
    /// <param name="handle">Opaque flow handle.</param>
    /// <param name="returnUrl">Local path to return to.</param>
    /// <returns>HTML.</returns>
    public static string Callback(string handle, string returnUrl)
    {
        const string template = """
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Signing in…</title><style>%%STYLE%%</style></head>
            <body><main class="card">
            <h1 id="title">Signing you in…</h1>
            <p id="status" class="muted">Talking to Jellyfin.</p>
            <p id="error" class="notice bad" hidden></p>
            <p id="pending" class="notice info" hidden></p>
            <noscript><p>JavaScript is required to finish signing in.</p></noscript>
            </main>
            <iframe id="jf" sandbox="allow-same-origin allow-scripts allow-forms" style="position:absolute;width:0;height:0;border:0" title="Jellyfin"></iframe>
            <script>
            const handle = %%HANDLE%%;
            const returnUrl = %%RETURN%%;
            const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
            const statusEl = document.getElementById('status');
            const errorEl = document.getElementById('error');

            function showError(message) {
                statusEl.hidden = true;
                errorEl.hidden = false;
                errorEl.textContent = message;
            }

            function randomDeviceId() {
                if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
                return 'oidc-' + Math.random().toString(36).slice(2) + Date.now().toString(36);
            }

            function deviceName() {
                const ua = navigator.userAgent;
                if (/Android/i.test(ua)) return 'Android Browser';
                if (/iPhone|iPad|iPod/i.test(ua)) return 'iOS Browser';
                if (/Windows/i.test(ua)) return 'Windows Browser';
                if (/Macintosh/i.test(ua)) return 'Mac Browser';
                if (/Linux/i.test(ua)) return 'Linux Browser';
                return 'Web Browser';
            }

            async function main() {
                try {
                    // Let the stock web client create its device id and the
                    // credentials container exactly as it normally would.
                    localStorage.removeItem('jellyfin_credentials');
                    document.getElementById('jf').src = '/web/index.html';

                    const deadline = Date.now() + 8000;
                    while (Date.now() < deadline) {
                        const device = localStorage.getItem('_deviceId2');
                        const raw = localStorage.getItem('jellyfin_credentials');
                        if (device && raw) {
                            try {
                                const parsed = JSON.parse(raw);
                                if (parsed && parsed.Servers && parsed.Servers[0] && parsed.Servers[0].Id) break;
                            } catch (e) { /* keep waiting */ }
                        }
                        await sleep(100);
                    }

                    const deviceId = localStorage.getItem('_deviceId2') || randomDeviceId();
                    const response = await fetch('/sso/complete', {
                        method: 'POST',
                        credentials: 'same-origin',
                        headers: { 'Content-Type': 'application/json' },
                        body: JSON.stringify({
                            handle: handle,
                            deviceId: deviceId,
                            deviceName: deviceName(),
                            appName: 'Jellyfin Web',
                            appVersion: 'web'
                        })
                    });

                    let data = null;
                    try { data = await response.json(); } catch (e) { /* handled below */ }
                    if (response.ok && data && data.pending) {
                        statusEl.hidden = true;
                        errorEl.hidden = true;
                        document.getElementById('title').textContent = 'Waiting for approval';
                        const pendingEl = document.getElementById('pending');
                        pendingEl.hidden = false;
                        pendingEl.textContent = data.message || 'Your sign-in is waiting for the server owner to approve it.';
                        return;
                    }
                    if (!response.ok || !data || !data.accessToken) {
                        showError((data && data.message) || 'Sign-in failed. Please try again.');
                        return;
                    }

                    let credentials = null;
                    try { credentials = JSON.parse(localStorage.getItem('jellyfin_credentials') || 'null'); } catch (e) { credentials = null; }
                    if (!credentials || !credentials.Servers || !credentials.Servers.length) {
                        credentials = { Servers: [{ Id: data.serverId, ManualAddress: window.location.origin, DateLastAccessed: Date.now(), LastConnectionMode: 1, Name: 'Jellyfin', AccessToken: '', UserId: '' }] };
                    }
                    const server = credentials.Servers[0];
                    server.AccessToken = data.accessToken;
                    server.UserId = data.user.id;
                    if (!server.Id) server.Id = data.serverId;
                    if (!server.ManualAddress) server.ManualAddress = window.location.origin;
                    localStorage.setItem('jellyfin_credentials', JSON.stringify(credentials));

                    const userKey = 'user-' + data.user.id + '-' + (data.user.serverId || server.Id);
                    localStorage.setItem(userKey, JSON.stringify(Object.assign({}, data.user, { EnableAutoLogin: true })));
                    localStorage.setItem('enableAutoLogin', 'true');

                    window.location.replace(returnUrl || '/web/index.html');
                } catch (e) {
                    showError('Sign-in failed: ' + (e && e.message ? e.message : 'unknown error'));
                }
            }

            main();
            </script></body></html>
            """;

        return template
            .Replace("%%STYLE%%", SharedStyle, StringComparison.Ordinal)
            .Replace("%%HANDLE%%", ScriptString(handle), StringComparison.Ordinal)
            .Replace("%%RETURN%%", ScriptString(returnUrl), StringComparison.Ordinal);
    }

    /// <summary>
    /// The TV-link page when nobody is signed in.
    /// </summary>
    /// <param name="buttonText">Configured button text.</param>
    /// <returns>HTML.</returns>
    public static string LinkSignIn(string buttonText)
    {
        const string template = """
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Link a TV</title><style>%%STYLE%%</style></head>
            <body><main class="card">
            <h1>Link a TV</h1>
            <p>Sign in with your identity provider first. After that you can enter the code your TV shows.</p>
            <p><a class="button block" href="%%START%%">%%BUTTON%%</a></p>
            <p class="muted">Your TV will show a 6-digit Quick Connect code while it waits.</p>
            </main></body></html>
            """;

        var start = "/sso/start?returnUrl=" + Uri.EscapeDataString("/sso/link");
        return template
            .Replace("%%STYLE%%", SharedStyle, StringComparison.Ordinal)
            .Replace("%%START%%", Encode(start), StringComparison.Ordinal)
            .Replace("%%BUTTON%%", Encode(buttonText), StringComparison.Ordinal);
    }

    /// <summary>
    /// The TV-link form.
    /// </summary>
    /// <param name="session">The signed-in session.</param>
    /// <param name="csrfToken">CSRF token bound to the session.</param>
    /// <returns>HTML.</returns>
    public static string LinkForm(LinkSession session, string csrfToken)
    {
        ArgumentNullException.ThrowIfNull(session);

        const string template = """
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Link a TV</title><style>%%STYLE%%</style></head>
            <body><main class="card">
            <h1>Link a TV</h1>
            <p>Signed in as <strong>%%USERNAME%%</strong>. <a href="/sso/link/logout">Not you?</a></p>
            <p>On the TV, open Jellyfin and choose <strong>Quick Connect</strong> (or "sign in with a code"). Enter the 6-digit code it shows:</p>
            <form id="link-form" method="post" action="/sso/link" autocomplete="off">
            <input type="hidden" name="csrf" value="%%CSRF%%">
            <input id="code" class="code-input" name="code" inputmode="numeric" pattern="[0-9]{6}" maxlength="6"
                   placeholder="000000" autocomplete="one-time-code" aria-label="6-digit code" autofocus required>
            <div id="lookup" class="notice info" hidden></div>
            <div id="lookup-error" class="notice bad" hidden></div>
            <div id="confirm" hidden>
                <p>Sign in <span id="device" class="device">this device</span> as <strong>%%USERNAME%%</strong>?</p>
                <div class="row">
                    <button type="button" id="cancel" class="button secondary">Cancel</button>
                    <button type="submit" id="approve" class="button">Yes, sign in</button>
                </div>
            </div>
            <div id="submit-row" class="row">
                <button type="submit" class="button block">Continue</button>
            </div>
            </form>
            <p class="muted">Only approve a code you can see on your own TV.</p>
            </main>
            <script>
            const form = document.getElementById('link-form');
            const input = document.getElementById('code');
            const lookup = document.getElementById('lookup');
            const lookupError = document.getElementById('lookup-error');
            const confirm = document.getElementById('confirm');
            const submitRow = document.getElementById('submit-row');
            const deviceEl = document.getElementById('device');
            let lastLookedUp = null;
            let timer = null;

            function resetConfirm() {
                confirm.hidden = true;
                submitRow.hidden = false;
                lookup.hidden = true;
                lookupError.hidden = true;
                lastLookedUp = null;
            }

            async function doLookup() {
                const code = input.value.trim();
                if (!/^[0-9]{6}$/.test(code) || code === lastLookedUp) return;
                lastLookedUp = code;
                lookupError.hidden = true;
                lookup.hidden = false;
                lookup.textContent = 'Looking up that code…';
                try {
                    const response = await fetch('/sso/link/lookup', {
                        method: 'POST',
                        credentials: 'same-origin',
                        headers: { 'Content-Type': 'application/json' },
                        body: JSON.stringify({ code: code })
                    });
                    const data = await response.json().catch(() => ({}));
                    if (!response.ok || !data.found) {
                        lookup.hidden = true;
                        lookupError.hidden = false;
                        lookupError.textContent = data.message || 'That code was not found or has expired. Check the TV and try again.';
                        confirm.hidden = true;
                        submitRow.hidden = false;
                        return;
                    }
                    lookup.hidden = true;
                    deviceEl.textContent = data.device || 'this device';
                    submitRow.hidden = true;
                    confirm.hidden = false;
                } catch (e) {
                    lookup.hidden = true;
                    lookupError.hidden = false;
                    lookupError.textContent = 'Could not check the code. Please try again.';
                }
            }

            input.addEventListener('input', () => {
                input.value = input.value.replace(/[^0-9]/g, '').slice(0, 6);
                resetConfirm();
                clearTimeout(timer);
                if (input.value.length === 6) timer = setTimeout(doLookup, 150);
            });

            document.getElementById('cancel').addEventListener('click', () => {
                input.value = '';
                resetConfirm();
                input.focus();
            });

            form.addEventListener('submit', (event) => {
                if (input.value.length !== 6) {
                    event.preventDefault();
                    lookupError.hidden = false;
                    lookupError.textContent = 'Enter the 6-digit code shown on the TV.';
                }
            });
            </script></body></html>
            """;

        return template
            .Replace("%%STYLE%%", SharedStyle, StringComparison.Ordinal)
            .Replace("%%USERNAME%%", Encode(session.Username), StringComparison.Ordinal)
            .Replace("%%CSRF%%", Encode(csrfToken), StringComparison.Ordinal);
    }

    /// <summary>
    /// The result page after a link attempt.
    /// </summary>
    /// <param name="success">Whether the link worked.</param>
    /// <param name="message">The message.</param>
    /// <returns>HTML.</returns>
    public static string LinkResult(bool success, string message)
    {
        var title = success ? "TV linked" : "Could not link the TV";
        return Message(title, message, success, "Back to Jellyfin", "/web/index.html");
    }

    private static string Encode(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
}
