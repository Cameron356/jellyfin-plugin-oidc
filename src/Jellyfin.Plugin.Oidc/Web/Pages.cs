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
        [hidden] { display: none !important; }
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
    /// The script served at <c>/sso/login.js</c>. It adds the sign-in button to
    /// the web client's login page. In a browser the button navigates to
    /// <c>/sso/start</c>; in an app shell it starts a Quick Connect request for
    /// the app's own device, opens the system browser at
    /// <c>/sso/link?code=…</c>, and finishes the app's sign-in when the browser
    /// approves the code.
    /// </summary>
    /// <param name="buttonText">Configured button text.</param>
    /// <param name="enabled">Whether the administrator enabled the button.</param>
    /// <param name="linkBase">Public base URL (empty to use the page's origin).</param>
    /// <returns>JavaScript.</returns>
    public static string LoginScript(string buttonText, bool enabled, string linkBase)
    {
        const string template = """
            /* Jellyfin OIDC sign-in button. Served by the OIDC plugin; no secrets are embedded. */
            (function () {
              "use strict";

              var settings = %%SETTINGS%%;
              if (!settings || settings.enabled !== true) {
                return;
              }

              var POLL_MS = 5000;
              var MAX_WAIT_MS = 10 * 60 * 1000;
              var state = { busy: false, cancelled: false, secret: null, timer: null, status: null };

              function isAppShell() {
                var shell = window.NativeShell;
                if (shell) {
                  if (typeof shell.openUrl === "function") return true;
                  if (shell.AppHost) return true;
                }
                if (window.NativeInterface && typeof window.NativeInterface.openUrl === "function") return true;
                if (window.jmpInfo) return true;
                var ua = navigator.userAgent || "";
                return /(^|[^A-Za-z])Jellyfin([\/ ]|$)/i.test(ua) || /Jellyfin(Android|Mobile|Desktop)/i.test(ua);
              }

              function apiClient() {
                return window.ApiClient || null;
              }

              function startUrl() {
                return settings.startUrl || "/sso/start";
              }

              function linkUrl(code) {
                var base = typeof settings.linkBase === "string" ? settings.linkBase : "";
                if (!/^https?:\/\//i.test(base)) {
                  base = window.location && window.location.origin ? window.location.origin : "";
                }
                base = base.replace(/\/+$/, "");
                return base + "/sso/link?code=" + encodeURIComponent(code);
              }

              function openExternal(url) {
                var shell = window.NativeShell;
                if (shell && typeof shell.openUrl === "function") {
                  shell.openUrl(url);
                  return;
                }
                window.open(url, "_blank", "noopener");
              }

              function setStatus(text) {
                if (!state.status) return;
                state.status.hidden = false;
                state.status.textContent = text || "";
              }

              function clearStatus() {
                if (!state.status) return;
                state.status.hidden = true;
                state.status.textContent = "";
              }

              function showWaiting(code) {
                if (!state.status) return;
                state.status.hidden = false;
                state.status.textContent = "";

                var line = document.createElement("div");
                line.textContent = "Finish signing in in your browser…";
                var codeLine = document.createElement("div");
                codeLine.style.fontSize = "1.7rem";
                codeLine.style.fontWeight = "700";
                codeLine.style.letterSpacing = ".35rem";
                codeLine.style.margin = ".4rem 0";
                codeLine.textContent = code;
                var cancel = document.createElement("button");
                cancel.type = "button";
                cancel.className = "emby-button raised cancel block";
                cancel.textContent = "Cancel";
                cancel.addEventListener("click", cancelFlow);

                state.status.appendChild(line);
                state.status.appendChild(codeLine);
                state.status.appendChild(cancel);
              }

              function setBusy(busy) {
                var button = document.getElementById("oidc-login-button");
                if (button) button.disabled = busy;
              }

              function stopPolling() {
                if (state.timer !== null) {
                  window.clearInterval(state.timer);
                  state.timer = null;
                }
              }

              function cancelFlow() {
                state.cancelled = true;
                state.secret = null;
                stopPolling();
                state.busy = false;
                setBusy(false);
                clearStatus();
              }

              function storeCredentials(result) {
                var credentials = null;
                try {
                  credentials = JSON.parse(localStorage.getItem("jellyfin_credentials") || "null");
                } catch (e) {
                  credentials = null;
                }
                var server = credentials && credentials.Servers && credentials.Servers[0];
                if (server) {
                  server.AccessToken = result.AccessToken;
                  server.UserId = result.User.Id;
                  if (!server.Id && result.ServerId) server.Id = result.ServerId;
                  localStorage.setItem("jellyfin_credentials", JSON.stringify(credentials));
                }
                var serverId = (result.User && result.User.ServerId) || (server && server.Id) || result.ServerId;
                if (serverId) {
                  var entry = {};
                  for (var key in result.User) {
                    if (Object.prototype.hasOwnProperty.call(result.User, key)) entry[key] = result.User[key];
                  }
                  entry.EnableAutoLogin = true;
                  localStorage.setItem("user-" + result.User.Id + "-" + serverId, JSON.stringify(entry));
                }
                localStorage.setItem("enableAutoLogin", "true");
              }

              function finish(api) {
                setStatus("Finishing sign-in…");
                api.quickConnect(state.secret).then(function (result) {
                  state.secret = null;
                  if (!result || !result.User || !result.AccessToken) throw new Error("no session");
                  try { storeCredentials(result); } catch (e) { /* the ApiClient already stored it */ }
                  if (window.Dashboard && typeof window.Dashboard.onServerChanged === "function") {
                    try { window.Dashboard.onServerChanged(result.User.Id, result.AccessToken, api); } catch (e) { }
                  }
                  window.location.replace("/web/index.html");
                }).catch(function () {
                  state.busy = false;
                  setBusy(false);
                  setStatus("The sign-in did not complete. Try again.");
                });
              }

              function poll(api) {
                stopPolling();
                var deadline = Date.now() + MAX_WAIT_MS;
                state.timer = window.setInterval(function () {
                  if (!state.secret || state.cancelled) return;
                  if (Date.now() > deadline) {
                    stopPolling();
                    state.busy = false;
                    setBusy(false);
                    setStatus("That sign-in expired. Try again.");
                    return;
                  }
                  api.getJSON(api.getUrl("/QuickConnect/Connect?Secret=" + encodeURIComponent(state.secret)))
                    .then(function (result) {
                      if (state.cancelled) return;
                      if (result && result.Authenticated === true) {
                        stopPolling();
                        finish(api);
                      }
                    })
                    .catch(function () {
                      if (state.cancelled) return;
                      stopPolling();
                      state.secret = null;
                      state.busy = false;
                      setBusy(false);
                      setStatus("That code expired or was cancelled. Try again.");
                    });
                }, POLL_MS);
              }

              function onClick() {
                if (state.busy) return;

                if (!isAppShell()) {
                  window.location.assign(startUrl());
                  return;
                }

                var api = apiClient();
                if (!api || typeof api.ajax !== "function" || typeof api.getUrl !== "function") {
                  window.location.assign(startUrl());
                  return;
                }

                state.busy = true;
                state.cancelled = false;
                setBusy(true);
                setStatus("Contacting Jellyfin…");

                api.ajax({ type: "POST", url: api.getUrl("/QuickConnect/Initiate") }, true)
                  .then(function (response) { return response.json(); })
                  .then(function (data) {
                    var code = data && data.Code !== undefined ? String(data.Code) : "";
                    if (!data || !data.Secret || !/^[0-9]{6}$/.test(code)) {
                      throw new Error("malformed response");
                    }
                    state.secret = String(data.Secret);
                    showWaiting(code);
                    openExternal(linkUrl(code));
                    poll(api);
                  })
                  .catch(function () {
                    state.busy = false;
                    setBusy(false);
                    setStatus("Could not start signing in. Try again.");
                  });
              }

              function ensureButton() {
                if (!document.body) return;
                var host = document.querySelector("#loginPage .readOnlyContent")
                  || document.querySelector(".readOnlyContent");
                if (!host) return;
                if (document.getElementById("oidc-login-button")) return;

                var wrap = document.createElement("div");
                wrap.className = "oidc-login-button-container";
                wrap.style.marginTop = "1em";

                var button = document.createElement("button");
                button.type = "button";
                button.id = "oidc-login-button";
                button.className = "emby-button raised block";
                button.style.width = "100%";
                button.textContent = settings.buttonText || "Sign in";
                button.addEventListener("click", onClick);

                state.status = document.createElement("div");
                state.status.id = "oidc-login-status";
                state.status.className = "fieldDescription";
                state.status.hidden = true;

                wrap.appendChild(button);
                wrap.appendChild(state.status);
                host.insertBefore(wrap, host.firstChild);
              }

              if (document.readyState === "loading") {
                document.addEventListener("DOMContentLoaded", ensureButton);
              } else {
                ensureButton();
              }
              if (document.body) {
                new MutationObserver(ensureButton).observe(document.body, { childList: true, subtree: true });
              }
            })();
            """;

        var settings = JsonSerializer.Serialize(new
        {
            enabled,
            buttonText = string.IsNullOrWhiteSpace(buttonText) ? "Sign in" : buttonText,
            linkBase = linkBase ?? string.Empty,
            startUrl = "/sso/start",
        }, ScriptJson);

        return template.Replace("%%SETTINGS%%", settings, StringComparison.Ordinal);
    }

    /// <summary>
    /// The TV-link page when nobody is signed in.
    /// </summary>
    /// <param name="buttonText">Configured button text.</param>
    /// <param name="code">Optional six-digit code to carry through sign-in.</param>
    /// <returns>HTML.</returns>
    public static string LinkSignIn(string buttonText, string? code = null)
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

        var returnUrl = "/sso/link";
        var safeCode = QuickConnectCode.Normalize(code);
        if (safeCode is not null)
        {
            returnUrl += "?code=" + safeCode;
        }

        var start = "/sso/start?returnUrl=" + Uri.EscapeDataString(returnUrl);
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
    /// <param name="code">Optional six-digit code to pre-fill.</param>
    /// <param name="codeFromUrl">Whether the pre-filled code arrived in the URL.</param>
    /// <param name="buttonText">Configured sign-in button text, used in the link warning.</param>
    /// <returns>HTML.</returns>
    public static string LinkForm(
        LinkSession session,
        string csrfToken,
        string? code = null,
        bool codeFromUrl = false,
        string? buttonText = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        var safeCode = QuickConnectCode.Normalize(code) ?? string.Empty;
        var fromUrl = codeFromUrl && safeCode.Length > 0;
        var submitHidden = fromUrl ? " hidden" : string.Empty;
        var signInLabel = string.IsNullOrWhiteSpace(buttonText)
            ? "Sign in with single sign-on"
            : buttonText.Trim();
        var linkWarning =
            "Only continue if you just tapped " + signInLabel + " in your own Jellyfin app. "
            + "If someone sent you this link, stop.";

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
                   placeholder="000000" autocomplete="one-time-code" aria-label="6-digit code" autofocus required value="">
            <div id="lookup" class="notice info" hidden></div>
            <div id="lookup-error" class="notice bad" hidden></div>
            <div id="confirm" hidden>
                <div id="url-warning" class="notice bad" hidden>
                    %%LINKWARNING%%
                </div>
                <p>Sign in <span id="device" class="device">this device</span> as <strong>%%USERNAME%%</strong>?</p>
                <p id="device-detail" class="muted"></p>
                <p id="request-age" class="muted"></p>
                <div class="row">
                    <button type="button" id="cancel" class="button secondary">Cancel</button>
                    <button type="button" id="approve" class="button">Yes, sign in</button>
                </div>
            </div>
            <div id="submit-row" class="row"%%SUBMITHIDDEN%%>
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
            const deviceDetailEl = document.getElementById('device-detail');
            const ageEl = document.getElementById('request-age');
            const urlWarning = document.getElementById('url-warning');
            const initialCode = %%INITIAL%%;
            let codeFromUrl = %%FROMURL%%;
            let confirmClicked = false;
            let lastLookedUp = null;
            let timer = null;

            function resetConfirm() {
                confirm.hidden = true;
                submitRow.hidden = false;
                lookup.hidden = true;
                lookupError.hidden = true;
                urlWarning.hidden = true;
                confirmClicked = false;
                lastLookedUp = null;
            }

            function showLookupError(message, fromUrl) {
                lookup.hidden = true;
                lookupError.hidden = false;
                lookupError.textContent = message;
                confirm.hidden = true;
                urlWarning.hidden = true;
                codeFromUrl = false;
                if (fromUrl) input.value = '';
                submitRow.hidden = false;
                lastLookedUp = null;
            }

            async function doLookup(code, fromUrl) {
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
                        showLookupError(
                            data.message || 'That code was not found or has expired. Check the TV and try again.',
                            fromUrl);
                        return;
                    }
                    if (fromUrl && data.fresh !== true) {
                        showLookupError('That link is out of date. Type the code shown on the device.', true);
                        return;
                    }
                    lookup.hidden = true;
                    if (fromUrl) input.value = code;
                    codeFromUrl = fromUrl;
                    deviceEl.textContent = data.device || 'this device';
                    deviceDetailEl.textContent =
                        'Device: ' + (data.deviceName || 'unknown device') +
                        ' · App: ' + (data.appName || 'unknown app');
                    ageEl.textContent = data.ageText || 'Requested at an unknown time.';
                    urlWarning.hidden = !codeFromUrl;
                    submitRow.hidden = true;
                    confirm.hidden = false;
                } catch (e) {
                    showLookupError('Could not check the code. Please try again.', fromUrl);
                }
            }

            input.addEventListener('input', () => {
                input.value = input.value.replace(/[^0-9]/g, '').slice(0, 6);
                // Anything the user types is a typed code, not a code handed
                // to them in a link.
                codeFromUrl = false;
                resetConfirm();
                clearTimeout(timer);
                if (input.value.length === 6) {
                    timer = setTimeout(() => doLookup(input.value.trim(), false), 150);
                }
            });

            document.getElementById('cancel').addEventListener('click', () => {
                codeFromUrl = false;
                input.value = '';
                resetConfirm();
                input.focus();
            });

            document.getElementById('approve').addEventListener('click', () => {
                // The Yes button is deliberately not a submit button: it sets
                // the confirmation flag and asks the form to submit, so an
                // implicit Enter press cannot use it for a URL code.
                confirmClicked = true;
                if (typeof form.requestSubmit === 'function') {
                    form.requestSubmit();
                } else {
                    form.submit();
                }
            });

            form.addEventListener('submit', (event) => {
                // A URL-supplied code may only be submitted with the "Yes,
                // sign in" button, after the warning and the request details
                // have been shown. Continue is hidden until then, and Enter is
                // refused here as well.
                if (codeFromUrl && !confirmClicked) {
                    event.preventDefault();
                    return;
                }

                if (input.value.length !== 6) {
                    event.preventDefault();
                    lookupError.hidden = false;
                    lookupError.textContent = 'Enter the 6-digit code shown on the TV.';
                }
            });

            // The URL code is not put into the input server-side. This
            // rate-limited lookup decides whether it is fresh enough to show,
            // and only then is it filled in.
            if (initialCode) {
                doLookup(initialCode, true);
            }
            </script></body></html>
            """;

        return template
            .Replace("%%STYLE%%", SharedStyle, StringComparison.Ordinal)
            .Replace("%%USERNAME%%", Encode(session.Username), StringComparison.Ordinal)
            .Replace("%%CSRF%%", Encode(csrfToken), StringComparison.Ordinal)
            .Replace("%%INITIAL%%", ScriptString(safeCode), StringComparison.Ordinal)
            .Replace("%%FROMURL%%", fromUrl ? "true" : "false", StringComparison.Ordinal)
            .Replace("%%SUBMITHIDDEN%%", submitHidden, StringComparison.Ordinal)
            .Replace("%%LINKWARNING%%", Encode(linkWarning), StringComparison.Ordinal);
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
