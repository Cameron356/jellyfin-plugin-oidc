# Jellyfin OIDC Authentication

A small, self-contained plugin that lets users sign in to **Jellyfin 12.2** with **any OpenID Connect
provider** (Keycloak, Authentik, Entra ID, Okta, …), and includes a page for linking a TV through
Jellyfin's Quick Connect.

It was written because the archived `9p4/jellyfin-plugin-sso` carries a lot of unrelated and risky
configuration (SAML, account auto-creation, role-based demotion, account linking). This plugin deliberately
does much less:

* one provider, configured in the admin dashboard;
* accounts bound to the provider's immutable subject (`sub`), not to a username that can be changed;
* a new identity waits for an administrator to choose the Jellyfin account (the default), so a renamed
  provider account cannot claim somebody else's Jellyfin user;
* existing Jellyfin accounts only, unless account creation is explicitly enabled;
* admin can be granted by group, never taken away;
* no SAML, no account merging, no folders/Live TV policy rewriting.

Password sign-in keeps working exactly as before.

## Requirements

* Jellyfin **12.2.0** (.NET 10).
* A provider that supports OpenID Connect discovery (`<issuer>/.well-known/openid-configuration`), the
  authorization code flow with **PKCE S256**, and ID tokens signed with RSA/ECDSA keys published in a JWKS.
* HTTPS. Plain HTTP is accepted only for loopback and private-network issuers (useful for local testing).

## Install

Build (see [Development](#development)) or use a release, then copy these files into a folder under the
Jellyfin plugin directory, e.g. `<jellyfin-config>/plugins/OIDC/`:

```
Jellyfin.Plugin.Oidc.dll
Duende.IdentityModel.dll
Duende.IdentityModel.OidcClient.dll
Microsoft.IdentityModel.Abstractions.dll
Microsoft.IdentityModel.JsonWebTokens.dll
Microsoft.IdentityModel.Logging.dll
Microsoft.IdentityModel.Tokens.dll
Microsoft.Bcl.Cryptography.dll
```

The plugin folder may be called anything; Jellyfin loads every plugin assembly it finds. Restart Jellyfin and
open **Dashboard → Plugins → Single sign-on (OIDC)**.

The redirect URI to register at your provider is:

```
<your Jellyfin public URL>/sso/callback
```

## Settings

| Setting | Default | Notes |
|---|---|---|
| Issuer URL | – | Base URL of the provider. Discovery is read from it. |
| Client ID | – | Public or confidential client. |
| Client secret | empty | Empty means a public client using PKCE only. |
| Scopes | `openid profile email` | Space separated. Add your provider's group scope if it has one. `openid` is always requested. |
| Username claim | `preferred_username` | Used **once**, to find the Jellyfin account for the first sign-in. |
| Groups claim | `groups` | Array, repeated claim, or JSON-encoded array. |
| Allowed groups | empty | **Empty refuses everybody**, it does not mean "everyone". |
| Admin groups | empty | Members are granted the administrator flag. Nobody is ever demoted. |
| Login button text | `Sign in with single sign-on` | Used in the injected button, the link snippet and the TV page. |
| Show the sign-in button on the login page | off | Injects one button into the web client's login page. Works in a browser and in app shells. Needs File Transformation (or a one-line manual injection). See [Login button](#login-button). |
| First sign-in | **admin approval** | What happens when an identity has no stored link. See [Account binding](#account-binding). |
| Allow creating new users | off | When off, unknown usernames are refused and logged. |
| Require verified email | on | A missing or `false` `email_verified` claim refuses the sign-in. |
| Allow insecure cookies | off | Testing only: lets the TV-link cookies work over plain HTTP. |
| Public base URL | **required** | The public Jellyfin URL. Sign-in cannot start until it is set; see [Deployment notes](#deployment-notes). |

Group names are compared case-insensitively.

## Account binding

A Jellyfin account is bound to a provider identity: the issuer plus the `sub`
claim. The binding is stored in `account-links.json` next to the plugin settings
and is what decides who you are on every later sign-in.

Every later sign-in uses only the binding. The username claim is ignored, so
renaming the account at the provider keeps the same Jellyfin account and can
never move a sign-in to a different one.

### First sign-in: two modes

The **First sign-in** setting decides what happens when an identity has no
binding yet.

**Admin approval (default, recommended).** Nothing is signed in or linked. The
plugin runs the group, e-mail and account checks, then records a pending request
(provider username, e-mail, groups, subject and time) and shows *"Your sign-in is
waiting for the server owner to approve it."* The administrator sees the request
under **Dashboard → Plugins → Single sign-on (OIDC) → Pending sign-in requests**,
picks the Jellyfin user (the case-insensitive username match is pre-selected when
there is one) and approves or rejects it. Approving creates the binding; the
person then signs in again and is in. Nothing is linked without that click, so an
attacker who renames their provider account to another person's name only creates
a request that the administrator can see and refuse.

The pending table shows the **subject** next to the username and e-mail: usernames
and e-mail addresses can be changed at the provider, the subject cannot, so it is
the value to compare against the person's real account. Clicking *Approve* asks for
confirmation and repeats the provider account, the subject and the chosen Jellyfin
user. If the pre-selected username match is already bound to a different subject,
the row and the confirmation carry a warning (and the server refuses the approval).

**Trust the username claim (unsafe).** The older behaviour: the username claim
is matched case-insensitively against Jellyfin users and the binding is created
automatically. A first-time identity that matches an existing administrator is
refused unless it is also in an admin group. Use this only when the provider does
not let users change their own username. **Every account that has not been linked
yet is claimable by name** until its owner signs in, so switching this mode on
requires typing *I understand* on the configuration page (the server refuses the
save without the acknowledgement), and the page shows a warning while it is
selected.

Both modes share the same refusals: not in an allowed group, `email_verified`
false or missing, a disabled account, an unknown user with creation off, or a
username that is already bound to a different identity. These are refused before
anything is recorded, so refused people never fill the queue.

### Managing bindings

* **Approve / reject** pending requests on the plugin page. Requests are kept in
  memory, capped at 100 (the oldest is dropped), and a repeated sign-in from the
  same identity refreshes its one request instead of adding duplicates.
  Approving onto an account that has the administrator flag is refused unless
  the request's provider groups include an administrator group.
* **Add a link** directly on the plugin page (issuer defaults to the configured
  one) to pre-link accounts in bulk before anyone signs in. A direct link carries
  no provider groups, so targeting an administrator account additionally requires
  typing that account's name on the page (the request carries
  `confirmAdministrator: true`).
* **Unlink** on the Linked accounts table removes a binding. The account is then
  unlinked: in admin-approval mode it is not claimable by name again, it needs a
  new approval or a direct link. Account links are never merged or renamed.

Why the extra work: a `preferred_username` (or email) claim is under the user's
control at many providers. Anyone who can rename their account to `admin` could
otherwise be matched onto the Jellyfin administrator's account. The `sub` claim
is immutable and is issued by the provider, so it identifies a person rather
than a name. Admin approval keeps even the first sign-in from trusting a name.

## What happens on sign-in

1. `/sso/start` creates a state value, a nonce and a PKCE S256 verifier, then redirects to the provider.
2. `/sso/callback` checks the state against the browser-bound login cookie.
3. The token exchange validates the ID token: **signature via JWKS**, issuer, audience, expiry and nonce.
4. `email_verified: false` is refused. A missing claim is refused too unless **Require verified email** is
   turned off.
5. The identity (`iss` + `sub`) is looked up in the account links. With no link, the first-sign-in mode
   applies: by default a pending request is recorded and the page says the sign-in is waiting for the server
   owner, with no session and no link. In trust-username mode the username is matched (12.2's normalized,
   case-insensitive lookup) and the link is created. Accounts are never renamed, merged or silently relinked.
6. Disabled accounts stay refused, and so does a username that is already bound to a different identity.
7. If a group matches an admin group, the administrator flag is set. If not, the flag is left exactly as it
   is – never granted, never removed. A user created by this sign-in is never granted administrator in the
   same request. An existing administrator account can only be linked by an identity that is also in an
   administrator group (for a direct, group-less link: only after the explicit confirmation on the page).
8. A normal Jellyfin session is created with `ISessionManager.AuthenticateDirect`, and the access token is
   handed to the stock web client the same way it stores its own credentials. Tokens never appear in URLs
   or logs.

## Login button

### The button that works in the apps

Turn on **Show the sign-in button on the login page** (off by default). One button is added above the normal
login buttons:

* **In a browser** it navigates to `/sso/start`, the same flow as before.
* **Inside an app shell** (the official Jellyfin Android app, and any shell that exposes
  `window.NativeShell.openUrl` / `window.NativeInterface.openUrl`) the button does a Quick Connect hand-off:
  1. it calls `POST /QuickConnect/Initiate` with the web client's own client/device headers, so the session
     that comes out belongs to that app;
  2. it opens the system browser at `<public base URL>/sso/link?code=NNNNNN` and shows
     *Finish signing in in your browser…* with the code and a **Cancel** button;
  3. it polls `/QuickConnect/Connect`; when the browser approves the code it calls
     `/Users/AuthenticateWithQuickConnect` through the stock `ApiClient.quickConnect`, so credentials are
     stored exactly like a normal Quick Connect sign-in;
  4. the page reloads into the signed-in app.

The Quick Connect **secret never leaves the page**; only the 6-digit code is put in the browser URL. The
browser page still needs the plugin's session cookie, the CSRF token, the *Sign in \<device\> as \<user\>?*
confirmation and is rate-limited: opening a URL with `?code=` only pre-fills the field and looks the device up.
Nothing is approved without the confirmation click.

### How the button gets onto the page

The plugin serves a small script at `/sso/login.js` and injects one tag into `index.html`:

```html
<script src="/sso/login.js" defer></script>
```

If the [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation) plugin
(3.0.x, the supported plugin API) is installed, the OIDC plugin registers the transformation itself at startup
and removes it again when the setting is turned off. Nothing is written to the web client's files.

The registration uses the literal file name `index.html`, not a regex. File Transformation keys registrations
by the pattern string and, for a request, runs the exact-name list and only falls back to regex patterns when
there is no exact name. Other plugins (Media Bar, Plugin Pages, Home Screen Sections) register the literal
`index.html`, so an anchored `^index\.html$` would be accepted, logged, and never called.

If File Transformation is not installed, the page is served unchanged and the setting's status line says so.
Either install File Transformation (then restart Jellyfin), or add the tag above to
`<jellyfin>/jellyfin-web/index.html` just before `</body>` once, by hand. The script does nothing unless the
setting is on, and it only adds a button on the login page.

### Why not the Login disclaimer?

**Dashboard → General → Branding → Login disclaimer** renders its HTML through a sanitizer: `<script>` and
event-handler attributes are stripped. It also marks every link as `target="_blank"`, and the official app
shells do not follow that link (no request leaves the app). So a Login disclaimer link still works in a
browser, but never in the apps. The injected button is the supported way to cover both. If you only need
browsers, this still works:

```html
<p><a href="/sso/start">Sign in with single sign-on</a></p>
```

### Linking from an app

`/sso/link?code=NNNNNN` pre-fills the code only while the Quick Connect request is under three minutes old and
still waiting. The page itself is always rendered empty; its script checks the code through the same rate-limited
lookup as a typed code, so a URL cannot be used to probe which codes are live. If the browser is not signed in
yet, the code is carried through the provider sign-in and re-checked when you come back. The confirmation shows
the device, the app and how long ago the request was created; a code that came from a link also carries a warning
that the link may have been sent by someone else. An older, unknown or already-approved code is not pre-filled:
type the code shown on the device.

## Linking a TV

1. On the TV, open Jellyfin and choose **Quick Connect**. It shows a 6-digit code.
2. On a phone or computer, open `<your Jellyfin URL>/sso/link`.
3. Sign in with your provider if asked, enter the code, confirm the device name, and approve.

The confirmation shows the device and app that asked, and how old the request is. Approve only a code you can
see on your own device. A code carried in a URL is pre-filled only when the request is under three minutes old,
and is labelled as coming from a link; anything else must be typed.

Quick Connect must be enabled in Jellyfin. The page needs a fresh sign-in: it uses a short-lived (15 minute)
HMAC-signed, HttpOnly cookie created only by a successful OIDC sign-in, a CSRF token bound to that session,
one-time codes, and rate limits per user and per IP. **The page must be served over HTTPS**: its cookies are
always marked `Secure`. The only exception is the "Allow insecure cookies" setting, which exists for local
plain-HTTP test servers.

## Deployment notes

* **HTTPS:** the plugin sets `Secure` on both of its cookies unconditionally. `Request.IsHttps` is not
  consulted, because behind a TLS-terminating proxy Jellyfin often sees plain HTTP.
* **Public base URL is required.** Set it to the URL users open (for example `https://jellyfin.example.com`).
  The redirect URI is `<public base URL>/sso/callback`, and sign-in refuses to start while the setting is
  empty. It is never built from the request's `Host` header, which a client can influence. Behind a reverse
  proxy, also make sure Jellyfin knows its proxies (`KnownProxies`) so forwarded headers and real client IPs
  (which the rate limits use) work.
* **Cookie signing key:** generated on first use at
  `<jellyfin-config>/plugins/configurations/oidc/cookie-signing.key` (0600). Back it up with the config or
  expect TV-link sessions to be invalid after a restore.
* **Account links:** stored in `<jellyfin-config>/plugins/configurations/oidc/account-links.json`, written
  through a temporary file and renamed into place. Back it up with the config: losing it means every user
  matches by username once more. A file that cannot be read is set aside as `.bad` and reported on the
  admin page instead of being silently replaced.
* **In-memory state:** pending logins, pending first-sign-in requests (capped at 100, oldest dropped),
  rate-limit counters and the recent-activity list live in memory. A restart clears them; links and settings
  are on disk.
* **One provider per server.** Several providers would need a provider selector and separate settings.

## Deploying behind a reverse proxy

Three requests carry a sensitive value in the query string, because the Jellyfin 12.2 endpoints are shaped that
way: `GET /QuickConnect/Connect?Secret=…` (the Quick Connect secret, which mints the session at
`POST /Users/AuthenticateWithQuickConnect`), `/sso/callback?code=…` (the provider's authorization code) and
`/sso/link?code=…` (the six-digit link code). The plugin never logs them, but a default proxy access log that
records the full request line will.

**Do not log query strings** for Jellyfin. In nginx, log `$uri` instead of `$request_uri` (or `$request`), for
example:

```nginx
# Query strings are dropped from the access log. Use this format for the
# Jellyfin vhost (or at least for /QuickConnect/, /sso/callback and /sso/link).
log_format jellyfin_no_query '$remote_addr - $remote_user [$time_local] '
                             '"$request_method $uri $server_protocol" '
                             '$status $body_bytes_sent "$http_referer" "$http_user_agent"';

access_log /var/log/nginx/jellyfin.access.log jellyfin_no_query;
```

`$uri` is the normalized request path without the query string. If other paths need their query strings for
debugging, give these locations their own `access_log` with a query-free format (or a `map` that redacts
`Secret`, `code` and `state`) instead of changing every vhost. With Caddy, Traefik, HAProxy or a tunnel, make
sure the access log either omits query strings or redacts those three parameters. A request log is not the
plugin's log: the plugin itself records only event names and usernames.

## Limitations

* ID token algorithms accepted: RS256/384/512, PS256/384/512, ES256/384/512. Symmetric (`HS*`) and `none`
  are rejected.
* No SAML.
* The admin activity view keeps the last 100 events (sign-ins, refusals, TV links, link changes) in memory.
  It never stores tokens, codes or secrets.
* Account links are per issuer: change the issuer URL and every account matches by username once more.
* Quick Connect device names are read from Jellyfin's pending request via a guarded reflection lookup of
  the internal code map, because `IQuickConnect` only exposes lookup by secret. If that ever changes the
  page still works, it just says "this device".
* The login-page button treats a page as an app shell when `window.NativeShell.openUrl`,
  `window.NativeInterface.openUrl`, `window.jmpInfo` or a Jellyfin app user agent is present. Shells without
  any of those fall back to the normal `/sso/start` navigation. The injected button was verified in Chromium
  with a stubbed NativeShell, not on a physical phone; see the notes for the device test.
* New accounts created by the plugin get Jellyfin's default policy. Grant library access in the dashboard
  like any other new user.

## Development

```
dotnet build src/Jellyfin.Plugin.Oidc -c Release
dotnet test  tests/Jellyfin.Plugin.Oidc.Tests -c Release
dotnet publish src/Jellyfin.Plugin.Oidc -c Release -o publish
```

The unit tests cover the policy rules (including both first-sign-in modes and the identity binding rules),
claim parsing, the account link store, the pending-request store (cap, de-duplication, cleaning), the
signed-cookie/CSRF service, constant-time comparison, rate limiting and its sweep, the login-state store cap,
log-safe text, return-URL validation and page encoding, and ID-token validation (signature, issuer, audience,
expiry, tampering).

End-to-end tests start a throwaway Jellyfin 12.2 and a mock OIDC provider on a private Docker network,
publish Jellyfin on 127.0.0.1 only, and remove everything afterwards. They include the rename attack in both
modes: a subject that changes its `preferred_username` must stay on its own Jellyfin account, and in admin-
approval mode a fresh identity only creates a pending request, which an administrator then approves (or the
request is rejected), after which the sign-in works.

```
PUBLISH_DIR=$PWD/publish tests/e2e/run.sh
```

Use `KEEP=1` to keep the stack for debugging. `tests/e2e/browser.js` is an optional real-browser check for the
web-client credentials and the TV-link page (instructions at the top of the file).

## License

GPL-3.0. Jellyfin plugins link GPL Jellyfin libraries.

Prior art: [`9p4/jellyfin-plugin-sso`](https://github.com/9p4/jellyfin-plugin-sso) proved that an OIDC
plugin can work against modern Jellyfin. None of its code is used here.
