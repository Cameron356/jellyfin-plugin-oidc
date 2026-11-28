// Checks the admin configuration page in a real browser. It signs in with the
// normal password form (proving password login still works), opens the plugin
// page inside the web app, tests the connection, reads the audit view and saves.
// Same prerequisites as browser.js (KEEP=1 stack, --network host).

const { chromium } = require('playwright-core');

const base = 'http://127.0.0.1:18196';
const problems = [];

(async () => {
  const browser = await chromium.launch({ args: ['--no-sandbox'] });
  const page = await (await browser.newContext()).newPage();
  page.on('pageerror', (error) => problems.push('pageerror: ' + error.message));
  page.on('console', (message) => {
    if (message.type() === 'error') console.log('console:', message.text());
  });

  await page.goto(base + '/web/index.html', { waitUntil: 'domcontentloaded' });
  await page.waitForSelector('#txtManualName', { timeout: 30000 });
  await page.fill('#txtManualName', 'admin');
  await page.fill('#txtManualPassword', 'e2e-admin-pass');
  await page.getByRole('button', { name: 'Sign In', exact: true }).click();
  await page.waitForURL((url) => !url.toString().includes('/login'), { timeout: 30000 });
  console.log('logged in at:', page.url());
  if (!page.url().includes('/home')) problems.push('password login did not reach home');

  await page.goto(base + '/web/index.html#/configurationpage?name=OIDC', { waitUntil: 'domcontentloaded' });
  await page.waitForSelector('#issuer', { timeout: 30000 });
  await page.waitForFunction(() => (document.querySelector('#issuer') || {}).value?.includes('/alice'), { timeout: 15000 });
  await page.waitForFunction(() => (document.querySelector('#allowedGroups') || {}).value?.includes('media-users'), { timeout: 15000 });
  const issuer = await page.inputValue('#issuer');
  const allowed = await page.inputValue('#allowedGroups');
  console.log('issuer field:', issuer);
  console.log('allowed groups field:', allowed.replace(/\n/g, ','));
  if (!issuer.includes('/alice')) problems.push('settings did not load');
  if (!allowed.includes('media-users')) problems.push('allowed groups did not load');

  const mode = await page.inputValue('#firstSignInMode');
  console.log('first sign-in mode:', mode);
  if (mode !== 'trust-username') problems.push('the saved first sign-in mode did not load');
  const modeWarning = await page.locator('#mode-warning').isVisible();
  console.log('unsafe mode warning visible:', modeWarning);
  if (!modeWarning) problems.push('the trust-username warning was not shown');
  const trustConfirmVisible = await page.locator('#trust-confirm-container').isVisible();
  console.log('trust confirmation field visible:', trustConfirmVisible);
  if (!trustConfirmVisible) problems.push('the trust-username confirmation field was not shown');

  const showLoginButton = await page.isChecked('#showLoginButton');
  console.log('login-page button setting:', showLoginButton);
  if (!showLoginButton) problems.push('the login-page button setting did not load as on');
  const loginButtonStatus = await page.locator('#login-button-status').innerText();
  console.log('login-page button status:', loginButtonStatus);
  if (!/File Transformation detected/.test(loginButtonStatus)) {
    problems.push('the login-page button status did not report File Transformation');
  }
  const scriptSnippet = await page.locator('#script-snippet').innerText();
  console.log('manual script snippet:', scriptSnippet);
  if (!scriptSnippet.includes('/sso/login.js')) problems.push('the manual script tag snippet was not shown');

  await page.waitForSelector('#pending-body tr', { timeout: 15000 });
  const pendingRows = await page.locator('#pending-body tr').count();
  const pendingText = await page.locator('#pending-body').innerText();
  console.log('pending rows:', pendingRows, '|', pendingText.replace(/\n/g, ' '));
  if (!pendingRows) problems.push('the pending table did not render');

  const pendingColumns = await page.evaluate(() => {
    const table = document.querySelector('#pending-body').closest('table');
    return Array.from(table.querySelectorAll('thead th')).map((th) => th.textContent.trim());
  });
  console.log('pending columns:', pendingColumns.join(' | '));
  if (!pendingColumns.includes('Subject')) problems.push('the pending table has no Subject column');

  if (pendingText.includes('No requests are waiting')) {
    problems.push('no pending request was available to check the subject and confirmation');
  } else {
    const firstPendingSubject = (
      await page.locator('#pending-body tr').first().locator('td').nth(2).innerText()
    ).trim();
    console.log('first pending subject:', firstPendingSubject);
    if (!firstPendingSubject) problems.push('the pending table does not show the subject');

    // Approving must ask for confirmation and repeat the subject. Dismissing the
    // dialog leaves the request in place and the buttons usable.
    let dialogText = '';
    const dialogPromise = new Promise((resolve) => {
      page.once('dialog', async (dialog) => {
        const message = dialog.message();
        await dialog.dismiss();
        resolve(message);
      });
    });
    await page.locator('#pending-body tr').first().getByRole('button', { name: 'Approve' }).click();
    dialogText = await Promise.race([
      dialogPromise,
      new Promise((resolve) => setTimeout(() => resolve(''), 5000)),
    ]);
    console.log('approve confirmation:', dialogText.split('\n').join(' | '));
    if (!dialogText.includes('Subject: ' + firstPendingSubject)) {
      problems.push('the approve confirmation did not repeat the subject');
    }
    const pendingRowsAfter = await page.locator('#pending-body tr').count();
    if (pendingRowsAfter !== pendingRows) problems.push('dismissing the confirmation changed the pending list');
    if (await page.locator('#pending-body tr').first().getByRole('button', { name: 'Approve' }).isDisabled()) {
      problems.push('dismissing the confirmation left the buttons disabled');
    }
  }

  const hasAddLink = await page.locator('#link-subject').isVisible();
  if (!hasAddLink) problems.push('the add-link form is missing');

  await page.click('#test');
  await page.waitForFunction(
    () => {
      const box = document.querySelector('#test-result');
      return box && !box.hidden && box.textContent.includes('Discovery OK');
    },
    { timeout: 15000 }
  );
  const testText = await page.locator('#test-result').innerText();
  console.log('test result:', testText.split('\n')[0]);
  if (!testText.includes('Advertises email_verified')) problems.push('the connection test did not report email_verified');

  const rows = await page.locator('#audit-body tr').count();
  const firstRow = rows ? await page.locator('#audit-body tr').first().innerText() : '(none)';
  console.log('audit rows:', rows, '| first:', firstRow.replace(/\n/g, ' '));
  if (!rows) problems.push('audit table was empty');

  await page.waitForSelector('#links-body tr', { timeout: 15000 });
  const linkRows = await page.locator('#links-body tr').count();
  const firstLink = await page.locator('#links-body tr').first().innerText();
  console.log('link rows:', linkRows, '| first:', firstLink.replace(/\n/g, ' '));
  if (!linkRows) problems.push('linked accounts table was empty');
  if (!firstLink.includes('alice')) problems.push('linked accounts did not name alice');

  // Remove the first link through the table's button.
  await page.locator('#links-body tr').first().locator('button').click();
  await page.waitForFunction(
    (count) => document.querySelectorAll('#links-body tr').length === count - 1,
    linkRows,
    { timeout: 15000 }
  );
  console.log('unlinked one account, rows now:', await page.locator('#links-body tr').count());

  // Linking a provider identity to an administrator needs a typed confirmation.
  await page.waitForFunction(
    () => document.querySelectorAll('#link-user option').length > 1,
    { timeout: 15000 }
  );
  const adminUser = await page.evaluate(() => {
    const select = document.querySelector('#link-user');
    const option = Array.from(select.options).find((item) => item.textContent.includes('(administrator'));
    return option ? { value: option.value, label: option.textContent } : null;
  });
  if (!adminUser) {
    problems.push('the user picker did not mark an administrator');
  } else {
    const username = adminUser.label.split(' (')[0];
    console.log('administrator picker entry:', adminUser.label);
    await page.selectOption('#link-user', adminUser.value);
    await page.waitForFunction(
      () => !document.querySelector('#link-admin-confirm-container').hidden,
      { timeout: 10000 }
    );
    await page.fill('#link-subject', 'browser-admin-subject');
    await page.click('#add-link');
    await page.waitForFunction(
      () => (document.querySelector('#link-status') || {}).textContent?.includes('Type the administrator'),
      { timeout: 10000 }
    );
    console.log('add-link without confirmation:', await page.locator('#link-status').innerText());
    await page.fill('#link-admin-confirm', username);
    await page.click('#add-link');
    await page.waitForFunction(
      () => (document.querySelector('#link-status') || {}).textContent?.startsWith('Linked'),
      { timeout: 15000 }
    );
    console.log('add-link confirmed:', await page.locator('#link-status').innerText());
  }

  // Saving the unsafe mode needs the typed acknowledgement too.
  await page.click('#save');
  await page.waitForFunction(
    () => (document.querySelector('#save-status') || {}).textContent?.includes('Type I understand'),
    { timeout: 10000 }
  );
  console.log('save without confirmation:', await page.locator('#save-status').innerText());
  await page.fill('#trustConfirm', 'I understand');

  await page.click('#save');
  await page.waitForFunction(
    () => (document.querySelector('#save-status') || {}).textContent?.includes('Saved'),
    { timeout: 15000 }
  );
  console.log('save status:', await page.locator('#save-status').innerText());

  await browser.close();

  if (problems.length) {
    console.log('PROBLEMS:', problems.join('; '));
    process.exit(1);
  }

  console.log('ADMIN PAGE E2E OK');
})().catch((error) => {
  console.error('FAILED:', error);
  process.exit(1);
});
