// Optional browser check for the TV-link flow and the app-shell sign-in.
//
// It expects the throwaway stack from run.sh to still be running with the
// login-page button enabled (PUBLISH_DIR=... FT_ZIP=...Release-12.2.0.zip
// KEEP=1 ./tests/e2e/run.sh), and Jellyfin restarted once so the in-memory
// rate limiters are empty. Run it from a container that has Chromium and the
// playwright-core npm package:
//
//   docker run --rm --network host -e PLAYWRIGHT_BROWSERS_PATH=/ms-playwright \
//     -v "$PWD/tests/e2e:/w" -w /w mcr.microsoft.com/playwright:v1.55.0-noble \
//     node browser.js
//
// It uses --network host because the throwaway Jellyfin's public base URL is
// http://127.0.0.1:18196 (the plugin refuses to build a redirect URI from the
// request Host header).
//
// 1. Browser flow: signs in through the mock provider in a real browser,
//    checks that the stock web client's localStorage credentials were written,
//    then links a simulated TV through the page.
// 2. App-shell flow: stubs window.NativeShell.openUrl (what the official
//    Android app injects), taps the injected login-page button, follows the
//    captured /sso/link?code= URL in a second browser, completes the provider
//    sign-in and approves the code, and checks that the first page (the "app")
//    ends up signed in as alice. Also checks the URL-code warning, the request
//    age, and that unknown/already-approved codes are not pre-filled.

const { chromium } = require('playwright-core');

const BASE = 'http://127.0.0.1:18196';

async function browserFlowTest(browser, problems) {
  const context = await browser.newContext();
  const page = await context.newPage();

  page.on('pageerror', (error) => problems.push('pageerror: ' + error.message));

  await page.goto(BASE + '/sso/start?returnUrl=%2Fsso%2Flink', { waitUntil: 'domcontentloaded' });
  await page.waitForURL('**/sso/link', { timeout: 30000 });
  console.log('reached:', page.url());

  const credentialsRaw = await page.evaluate(() => localStorage.getItem('jellyfin_credentials'));
  const deviceId = await page.evaluate(() => localStorage.getItem('_deviceId2'));
  const credentials = JSON.parse(credentialsRaw || '{}');
  const server = (credentials.Servers || [])[0] || {};
  console.log('deviceId length:', deviceId ? deviceId.length : 0);
  console.log('stored server id:', server.Id || '(none)');
  console.log('stored user id:', server.UserId || '(none)');
  console.log('stored token length:', (server.AccessToken || '').length);
  if (!server.AccessToken || !server.UserId || !server.Id) {
    problems.push('credentials were not stored');
  }

  const me = await page.evaluate(async (token) => {
    const response = await fetch('/Users/Me', {
      headers: { Authorization: 'MediaBrowser Token="' + token + '"' },
    });
    return response.ok ? (await response.json()).Name : 'HTTP ' + response.status;
  }, server.AccessToken || '');
  console.log('API user:', me);
  if (me !== 'alice') problems.push('token did not identify alice');

  const quickConnect = await page.evaluate(async () => {
    const response = await fetch('/QuickConnect/Initiate', {
      method: 'POST',
      headers: {
        Authorization: 'MediaBrowser Client="E2E TV", Device="Living Room TV", DeviceId="e2e-browser-tv", Version="1.0"',
        'Content-Type': 'application/json',
      },
    });
    return response.json();
  });
  console.log('code digits:', (quickConnect.Code || '').length);

  const linkPage = await context.newPage();
  await linkPage.goto(BASE + '/sso/link');
  const signedInText = (await linkPage.locator('main.card p').first().innerText()).trim();
  console.log('link page:', signedInText.replace(/\n/g, ' '));
  await linkPage.fill('#code', quickConnect.Code);
  await linkPage.waitForSelector('#confirm:not([hidden])', { timeout: 15000 });
  const confirmText = (await linkPage.locator('#confirm p').first().innerText()).trim();
  console.log('confirm:', confirmText.replace(/\n/g, ' '));
  if (!confirmText.includes('Living Room TV')) problems.push('confirm did not name the TV');

  const typedWarning = await linkPage.locator('#url-warning').isVisible();
  if (typedWarning) problems.push('a typed code showed the link warning');
  const typedAge = (await linkPage.locator('#request-age').innerText()).trim();
  console.log('typed code age:', typedAge);
  if (!/^Requested /.test(typedAge)) problems.push('the typed code confirm did not show the request age');
  const typedDetail = (await linkPage.locator('#device-detail').innerText()).trim();
  console.log('typed code device:', typedDetail);
  if (!typedDetail.includes('Living Room TV') || !typedDetail.includes('E2E TV')) {
    problems.push('the typed code confirm did not show the device and app');
  }

  await linkPage.click('#approve');
  await linkPage.waitForLoadState('domcontentloaded');
  const resultText = (await linkPage.locator('main.card').innerText()).replace(/\n/g, ' | ');
  console.log('result:', resultText);
  if (!/is now signed in as alice/.test(resultText)) problems.push('link result did not confirm');

  const authenticated = await linkPage.evaluate(async (secret) => {
    const response = await fetch('/QuickConnect/Connect?secret=' + encodeURIComponent(secret));
    return (await response.json()).Authenticated;
  }, quickConnect.Secret);
  console.log('TV authenticated:', authenticated);
  if (authenticated !== true) problems.push('TV was not authorised');

  await context.close();
}

async function appShellTest(browser, problems) {
  const appContext = await browser.newContext();
  await appContext.addInitScript(() => {
    window.__oidcOpenedUrl = null;
    // This mirrors jellyfin-android's native/injectionScript.js as closely as
    // the login page needs. A partial stub is not enough: the web client calls
    // AppHost.init() and AppHost.getDeviceProfile() while it boots.
    window.NativeShell = {
      openUrl(url) {
        window.__oidcOpenedUrl = url;
      },
      getPlugins() {
        return [];
      },
      AppHost: {
        init() { },
        getDefaultLayout() {
          return 'mobile';
        },
        supports(command) {
          return String(command).toLowerCase() === 'externallinks';
        },
        getDeviceProfile(profileBuilder) {
          return typeof profileBuilder === 'function' ? profileBuilder() : profileBuilder;
        },
        deviceName() {
          return 'Pixel Test';
        },
        deviceId() {
          return 'pixel-test-device-id';
        },
        appName() {
          return 'Jellyfin Mobile (Android)';
        },
        appVersion() {
          return '1.0.0';
        },
        exit() { },
      },
    };
  });

  const appPage = await appContext.newPage();
  appPage.on('pageerror', (error) => problems.push('app pageerror: ' + error.message));

  let quickConnectSecret = null;
  appPage.on('response', async (response) => {
    if (!response.url().endsWith('/QuickConnect/Initiate')) return;
    try {
      const body = await response.json();
      if (body && body.Secret) quickConnectSecret = body.Secret;
    } catch (e) { /* not JSON */ }
  });

  await appPage.goto(BASE + '/web/index.html#/login', { waitUntil: 'domcontentloaded' });
  await appPage.waitForSelector('#oidc-login-button', { timeout: 20000 });

  await appPage.click('#oidc-login-button');
  await appPage.waitForFunction(
    () => typeof window.__oidcOpenedUrl === 'string' && window.__oidcOpenedUrl.length > 0,
    null,
    { timeout: 20000 });

  const opened = await appPage.evaluate(() => window.__oidcOpenedUrl);
  console.log('app opened:', opened);
  const match = /^http:\/\/127\.0\.0\.1:18196\/sso\/link\?code=(\d{6})$/.exec(opened || '');
  if (!match) {
    problems.push('the app did not open the link page with a code: ' + opened);
    await appContext.close();
    return;
  }
  const code = match[1];

  // Wait for the response handler to have seen the secret.
  for (let i = 0; i < 50 && !quickConnectSecret; i++) {
    await new Promise((resolve) => setTimeout(resolve, 100));
  }
  if (!quickConnectSecret) problems.push('the app did not start a Quick Connect request');
  if (quickConnectSecret && opened.includes(quickConnectSecret)) {
    problems.push('the Quick Connect secret leaked into the browser URL');
  }

  const waiting = (await appPage.locator('#oidc-login-status').innerText()).replace(/\n/g, ' | ');
  console.log('app waiting state:', waiting);
  if (!/Finish signing in in your browser/.test(waiting)) problems.push('the app did not show the waiting state');
  if (!waiting.includes(code)) problems.push('the app did not show the code');

  // The system browser is a separate context: it shares no cookies and no
  // localStorage with the app, exactly like a real external browser.
  const browserContext = await browser.newContext();
  const linkPage = await browserContext.newPage();
  linkPage.on('pageerror', (error) => problems.push('browser pageerror: ' + error.message));
  await linkPage.goto(opened, { waitUntil: 'domcontentloaded' });

  const signIn = linkPage.locator('a.button.block').first();
  if (await signIn.count()) {
    await signIn.click();
    await linkPage.waitForURL('**/sso/link?code=*', { timeout: 40000 });
  }

  await linkPage.waitForSelector('#code', { timeout: 20000 });
  const filled = await linkPage.inputValue('#code');
  console.log('pre-filled code matches:', filled === code);
  if (filled !== code) problems.push('the code was not carried through sign-in');

  await linkPage.waitForSelector('#confirm:not([hidden])', { timeout: 20000 });
  const confirmText = (await linkPage.locator('#confirm p').first().innerText()).replace(/\n/g, ' ').trim();
  console.log('app link confirm:', confirmText);

  const warningText = (await linkPage.locator('#url-warning').innerText()).replace(/\n/g, ' ').trim();
  const warningVisible = await linkPage.locator('#url-warning').isVisible();
  console.log('app link warning:', warningText);
  if (!warningVisible) problems.push('the URL-supplied code did not show the link warning');
  if (!/Only continue if you just tapped .+ in your own Jellyfin app\./.test(warningText)) {
    problems.push('the link warning does not name the sign-in action');
  }
  if (!/If someone sent you this link, stop\./.test(warningText)) {
    problems.push('the link warning is missing the stop instruction');
  }
  const warningAboveButton = await linkPage.evaluate(() => {
    const warning = document.getElementById('url-warning');
    const approve = document.getElementById('approve');
    return !!(warning && approve
      && (warning.compareDocumentPosition(approve) & Node.DOCUMENT_POSITION_FOLLOWING));
  });
  if (!warningAboveButton) problems.push('the link warning is not above the Yes button');

  const appAge = (await linkPage.locator('#request-age').innerText()).trim();
  console.log('app link age:', appAge);
  if (!/^Requested (just now|.+ ago)$/.test(appAge)) {
    problems.push('the app confirm did not show the request age');
  }
  const appDetail = (await linkPage.locator('#device-detail').innerText()).trim();
  console.log('app link device:', appDetail);
  if (!appDetail.includes('Pixel Test') || !appDetail.includes('Jellyfin Mobile (Android)')) {
    problems.push('the app confirm did not show the device and app');
  }

  // Opening the URL (and the read-only lookup it runs) must not approve the
  // code; only the confirmation submit does.
  const before = quickConnectSecret
    ? await appContext.request.get(BASE + '/QuickConnect/Connect?secret=' + encodeURIComponent(quickConnectSecret))
    : null;
  const beforeJson = before ? await before.json() : null;
  console.log('TV authenticated before approval:', beforeJson && beforeJson.Authenticated);
  if (!beforeJson || beforeJson.Authenticated !== false) {
    problems.push('opening the link URL approved the code');
  }

  await Promise.all([
    linkPage.waitForNavigation({ waitUntil: 'domcontentloaded' }),
    linkPage.click('#approve'),
  ]);
  const resultText = (await linkPage.locator('main.card').innerText()).replace(/\n/g, ' | ');
  console.log('app link result:', resultText);
  if (!/is now signed in as alice/.test(resultText)) problems.push('the browser did not approve the app code');

  // A URL code whose request is unknown is not pre-filled and does not reach
  // the confirmation block. The user has to type the code from the device.
  await linkPage.goto(BASE + '/sso/link?code=000001', { waitUntil: 'domcontentloaded' });
  await linkPage.waitForSelector('#code', { timeout: 20000 });
  const unknownFilled = await linkPage.inputValue('#code');
  const unknownWarning = await linkPage.locator('#url-warning').isVisible();
  const unknownConfirm = await linkPage.locator('#confirm').isVisible();
  console.log('unknown URL code pre-filled:', JSON.stringify(unknownFilled));
  if (unknownFilled !== '') problems.push('an unknown URL code was pre-filled');
  if (unknownWarning) problems.push('an unknown URL code showed the link warning');
  if (unknownConfirm) problems.push('an unknown URL code reached the confirmation');

  // The code that was just approved is no longer a fresh request, so it is not
  // pre-filled either (the same rule as a code older than three minutes).
  await linkPage.goto(BASE + '/sso/link?code=' + encodeURIComponent(code), { waitUntil: 'domcontentloaded' });
  await linkPage.waitForSelector('#code', { timeout: 20000 });
  const usedFilled = await linkPage.inputValue('#code');
  console.log('approved URL code pre-filled:', JSON.stringify(usedFilled));
  if (usedFilled !== '') problems.push('an already-approved URL code was pre-filled');

  // A URL code older than three minutes must not be pre-filled either. Create
  // a real request and let it cross the limit; Quick Connect keeps it for ten
  // minutes, so it is still a valid code when the page is opened.
  const oldResponse = await browserContext.request.post(BASE + '/QuickConnect/Initiate', {
    headers: {
      Authorization: 'MediaBrowser Client="E2E Ageing", Device="Old Request", DeviceId="e2e-old-request", Version="1.0"',
    },
  });
  const oldRequest = await oldResponse.json().catch(() => null);
  if (!oldRequest || !/^[0-9]{6}$/.test(String(oldRequest.Code || ''))) {
    problems.push('could not create the ageing Quick Connect request');
  } else {
    console.log('waiting 185 seconds for the URL-code freshness limit…');
    await new Promise((resolve) => setTimeout(resolve, 185000));
    await linkPage.goto(BASE + '/sso/link?code=' + encodeURIComponent(oldRequest.Code), {
      waitUntil: 'domcontentloaded',
    });
    await linkPage.waitForSelector('#code', { timeout: 20000 });
    const oldFilled = await linkPage.inputValue('#code');
    console.log('old URL code pre-filled:', JSON.stringify(oldFilled));
    if (oldFilled !== '') problems.push('a URL code older than three minutes was pre-filled');
  }

  // The app page polls /QuickConnect/Connect, calls
  // /Users/AuthenticateWithQuickConnect and reloads into the signed-in client.
  await appPage.waitForFunction(() => {
    try {
      const raw = localStorage.getItem('jellyfin_credentials');
      if (!raw) return false;
      const parsed = JSON.parse(raw);
      const server = (parsed.Servers || [])[0] || {};
      return !!server.AccessToken && !!server.UserId;
    } catch (e) {
      return false;
    }
  }, null, { timeout: 45000 });

  await appPage.waitForURL('**/web/index.html*', { timeout: 20000 }).catch(() => { });
  const appUser = await appPage.evaluate(async () => {
    const parsed = JSON.parse(localStorage.getItem('jellyfin_credentials'));
    const server = (parsed.Servers || [])[0] || {};
    const response = await fetch('/Users/Me', {
      headers: { Authorization: 'MediaBrowser Token="' + server.AccessToken + '"' },
    });
    return response.ok ? (await response.json()).Name : 'HTTP ' + response.status;
  });
  console.log('app ended up as:', appUser);
  if (appUser !== 'alice') problems.push('the app did not end up signed in as alice');
  console.log('app url:', appPage.url());

  await browserContext.close();
  await appContext.close();
}

(async () => {
  const browser = await chromium.launch({ args: ['--no-sandbox'] });
  const problems = [];

  await browserFlowTest(browser, problems);
  await appShellTest(browser, problems);

  await browser.close();

  if (problems.length) {
    console.log('PROBLEMS:', problems.join('; '));
    process.exit(1);
  }

  console.log('BROWSER E2E OK');
})().catch((error) => {
  console.error('FAILED:', error);
  process.exit(1);
});
