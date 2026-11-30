# Security policy

## Supported versions

Security fixes are applied to the latest release of the plugin (currently the 1.1.x line). Please
reproduce a report against the latest release and the Jellyfin version it targets (12.2 or newer).

## Reporting a vulnerability

**Do not open a public issue, discussion or pull request for a security problem.**

Use GitHub’s private vulnerability reporting:

1. Open <https://github.com/Cameron356/jellyfin-plugin-oidc/security/advisories/new>.
2. Describe the problem and its impact.
3. Include enough to reproduce it: plugin version, Jellyfin version, provider type (do not send real
   client secrets), the relevant configuration with hostnames redacted, and the steps.
4. If you have a suggested fix, include it or open a private fork as the advisory form allows.

If private reporting is unavailable, contact the maintainer through the GitHub profile
<https://github.com/Cameron356> without posting details publicly.

Please do not include access tokens, authorization codes, client secrets, cookie-signing keys or real
user data in a report. Redact hosts and e-mail addresses; `example.com` placeholders are fine.

## What to expect

* An acknowledgement as soon as practical, normally within a few days.
* An assessment of severity and scope, and a coordinated disclosure date if a fix is needed.
* Credit in the advisory and release notes if you want it, or anonymity if you prefer.

This is a volunteer project, so these are best-effort targets rather than a contractual SLA.

## In scope

* The plugin’s sign-in flow: `state`/`nonce`/PKCE handling, ID-token validation, session creation.
* Account linking, pending approvals and the administrator-account guards.
* The Quick Connect TV-link page, its cookies, CSRF protection and rate limits.
* The login-page button and its in-app Quick Connect hand-off.
* Logging and error messages that expose secrets or allow account enumeration.
* The plugin’s handling of configuration, `account-links.json` and the cookie-signing key.

## Out of scope

* Vulnerabilities in Jellyfin itself, in an identity provider (Pocket ID, Authentik, Keycloak, …), in
  the File Transformation plugin, or in a reverse proxy. Report those to the respective project.
* Misconfiguration that the documentation warns against: plain HTTP in production, “Allow insecure
  cookies”, the unsafe “trust the username” first-sign-in mode, an empty allowed-groups list combined
  with unexpected defaults, or proxy access logs that record query strings.
* The security of a provider account or of the Jellyfin administrator account. A compromised provider
  account, or anyone in an administrator group, can sign in as that user by design.
* Denial of service through resource exhaustion that the documented rate limits and caps already bound,
  unless you can show a bypass.

## Security-relevant operator responsibilities

* Serve Jellyfin over HTTPS at the configured public base URL.
* Keep `code`, `Secret` and `state` out of reverse-proxy access logs.
* Protect `<jellyfin-data-dir>/plugins/configurations/` — it holds the client secret, the cookie-signing
  key and the account links.
* Treat provider administrator groups as equivalent to Jellyfin administrator rights.
* Back up `account-links.json` and `cookie-signing.key` with the rest of the configuration.

The design and its limitations are described in the README’s
[Security model](README.md#security-model) section.
