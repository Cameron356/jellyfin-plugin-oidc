# Jellyfin OIDC single sign-on

Adds **“Sign in with single sign-on”** to Jellyfin using any OpenID Connect provider — Pocket ID,
Authentik, Keycloak, Authelia, Google Workspace, Microsoft Entra ID, Okta, and others. Password sign-in
keeps working exactly as before.

The plugin also covers the awkward parts of SSO on a media server:

* a sign-in button that works inside the official Jellyfin apps, not just a browser;
* a phone-friendly page for linking a TV, console or other device through Jellyfin’s Quick Connect code;
* account links that survive a username change at the provider;
* an administrator-approval step for every first sign-in, on by default;
* group-based access and administrator rights, plus an audit log and rate limits.

It is deliberately small: one provider, no SAML, no attribute-mapping engine, no automatic account merging.

## Contents

* [What it does](#what-it-does)
* [Why this plugin](#why-this-plugin)
* [Requirements](#requirements)
* [Install](#install)
* [First configuration](#first-configuration)
* [Provider setup](#provider-setup)
* [Settings](#settings)
* [How sign-in works](#how-sign-in-works)
* [Account links and first sign-in](#account-links-and-first-sign-in)
* [The sign-in button and the apps](#the-sign-in-button-and-the-apps)
* [Linking a TV or another device](#linking-a-tv-or-another-device)
* [Reverse proxy notes](#reverse-proxy-notes)
* [Security model](#security-model)
* [Troubleshooting](#troubleshooting)
* [Building and testing](#building-and-testing)
* [Licence and credits](#licence-and-credits)

## What it does

* Adds one button to the Jellyfin login page: **Sign in with single sign-on**.
* Sends the browser to your provider with the authorization-code flow, PKCE (`S256`), `state` and a
  `nonce`, then validates the ID token against the provider’s published signing keys.
* Matches the provider identity to a Jellyfin account and creates a normal Jellyfin session. The stock
  web client receives the same access token it would get from a password sign-in.
* By default, a provider identity that has never signed in before is **not** linked automatically. It
  becomes a pending request that a Jellyfin administrator approves, choosing the Jellyfin account.
* Once linked, the Jellyfin account follows the provider’s immutable `sub` claim. Changing the username
  or e-mail at the provider does not move the person to another Jellyfin account.
* Group claims can gate who may sign in and can grant the Jellyfin administrator flag. The plugin never
  removes the administrator flag.
* Inside the official Android app (and other shells that expose a native URL opener), the button uses a
  Quick Connect hand-off so that the app itself ends up signed in.
* A separate page at `/sso/link` lets a phone or computer approve a Quick Connect code shown on a TV.

Plain password sign-in is untouched. Existing Jellyfin users, policies and libraries stay as they are.

## Why this plugin

Several OIDC plugins exist. This one makes a few specific choices for a server that is reachable from the
internet:

* **The first sign-in is an administrator decision by default.** A provider username is often editable by
  its owner. If usernames were trusted automatically, anyone who renamed their provider account to
  `admin` could claim the unlinked Jellyfin administrator account. Here the request waits in a queue and
  an administrator picks the Jellyfin user. A deliberately unsafe “trust the username” mode exists, but
  saving it requires typing a confirmation.
* **Accounts are bound to `iss` + `sub`.** The username is used once, only to suggest an account in the
  approval screen. Later sign-ins use the stored issuer and subject, so a renamed provider account keeps
  its Jellyfin account and cannot jump to someone else’s.
* **The login button works in the apps.** A plain link on the login page only works in a browser; app
  shells do not follow it. The injected button detects an app shell and hands the session to that app
  through Quick Connect, with the Quick Connect secret kept inside the app page.
* **TV and console linking is a first-class page.** `/sso/link` shows the device and app that asked, how
  old the request is, and refuses to approve a code without an explicit confirmation.
* **Group gating is mandatory and fail-closed.** An empty allowed-groups list refuses everybody; it does
  not mean “everyone”. Group names are compared case-insensitively.
* **Administrator rights can be granted by group but never taken away** by this plugin, so a provider
  mistake cannot demote the last Jellyfin administrator.
* **An audit log and rate limits are built in.** The last 100 sign-ins, refusals, TV links and link changes
  are visible on the plugin page. Starting a sign-in, creating pending requests and trying TV codes are
  rate-limited per user and per IP.
* **Secrets stay out of URLs and logs.** Access tokens and authorization codes are never placed in a URL
  by the plugin, and the plugin never logs tokens, codes or secrets. Error messages shown to users are
  deliberately generic.

These are design choices, not a claim that every other plugin lacks them. If you need SAML, LDAP
attribute mapping or several providers on one server, this plugin is the wrong tool.

## Requirements

* **Jellyfin 12.2 or newer.** The project builds against `Jellyfin.Controller` / `Jellyfin.Model` 12.2.0,
  targets `net10.0`, and declares `targetAbi: 12.2.0.0`. Jellyfin 10.11 and earlier use an older plugin
  ABI and will not load this build; no 10.11 build is provided here.
* A provider that supports **OpenID Connect discovery** at `<issuer>/.well-known/openid-configuration`,
  the **authorization-code flow with PKCE S256**, and ID tokens signed with **RS256/384/512,
  PS256/384/512 or ES256/384/512** whose keys are published in a JWKS. Symmetric (`HS*`) and `none`
  signatures are rejected.
* **HTTPS for Jellyfin** at a stable public URL. The TV-link page needs it, and its cookies are marked
  `Secure`.
* The provider must be reachable from the Jellyfin server (not just from your browser), because the token
  exchange is server-to-server. Plain HTTP is accepted for an issuer only on loopback or a private
  address, which is useful for local testing.
* For the login-page button: the [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation)
  plugin (3.0.x), **or** a one-line manual edit to the web client’s `index.html`. See
  [the literal-key gotcha](#the-literal-key-gotcha).
* For TV linking and the in-app hand-off: **Quick Connect enabled** in Jellyfin.
* To build from source: the **.NET 10 SDK**.

## Install

There is **no plugin-repository manifest** in this repository. It does not appear in
**Dashboard → Plugins → Catalog**, and the repository has no `manifest.json` to point a catalog at.
Install it manually with the steps below. The included `build.yaml` is input for maintainers who package
releases with
[`jprm`](https://github.com/jellyfin/jellyfin-plugin-repository-manager); it is not a catalog manifest.

### Build from source

```bash
git clone https://github.com/Cameron356/jellyfin-plugin-oidc.git
cd jellyfin-plugin-oidc
dotnet publish src/Jellyfin.Plugin.Oidc -c Release -o publish
```

The `publish/` directory also contains Jellyfin’s own assemblies and the OIDC client libraries, because
the project references them. **Do not copy the whole directory over your Jellyfin installation.** Copy
only these files into a new directory under your Jellyfin data directory:

```text
Jellyfin.Plugin.Oidc.dll
Duende.IdentityModel.dll
Duende.IdentityModel.OidcClient.dll
Microsoft.IdentityModel.Abstractions.dll
Microsoft.IdentityModel.JsonWebTokens.dll
Microsoft.IdentityModel.Logging.dll
Microsoft.IdentityModel.Tokens.dll
Microsoft.Bcl.Cryptography.dll
```

For example, with the common Docker layout:

```bash
mkdir -p /path/to/jellyfin/config/plugins/OIDC
cp publish/Jellyfin.Plugin.Oidc.dll \
   publish/Duende.IdentityModel.dll \
   publish/Duende.IdentityModel.OidcClient.dll \
   publish/Microsoft.IdentityModel.Abstractions.dll \
   publish/Microsoft.IdentityModel.JsonWebTokens.dll \
   publish/Microsoft.IdentityModel.Logging.dll \
   publish/Microsoft.IdentityModel.Tokens.dll \
   publish/Microsoft.Bcl.Cryptography.dll \
   /path/to/jellyfin/config/plugins/OIDC/
```

The plugin directory may be called anything; Jellyfin loads every plugin assembly it finds. The `.pdb`
file is optional (useful for stack traces). Restart Jellyfin, then open
**Dashboard → Plugins → Single sign-on (OIDC)**.

### Manual install of a build

If someone gives you a release archive, copy the same eight files into
`<jellyfin-data-dir>/plugins/OIDC/` and restart. Avoid copying DLLs from an existing Jellyfin
installation into the plugin folder, and avoid copying plugin DLLs over Jellyfin’s own files.

## First configuration

Do these in order; sign-in refuses to start until the public base URL is set.

1. **Set the public base URL.** Enter the URL users open, for example
   `https://jellyfin.example.com`, and save. This value — never the request’s `Host` header — is used to
   build the redirect URI.
2. **Register the redirect URI at the provider:**
   `https://jellyfin.example.com/sso/callback`. It must match exactly, including scheme, host and path.
3. **Fill in the provider settings:** issuer URL, client ID, client secret (leave blank for a public
   client), scopes, username claim and groups claim.
4. **Add at least one allowed group.** An empty list refuses everybody. Add an administrator group only
   if you want that group to grant the Jellyfin administrator flag.
5. **Use “Test connection”.** It fetches the discovery document and reports the authorization, token and
   JWKS endpoints, whether the discovered issuer matches what you typed, and whether the provider
   advertises `email_verified`.
6. **Save**, restart if you enabled the login-page button and just installed File Transformation, then
   sign in. The first sign-in normally appears under **Pending sign-in requests**; approve it, then sign
   in again.

## Provider setup

Every provider needs the same four things: its issuer URL, a client ID (and usually a secret), the exact
redirect URI, and the scopes/claims that carry a username and groups. The examples use
`https://jellyfin.example.com` for Jellyfin and `https://auth.example.com` for the provider.

### Pocket ID (worked example)

This is a complete setup for [Pocket ID](https://pocket-id.org). Pocket ID must be reachable from the
Jellyfin container at the issuer URL; if it uses `INTERNAL_APP_URL`, that address has to resolve from
Jellyfin.

1. In Pocket ID, open **Administration → User Groups** and create the groups you want to use, for example
   `media` and `jellyfin-admins`. Add your users to them. Pocket ID sends group **names**, not the
   friendly display names.
2. Open **Administration → OIDC Clients → Add OIDC Client**.
   * Name: `Jellyfin`
   * Client type: **Confidential** (choose **Public** only if you will leave the client secret empty)
   * Callback URL: `https://jellyfin.example.com/sso/callback`
3. Click **Create** and copy the **Client ID** and **Client secret**. The secret is shown only once.
4. On the client’s **Access** tab, select **Allowed User Groups** and tick `media` and
   `jellyfin-admins` — or choose **All Users**. A new Pocket ID client allows nobody until you do this.
   This is a second gate in front of the plugin’s own allowed-groups list.
5. In Jellyfin, open **Dashboard → Plugins → Single sign-on (OIDC)** and set:

   | Setting | Value |
   |---|---|
   | Public base URL | `https://jellyfin.example.com` |
   | Issuer URL | `https://auth.example.com` |
   | Client ID | the value from Pocket ID |
   | Client secret | the value from Pocket ID |
   | Scopes | `openid profile email groups` |
   | Username claim | `preferred_username` |
   | Groups claim | `groups` |
   | Allowed groups | `media` (one per line) |
   | Administrator groups | `jellyfin-admins` (one per line, optional) |

6. Save, then click **Test connection**. The discovered issuer should be `https://auth.example.com`.
   Pocket ID sends `email_verified` with the `email` scope when the user has an e-mail address; a provider
   can send the claim even when its discovery document does not advertise it, so check the actual token
   if the test result is ambiguous.
7. Sign in with the new button. The first attempt shows “waiting for the server owner”. On the plugin
   page, open **Pending sign-in requests**, choose the matching Jellyfin user (the username match is
   pre-selected when there is one), and approve. Sign in again.

If Pocket ID shows “You are not allowed to access this service”, the user is not in one of the client’s
allowed user groups — that check happens at Pocket ID before Jellyfin sees the sign-in.

### Authentik

1. Create an **Application** and an **OAuth2/OpenID Provider**. Use a slug such as `jellyfin`.
   * Redirect URI: `https://jellyfin.example.com/sso/callback`
   * Client type: **Confidential**
   * Signing key: select a certificate/key pair. If none is selected, Authentik signs with `HS256`
     using the client secret; this plugin only accepts asymmetric signatures and will refuse the token.
2. The issuer is the per-application URL: `https://auth.example.com/application/o/jellyfin/`.
3. Scopes: `openid profile email`. Authentik’s `profile` scope supplies the `groups` claim; set the
   plugin’s **Groups claim** to `groups`. If your provider uses a custom scope mapping, make sure the
   ID token contains an array claim with the group names.
4. **Authentik 2025.10 and later send `email_verified: false` by default.** With **Require a verified
   e-mail address** on (the plugin default), those sign-ins are refused. Either add a custom `email`
   scope mapping that sets `email_verified` to true only for addresses you actually verify (see
   Authentik’s “Verify email addresses” documentation), or turn the requirement off and accept that the
   claim is not meaningful at your provider. Do not blindly turn it off on a public server.
5. **Test connection** should show the per-application issuer. If it warns about an issuer mismatch,
   check for a trailing slash or the wrong application slug.

### Keycloak

1. Create a realm client of type **OpenID Connect**.
   * Client authentication: **On** for a confidential client (recommended), off for a public client that
     uses PKCE only.
   * Standard flow: enabled. Implicit and direct grants are not needed.
   * Valid redirect URI: `https://jellyfin.example.com/sso/callback`
   * Advanced → **Proof Key for Code Exchange Code Challenge Method**: `S256` (the plugin always sends
     PKCE).
2. The issuer is the realm URL: `https://auth.example.com/realms/<realm>`.
3. Scopes: `openid profile email`, plus `groups`. Keycloak does not put groups in the ID token by
   default. Create a client scope named `groups` with a **Group Membership** mapper:
   * Token Claim Name: `groups`
   * Add to ID token: **On**
   * Add to userinfo: optional (the plugin also checks userinfo when a claim is missing)
   * Full group path: **Off** if you want names like `media`; leave it on if you will list `/media` in the
     plugin.
   Add that scope to the client’s default client scopes, then set the plugin’s **Groups claim** to
   `groups`.
4. `email_verified` comes with the standard `email` scope. Keycloak users created without a verified
   e-mail address will be refused while **Require a verified e-mail address** is on.
5. Put the group names (or paths) in **Allowed groups** and, optionally, **Administrator groups**.

### Authelia

Create an OpenID Connect client with the redirect URI `https://jellyfin.example.com/sso/callback`, a
client secret, and scopes `openid profile email groups`. Authelia’s `groups` scope puts the user’s groups
in the ID token; set **Groups claim** to `groups`. Use the issuer shown by Authelia’s discovery document
(commonly `https://auth.example.com`). If Authelia does not send `email_verified`, either add it through a
claims policy or turn the requirement off.

### Google Workspace

* Issuer: `https://accounts.google.com`
* Client type: **Web application**; redirect URI `https://jellyfin.example.com/sso/callback`
* Scopes: `openid profile email`; copy the client ID and secret.

Google does not send a groups claim. For a Workspace domain you can use the `hd` claim as the groups
claim and put your domain in **Allowed groups** (for example `example.com`): Google sends `hd` only for
accounts in that domain. Alternatively, set **Groups claim** to `email` and list individual e-mail
addresses in **Allowed groups** — a crude allow-list, but it works because the plugin treats a
single-valued claim as a group name. Do **not** use a domain in **Administrator groups** unless every
user in that domain should be a Jellyfin administrator; for Google, leave administrator groups empty and
grant administrator rights in Jellyfin directly.

### Microsoft Entra ID

* Issuer (v2): `https://login.microsoftonline.com/<tenant-id>/v2.0`
* App registration → **Authentication** → Web redirect URI
  `https://jellyfin.example.com/sso/callback`
* Certificates & secrets: create a client secret; copy the value and the application (client) ID.
* Scopes: `openid profile email`.
* To get groups, add a **groups claim** under **Token configuration**. Entra sends group **object IDs**,
  not names, so put those IDs in **Allowed groups** / **Administrator groups**. Entra normally does not
  send `email_verified`; either turn **Require a verified e-mail address** off or add the claim in a
  custom setup. Check with **Test connection**.

### Okta

Create an OIDC **Web** app integration with redirect URI
`https://jellyfin.example.com/sso/callback`, scopes `openid profile email`, and copy the client ID and
secret. The issuer is your authorization server, for example
`https://example.okta.com/oauth2/default`. Add a `groups` claim to the ID token (a groups claim filter on
the authorization server), then use `groups` in the plugin. Check **Test connection** for
`email_verified` before relying on the default e-mail check.

### Any other provider

What matters is not the brand but four values: the **issuer** from discovery, the **client ID/secret**,
the exact **redirect URI**, and the **claim names** for username and groups. Use **Test connection** to
see what the provider exposes. If the ID token lacks a claim, the plugin tries the userinfo endpoint once
before refusing the sign-in.

## Settings

All settings live on **Dashboard → Plugins → Single sign-on (OIDC)**. Group lists are one name per line
and are compared case-insensitively. A value that is a JSON array (for example `["media","family"]`) or a
repeated claim is also read as a group list.

| Setting | Default | What it does |
|---|---|---|
| **Public base URL override** | empty (**required**) | The URL users open, e.g. `https://jellyfin.example.com`. The redirect URI is `<this>/sso/callback`. Sign-in refuses to start while it is empty, proxy or no proxy. It is never built from the request’s `Host` header. |
| **Issuer URL** | empty | The provider’s discovery base URL. The plugin reads `<issuer>/.well-known/openid-configuration` from it. A trailing slash is ignored. |
| **Client ID** | empty | The client identifier registered at the provider. |
| **Client secret** | empty | Empty means a public client that uses PKCE only. Stored in Jellyfin’s plugin configuration on disk; protect that file like the rest of Jellyfin’s configuration. |
| **Scopes** | `openid profile email` | Space-separated. `openid` is always requested even if omitted. Add `groups` when your provider requires the scope to release group claims. |
| **Username claim** | `preferred_username` | The claim used **only** to suggest or find the Jellyfin account on the first sign-in. Later sign-ins ignore it. |
| **Groups claim** | `groups` | The claim carrying group membership. Supports arrays, repeated claims, JSON-encoded arrays, and a single string. |
| **Allowed groups** | empty | Only members of these groups may sign in. **Empty refuses everybody; it does not mean “everyone”.** |
| **Administrator groups** | empty | Members are granted the Jellyfin administrator flag. The plugin never removes the flag from anyone. |
| **Login button text** | `Sign in with single sign-on` | Text on the injected button, the link snippet and the TV-link page. |
| **Show the sign-in button on the login page** | off | Injects the button script into the web client’s login page. Works in a browser and in app shells. Needs File Transformation or the manual snippet. See [the button section](#the-sign-in-button-and-the-apps). |
| **First sign-in** | **Admin approval** | What happens when an identity has no stored link. See [account links](#account-links-and-first-sign-in). The other option, “Trust the username claim”, is unsafe and must be confirmed by typing `I understand`. |
| **Allow creating new Jellyfin users** | off | When off, an unknown username is refused. In admin-approval mode this also enables “create a user” while approving a request. |
| **Require a verified e-mail address** | on | A missing or `false` `email_verified` claim refuses the sign-in. Fail-closed. Turn it off only if the provider never sends the claim. |
| **Allow insecure cookies** | off | Testing only: lets the TV-link cookie work over plain HTTP. Never enable this on a public server. |

The plugin page also has these operational sections:

* **Pending sign-in requests** — first sign-ins waiting for approval, with provider username, e-mail,
  subject, groups, time and the suggested Jellyfin user.
* **Linked accounts** — every issuer + subject binding and its Jellyfin user.
* **Add a link** — pre-link a subject to a Jellyfin user in bulk. Linking a subject to an administrator
  account additionally requires typing that account’s name.
* **Recent activity** — the last 100 events since Jellyfin started. Never contains tokens, codes or
  secrets.
* **Test connection** — discovery, endpoints, issuer match, scopes and claims.

## How sign-in works

1. The user opens `/sso/start` (the button, a bookmarked URL, or the login page). The start endpoint is
   rate-limited per IP (60 per minute). The plugin reads provider discovery and creates a `state` value,
   a `nonce` and a PKCE `S256` verifier. It stores them in memory for 10 minutes and sets an HttpOnly
   cookie bound to the browser.
2. The browser goes to the provider, the user authenticates there, and the provider redirects to
   `/sso/callback?code=…&state=…`.
3. The callback checks `state` against the browser cookie, then renders a small page that posts the
   one-time handle to `/sso/complete`. The handle must match the HttpOnly cookie.
4. The plugin exchanges the code at the token endpoint and validates the ID token: signature via JWKS,
   issuer, audience, expiry and nonce. If a claim it needs is missing, it asks the userinfo endpoint
   once.
5. Policy checks run: `email_verified`, allowed groups, the stored issuer + subject link, the Jellyfin
   account’s disabled flag, and whether the account or identity is already linked elsewhere. A first
   sign-in either waits for approval or, in the unsafe mode, matches by username.
6. If a group matches an administrator group, the administrator flag is set. If not, the flag is left
   exactly as it is — never granted, never removed.
7. Jellyfin’s `ISessionManager.AuthenticateDirect` creates a normal session. The access token is returned
   to the web client in the JSON response and stored the same way the stock client stores a password
   login. It is not put in a URL by the plugin.

The login cookie and the TV-link cookie are both short-lived (10 and 15 minutes), HttpOnly, `Secure`
(unless you explicitly enabled insecure cookies) and scoped to `/sso`.

## Account links and first sign-in

A link is the pair **issuer + subject** (`sub`) mapped to one Jellyfin user. It is stored in
`<jellyfin-data-dir>/plugins/configurations/oidc/account-links.json`. The link, not the username or
e-mail, decides who the person is on every later sign-in. Usernames and e-mail addresses can be changed
at the provider; `sub` cannot.

### Admin approval (default, recommended)

When an identity has no link:

1. The plugin runs every refusal check first: allowed group, verified e-mail, disabled account, unknown
   user with creation off, and an account/identity that is already linked elsewhere.
2. If the person passes, nothing is signed in and nothing is linked. A pending request is recorded with
   the provider username, e-mail, groups, subject and time.
3. The user sees “Your sign-in is waiting for the server owner to approve it.”
4. An administrator opens **Pending sign-in requests**, checks the **subject** against the person’s real
   provider account, chooses the Jellyfin user (a case-insensitive username match is pre-selected when
   there is one), and approves or rejects.
5. Approval creates the link. The person signs in again and is in.

Nothing is linked without that click. An attacker who renames their provider account to somebody else’s
name only creates a request that the administrator can see and refuse. If the suggested Jellyfin account
is already linked to a different subject, the row and the confirmation show a warning, and the server
refuses the approval.

Approving a request whose target is a Jellyfin administrator is refused unless the request’s provider
groups include an administrator group. A direct link to an administrator account carries no provider
groups, so it requires typing the account name on the page.

Pending requests live in memory, capped at 100 (the oldest is dropped). A repeated sign-in from the same
identity refreshes its one request instead of adding duplicates. A restart clears the queue; links and
settings are on disk.

### Trust the username claim (unsafe)

This is the old behaviour: the username claim is matched case-insensitively against Jellyfin users and
the link is created automatically. A first-time identity that matches an existing administrator is
refused unless it is also in an administrator group.

Use it only when the provider does not let users change their own username. **Every Jellyfin account
that has not been linked yet is claimable by name** until its owner signs in. Switching the mode on
requires typing `I understand` on the configuration page; the server refuses to save it otherwise.

### Managing links

* **Unlink** removes a binding. In admin-approval mode the account is not claimable by name afterwards;
  it needs a new approval or a direct link.
* **Add a link** pre-links a subject to a user. The issuer defaults to the configured one. For an
  administrator target, type the account name to confirm.
* Links are per issuer. Changing the issuer URL makes every stored link stop matching; people then go
  through first sign-in again.
* Back up `account-links.json` with the rest of the configuration. If it cannot be read, the plugin sets
  it aside as `.bad` and reports the problem on the admin page instead of silently replacing it.

## The sign-in button and the apps

### What the button does

The setting is off by default. When it is on, the plugin serves `/sso/login.js` and adds this tag to the
web client’s login page:

```html
<!-- oidc-login-button --><script src="/sso/login.js" defer></script>
```

The script adds one button above the normal login buttons:

* **In a browser**, it navigates to `/sso/start`, the normal redirect flow.
* **In an app shell** — the official Jellyfin Android app, or any shell exposing
  `window.NativeShell.openUrl` / `window.NativeInterface.openUrl`, `window.jmpInfo`, or a Jellyfin app
  user agent — it does a Quick Connect hand-off:
  1. It calls `POST /QuickConnect/Initiate` with the web client’s own client and device headers, so the
     resulting session belongs to that app.
  2. It opens the system browser at
     `https://jellyfin.example.com/sso/link?code=NNNNNN` and shows “Finish signing in in your browser…”
     with the code and a **Cancel** button.
  3. It polls `/QuickConnect/Connect`. When the browser approves the code, the app calls
     `/Users/AuthenticateWithQuickConnect`, so credentials are stored exactly like a normal Quick Connect
     sign-in.
  4. The page reloads into the signed-in app.

The Quick Connect **secret never leaves the app page**; only the 6-digit code goes into the browser URL.
The browser page still requires the plugin’s short-lived session cookie, a CSRF token, the
“Sign in *device* as *user*?” confirmation, and it is rate-limited. Opening `?code=` only pre-fills the
field after a rate-limited lookup; it never approves anything.

The button is a browser navigation if app-shell detection fails. In that case the app stays signed out
after the browser finishes; open `/sso/link` in the app’s browser and enter the code instead, or sign in
with a password.

### How the tag gets onto the page

With the [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation)
plugin installed (3.0.x), this plugin registers the transformation itself at startup and removes it when
the setting is turned off. Nothing is written to the web client’s files. The status line under the
setting says whether File Transformation was found and whether the transformation is registered.

If File Transformation is not installed, the page is served unchanged; the status line says so. Either
install File Transformation and restart Jellyfin, or add the tag by hand:

1. Find the web client’s `index.html` (for example `/usr/share/jellyfin/web/index.html`, or
   `/jellyfin-web/index.html` in a container).
2. Add `<script src="/sso/login.js" defer></script>` just before `</body>`.
3. Restart Jellyfin or clear the web client cache. Re-apply the edit after a Jellyfin upgrade.

The script does nothing unless the setting is on, and it only adds a button on the login page.

### The literal-key gotcha

File Transformation keys registrations by the **pattern string**, and when a request arrives it runs the
list stored under the exact path first. It only falls back to regular expressions when no exact-name
registration exists. Other plugins (Media Bar, Plugin Pages, Home Screen Sections) register the literal
`index.html`, so an anchored pattern such as `^index\.html$` is accepted, logged — and never called.
This plugin therefore registers the literal key `index.html`. If you are adapting its code or writing
your own transformation, do the same.

### Why not the Login disclaimer?

**Dashboard → General → Branding → Login disclaimer** renders its HTML through a sanitizer: `<script>` and
event-handler attributes are stripped. It also marks every link as `target="_blank"`, and official app
shells do not follow that link, so no request leaves the app. A disclaimer link works in a browser but
never in the apps. If you only need browsers, this still works:

```html
<p><a href="/sso/start">Sign in with single sign-on</a></p>
```

## Linking a TV or another device

1. On the TV, console or other device, open Jellyfin and choose **Quick Connect**. It shows a 6-digit
   code.
2. On a phone or computer, open `https://jellyfin.example.com/sso/link`.
3. Sign in with your provider if asked, enter the code, check the device and app name, and approve.

The confirmation shows the device, the app that asked, and how old the request is. Approve only a code
you can see on your own screen. A code carried in a URL (`/sso/link?code=NNNNNN`, as the app button does)
is pre-filled only while the request is under three minutes old and still waiting, is labelled as coming
from a link, and is never auto-approved. An older or unknown code must be typed from the device.

Quick Connect must be enabled in Jellyfin. If the page says it is disabled, enable it in the dashboard.
The link page needs a fresh sign-in: it uses a 15-minute HMAC-signed, HttpOnly cookie created only by a
successful OIDC sign-in, a CSRF token bound to that session, one-time codes, and rate limits per user
(8 attempts / 10 minutes) and per IP (30 / 10 minutes). The page must be served over HTTPS; its cookies
are always `Secure` unless **Allow insecure cookies** is enabled for a local test server.

The Quick Connect secret is never put in the browser URL — only the 6-digit code is. The plugin never
logs the secret or the code.

## Reverse proxy notes

* **Set the public base URL.** The plugin builds the redirect URI from it and refuses to start without
  it. It never trusts the request’s `Host` header, which a client can influence.
* **Forward the real client IP.** The rate limits key on the connection’s remote address. Behind a
  reverse proxy, configure Jellyfin’s known proxies / forwarded-header handling so it sees the real
  client, not the proxy. Otherwise every user shares one limit and one audit source.
* **TLS termination is fine.** The plugin sets `Secure` on its cookies by default; it does not rely
  on `Request.IsHttps`, because behind a TLS-terminating proxy Jellyfin often sees plain HTTP.
* **Do not log query strings for Jellyfin.** Three requests carry a sensitive value in the query string
  because the Jellyfin 12.2 endpoints are shaped that way:
  * `GET /QuickConnect/Connect?Secret=…` — the Quick Connect secret that mints the session;
  * `/sso/callback?code=…` — the provider’s authorization code;
  * `/sso/link?code=…` — the six-digit link code.

  The plugin never logs them, but a default proxy access log that records the full request line will.
  In nginx, log `$uri` instead of `$request_uri` (or `$request`):

```nginx
log_format jellyfin_no_query '$remote_addr - $remote_user [$time_local] '
                             '"$request_method $uri $server_protocol" '
                             '$status $body_bytes_sent "$http_referer" "$http_user_agent"';

access_log /var/log/nginx/jellyfin.access.log jellyfin_no_query;
```

`$uri` is the normalized path without the query string. If other paths need their query strings for
debugging, give `/QuickConnect/`, `/sso/callback` and `/sso/link` their own `access_log` with a
query-free format, or use a `map` that redacts `Secret`, `code` and `state`. With Caddy, Traefik,
HAProxy or a tunnel, make sure the access log omits or redacts those parameters. A request log is not
the plugin’s log: the plugin records only event names, usernames and device names.

## Security model

### What the plugin does

* **Authorization-code flow with PKCE S256, `state` and `nonce`.** The `state` is checked against a
  browser-bound HttpOnly cookie; the `nonce` is checked inside the validated ID token.
* **ID-token validation against the provider’s JWKS.** Issuer, audience, expiry and signature are
  checked. `HS*` and `none` are rejected, so a leaked client secret cannot be used to forge tokens.
* **Issuer + subject account binding.** Usernames and e-mails are not trusted after the first link.
  Changing a provider username does not move a sign-in.
* **Administrator approval for the first sign-in.** Nothing is linked until a Jellyfin administrator
  chooses the account. Pending rows show the subject, which the provider does not let the user change.
* **Guards around administrator accounts.** An approval onto an administrator needs an administrator
  group in the request; a direct link needs the account name typed; a first link by username needs an
  administrator group. The plugin never removes the administrator flag.
* **Fail-closed group and e-mail checks.** An empty allowed-groups list refuses everyone. A missing
  `email_verified` is refused while the setting is on; it is not treated as `true`.
* **No automatic account creation by default.** Unknown usernames are refused unless an administrator
  enables creation.
* **Short-lived signed cookies.** The TV-link and login cookies are HMAC-signed, HttpOnly, `Secure`,
  `SameSite=Lax`, scoped to `/sso`, and expire after 15/10 minutes. The signing key is generated on
  first use at `<jellyfin-data-dir>/plugins/configurations/oidc/cookie-signing.key` with mode `0600`.
* **CSRF protection on the link form**, a per-session token, one-time Quick Connect codes, and a fresh
  user lookup on every link request so a disabled or deleted account stops working immediately.
* **Rate limits and bounded stores.** Sign-in starts (60/min/IP), pending-request creation
  (30/min/IP), TV-code attempts (8/10 min per user, 30/10 min per IP), pending requests (100) and the
  audit log (100 entries) are capped. Rate-limit keys are capped and swept so a flood of distinct IPs
  cannot grow memory without bound.
* **No secrets in the plugin’s logs.** The audit log keeps event names, usernames and device names only;
  it never stores tokens, codes or secrets. Error messages to users are generic, so they cannot be used
  to probe accounts.
* **Constant-time comparison** for cookies and CSRF tokens.

### What you must do

* Serve Jellyfin over **HTTPS** with a correct public URL.
* Keep **query strings out of proxy access logs** (see above).
* Protect `<jellyfin-data-dir>/plugins/configurations/`: it contains the client secret, the cookie
  signing key and `account-links.json`. Back it up; losing the key invalidates TV-link sessions, and
  losing the links makes everyone match by first-sign-in rules again.
* Treat **administrator groups at the provider as root**. Anyone who can add themselves to that group
  can become a Jellyfin administrator.
* Keep Jellyfin, the plugin and the provider patched. The plugin’s scope is the sign-in flow, not the
  security of your provider or your reverse proxy.
* Do not enable **Allow insecure cookies** or the unsafe first-sign-in mode on a public server.

### Limitations and threat model

* The provider is trusted to authenticate its users and to issue truthful claims. A compromised provider
  account, or a provider that lets users edit their own groups, defeats group gating.
* Jellyfin administrator access is full control of the server. Approval screens and group checks reduce
  accidents and rename attacks; they do not protect you from a malicious administrator.
* One provider per server. There is no provider selector and no SAML.
* Logout is local to Jellyfin. The plugin does not end the provider’s browser session; signing out of
  Jellyfin does not sign you out of Pocket ID or Keycloak.
* Links are per issuer. Moving to a new issuer URL means re-linking everyone.
* Pending requests, rate-limit counters and the audit log are in memory and are lost on restart.
* TV device names are read from Jellyfin’s internal Quick Connect request map through a guarded
  reflection lookup, because `IQuickConnect` only exposes lookup by secret. If that changes, the page
  still works and says “this device”.
* The app-shell check is heuristic. It was verified in Chromium with a stubbed native shell; test the
  button on your own phone and TV before relying on it.
* New accounts created by the plugin get Jellyfin’s default policy. Grant library access in the dashboard
  like any other new user.

### Reporting a vulnerability

Please **do not open a public issue** for a security problem. Use GitHub’s private vulnerability
reporting on the repository’s **Security** tab, or read [SECURITY.md](SECURITY.md) for the exact steps
and what to include. Reports about the plugin’s code are in scope; problems in Jellyfin, your provider,
File Transformation or your reverse proxy belong with those projects.

## Troubleshooting

### The button does not appear

* Check **Show the sign-in button on the login page** is on and saved.
* Check the status line under the setting. If it says File Transformation was not found, install it
  (3.0.x) and restart Jellyfin, or add `<script src="/sso/login.js" defer></script>` before `</body>` in
  the web client’s `index.html`.
* If File Transformation is installed but the button still does not appear, another plugin may have
  registered `index.html` under a different key. This plugin uses the literal key `index.html` for that
  reason; see [the literal-key gotcha](#the-literal-key-gotcha).
* Clear the web client cache or hard-reload; the tag is added at serve time.
* Remember the button is only on the **login** page, not inside an already signed-in session.

### The button works in a browser but not in the Android app

* Quick Connect must be enabled in Jellyfin.
* The shell must expose `window.NativeShell.openUrl`, `window.NativeInterface.openUrl` or `window.jmpInfo`,
  or use a Jellyfin app user agent. Without one, the button falls back to a normal browser navigation.
* If the system browser did not open, the code is shown on the login page; open
  `https://jellyfin.example.com/sso/link` and type it.
* The app must stay open while the browser approves the code (up to 10 minutes).

### “Single sign-on needs one more setting”

The **Public base URL** is empty. Set it to the URL users open and save. Sign-in also refuses to start
when the issuer or client ID is empty.

### “The redirect URI is invalid” at the provider

Register exactly `https://jellyfin.example.com/sso/callback`. Scheme, host, port and path must match the
public base URL. Do not register `/sso/callback/` with a trailing slash.

### Sign-in is refused because the e-mail is not verified

The provider sent `email_verified: false` or omitted the claim. This is deliberate and fail-closed.
* **Authentik 2025.10+** defaults `email_verified` to `false`. Add a proper e-mail verification mapping,
  or turn the requirement off if you accept that claim has no meaning there.
* **Entra ID** often does not send `email_verified` at all.
* Use **Test connection** to see whether the provider advertises the claim. Turn the requirement off only
  when the provider genuinely never sends it, and understand that you are then not checking e-mail
  verification.

### “Your account is not allowed here”

* Check **Allowed groups** is not empty. Empty refuses everyone.
* Group names are case-insensitive but otherwise exact. Keycloak may send `/media` when “Full group
  path” is on; use the same form in the plugin.
* Check the claim name: `groups` is common, but some providers use `roles`, `memberOf` or
  `cognito:groups`.
* The user may be blocked at the provider (for example Pocket ID’s “Allowed User Groups”) before
  Jellyfin sees anything.

### A first sign-in is waiting and nothing happens

That is the default. Open **Pending sign-in requests**, choose the Jellyfin user, and approve. The person
must then sign in again. Pending requests are in memory: a Jellyfin restart clears them. A request also
disappears if it is rejected or approved.

### “That account is a Jellyfin administrator…” on approval

The request’s provider groups do not include an administrator group. Add the person to the administrator
group at the provider and have them sign in again, approve a non-administrator account, or create the
link directly with the typed confirmation.

### An existing Jellyfin user is not matched

In admin-approval mode a username is only a suggestion; an administrator must approve. In trust-username
mode the provider username must match the Jellyfin username case-insensitively. If the account is already
linked to another subject, unlink it first. A direct link on the plugin page is the deterministic fix.

### The TV says the code was not found or expired

Quick Connect codes are short-lived. Get a fresh code from the TV and type it. A `?code=` URL is only
pre-filled when the request is under three minutes old; older links deliberately do not pre-fill. Check
the server clock if codes expire immediately.

### “Too many attempts”

The rate limits are working. Wait for the window (one to ten minutes, depending on the action) or fix the
proxy so Jellyfin sees real client IPs instead of one shared proxy address.

### TV-link or app sign-in stops working after a restore

The 15-minute link cookie is signed with
`<jellyfin-data-dir>/plugins/configurations/oidc/cookie-signing.key`. Restoring configuration without
that key invalidates old cookies (sign in again). Restoring without `account-links.json` sends everyone
through first sign-in again.

### “Test connection” warns that the issuer does not match

Use the issuer exactly as the discovery document reports it. A trailing slash is ignored, but a wrong
path or realm is not. For Authentik, the issuer normally includes `/application/o/<slug>/`.

### The provider signs with HS256 / token validation fails

Select an asymmetric signing key at the provider (Authentik: a certificate/key pair; Keycloak: RS256;
Pocket ID: default RS256). This plugin rejects `HS*` and `none`.

### My reverse-proxy log contains `code=` or `Secret=`

Change the access-log format for the Jellyfin vhost to `$uri` or redact those parameters. See
[reverse proxy notes](#reverse-proxy-notes). If a live Quick Connect secret was logged, treat the
sessions it created as compromised and sign them out. A logged authorization code is single-use and
short-lived, but the log should still be fixed.

## Building and testing

Requirements: .NET SDK 10. The unit tests use xUnit.

```bash
dotnet build src/Jellyfin.Plugin.Oidc -c Release
dotnet test  tests/Jellyfin.Plugin.Oidc.Tests -c Release
dotnet publish src/Jellyfin.Plugin.Oidc -c Release -o publish
```

The unit tests cover the policy rules (including both first-sign-in modes and the identity-binding
rules), claim parsing, the account-link store, the pending-request store (cap, de-duplication,
cleaning), the signed-cookie/CSRF service, constant-time comparison, rate limiting and its sweep, the
login-state store cap, log-safe text, return-URL validation and page encoding, the login script and its
Quick Connect hand-off, and ID-token validation (signature, issuer, audience, expiry, tampering).

End-to-end tests start a throwaway Jellyfin 12.2 and a mock OIDC provider on a private Docker network,
publish Jellyfin on `127.0.0.1` only, and remove everything afterwards. They use fake users and
`example.com` addresses, and include the rename attack in both modes: a subject that changes its
`preferred_username` must stay on its own Jellyfin account; in admin-approval mode a fresh identity only
creates a pending request, which an administrator then approves or rejects.

```bash
PUBLISH_DIR=$PWD/publish tests/e2e/run.sh
```

Use `KEEP=1` to keep the stack for debugging. `tests/e2e/browser.js` is an optional real-browser check
for the web-client credentials and the TV-link page; instructions are at the top of the file. Never run
the end-to-end tests against a production server: they create users and change configuration.

## Licence and credits

**GPL-3.0.** See [LICENSE](LICENSE). Jellyfin plugins link GPL Jellyfin libraries, and this plugin
follows the same licence.

Credits and prior art:

* [Jellyfin](https://jellyfin.org) and its plugin API.
* [`9p4/jellyfin-plugin-sso`](https://github.com/9p4/jellyfin-plugin-sso) — prior art that proved an
  OIDC plugin can work against modern Jellyfin. None of its code is used here.
* [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation) by
  IAmParadox27, used for the login-page injection.
* [Duende IdentityModel](https://github.com/DuendeSoftware/IdentityModel) for the OIDC client.
* Pocket ID, Authentik, Keycloak, Authelia and the other providers for documenting their own side of the
  setup.

Written and maintained by [Cameron356](https://github.com/Cameron356). Issues and pull requests are
welcome; please do not include secrets or personal hostnames in reports or test data.
