// Optional browser check for the TV-link flow.
//
// It expects the throwaway stack from run.sh to still be running
// (PUBLISH_DIR=... KEEP=1 ./tests/e2e/run.sh), with Jellyfin on the
// "jfsso-e2e" Docker network. Run it from a container that has Chromium and
// the playwright-core npm package:
//
//   docker run --rm --network host -e PLAYWRIGHT_BROWSERS_PATH=/ms-playwright \
//     -v "$PWD/tests/e2e:/w" -w /w mcr.microsoft.com/playwright:v1.55.0-noble \
//     node browser.js
//
// It uses --network host because the throwaway Jellyfin's public base URL is
// http://127.0.0.1:18196 (the plugin refuses to build a redirect URI from the
// request Host header).
//
// It signs in through the mock provider in a real browser, checks that the
// stock web client's localStorage credentials were written, then links a
// simulated TV through the page.

const { chromium } = require('playwright-core');

(async () => {
  const browser = await chromium.launch({ args: ['--no-sandbox'] });
  const context = await browser.newContext();
  const page = await context.newPage();
  const base = 'http://127.0.0.1:18196';
  const problems = [];

  page.on('pageerror', (error) => problems.push('pageerror: ' + error.message));

  await page.goto(base + '/sso/start?returnUrl=%2Fsso%2Flink', { waitUntil: 'domcontentloaded' });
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
  await linkPage.goto(base + '/sso/link');
  const signedInText = (await linkPage.locator('main.card p').first().innerText()).trim();
  console.log('link page:', signedInText.replace(/\n/g, ' '));
  await linkPage.fill('#code', quickConnect.Code);
  await linkPage.waitForSelector('#confirm:not([hidden])', { timeout: 15000 });
  const confirmText = (await linkPage.locator('#confirm p').innerText()).trim();
  console.log('confirm:', confirmText.replace(/\n/g, ' '));
  if (!confirmText.includes('Living Room TV')) problems.push('confirm did not name the TV');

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
