# Jellyfin OIDC Authentication

A small, self-contained plugin that lets users sign in to **Jellyfin 12.2** with **any OpenID Connect
provider** (Keycloak, Authentik, Entra ID, Okta, …), and includes a page for linking a TV through
Jellyfin's Quick Connect.

It was written because the archived `9p4/jellyfin-plugin-sso` carries a lot of unrelated and risky
configuration (SAML, account auto-creation, role-based demotion, account linking). This plugin deliberately
does much less:

* one provider, configured in the admin dashboard;
* existing Jellyfin accounts only, unless account creation is explicitly enabled;
* admin can be granted by group, never taken away;
* no SAML, no account linking/merging, no folders/Live TV policy rewriting.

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
| Username claim | `preferred_username` | Must match an existing Jellyfin username (case-insensitive). |
| Groups claim | `groups` | Array, repeated claim, or JSON-encoded array. |
| Allowed groups | empty | **Empty refuses everybody**, it does not mean "everyone". |
| Admin groups | empty | Members are granted the administrator flag. Nobody is ever demoted. |
| Login button text | `Sign in with single sign-on` | Used in the documented link snippet and the TV page. |
| Allow creating new users | off | When off, unknown usernames are refused and logged. |
| Public base URL override | empty | Only for reverse proxies that change the scheme/host. |

Group names are compared case-insensitively.

## What happens on sign-in

1. `/sso/start` creates a state value, a nonce and a PKCE S256 verifier, then redirects to the provider.
2. `/sso/callback` checks the state against the browser-bound login cookie.
3. The token exchange validates the ID token: **signature via JWKS**, issuer, audience, expiry and nonce.
4. `email_verified: false` is refused.
5. The username must match an existing Jellyfin user (12.2's normalized, case-insensitive lookup). With
   account creation off, no match means a refusal and a log entry. Accounts are never renamed, merged or
   relinked.
6. Disabled accounts stay refused.
7. If a group matches an admin group, the administrator flag is set. If not, the flag is left exactly as it
   is – never granted, never removed.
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
one-time codes, and rate limits per user and per IP.

## Deployment notes

* **Reverse proxy:** if Jellyfin sees a different scheme/host than users do, set **Public base URL override**
  so the redirect URI is correct. Make sure Jellyfin knows its proxies (`KnownProxies`) so forwarded headers,
  secure cookies and real client IPs work.
* **Cookie signing key:** generated on first use at
  `<jellyfin-config>/plugins/configurations/oidc/cookie-signing.key` (0600). Back it up with the config or
  expect TV-link sessions to be invalid after a restore.
* **In-memory state:** pending logins, rate-limit counters and the recent-activity list live in memory. A
  restart clears them; nothing else is lost.
* **One provider per server.** Several providers would need a provider selector and separate settings.

## Limitations

* ID token algorithms accepted: RS256/384/512, PS256/384/512, ES256/384/512. Symmetric (`HS*`) and `none`
  are rejected.
* No SAML.
* The admin activity view keeps the last 100 events (sign-ins, refusals, TV links) in memory. It never
  stores tokens, codes or secrets.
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

The unit tests cover the policy rules, claim parsing, the signed-cookie/CSRF service, rate limiting, the
login-state store, and ID-token validation (signature, issuer, audience, expiry, tampering).

End-to-end tests start a throwaway Jellyfin 12.2 and a mock OIDC provider on a private Docker network,
publish Jellyfin on 127.0.0.1 only, and remove everything afterwards:

```
PUBLISH_DIR=$PWD/publish tests/e2e/run.sh
```

Use `KEEP=1` to keep the stack for debugging. `tests/e2e/browser.js` is an optional real-browser check for the
web-client credentials and the TV-link page (instructions at the top of the file).

## License

GPL-3.0. Jellyfin plugins link GPL Jellyfin libraries.

Prior art: [`9p4/jellyfin-plugin-sso`](https://github.com/9p4/jellyfin-plugin-sso) proved that an OIDC
plugin can work against modern Jellyfin. None of its code is used here.
