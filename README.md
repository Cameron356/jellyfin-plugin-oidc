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
| Login button text | `Sign in with single sign-on` | Used in the documented link snippet and the TV page. |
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

Add this to **Dashboard → General → Branding → Login disclaimer** (adjust the text):

```html
<p><a href="/sso/start">Sign in with single sign-on</a></p>
```

There is no automatic injection and no JavaScript on the login page; the normal username/password form is
untouched.

## Linking a TV

1. On the TV, open Jellyfin and choose **Quick Connect**. It shows a 6-digit code.
2. On a phone or computer, open `<your Jellyfin URL>/sso/link`.
3. Sign in with your provider if asked, enter the code, confirm the device name, and approve.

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
