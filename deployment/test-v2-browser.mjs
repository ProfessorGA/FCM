import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { randomBytes } from 'node:crypto';
import { readFile, readdir } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { extname, join, resolve, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
import { setTimeout } from 'node:timers/promises';

const fixture = process.env;
const api = new URL(fixture.FCM_BROWSER_API);
if (api.protocol !== 'http:' || api.hostname !== 'localhost' || !api.port ||
    !fixture.FCM_BROWSER_ADMIN_PASSWORD || !fixture.FCM_BROWSER_LEGACY_PASSWORD || !fixture.FCM_BROWSER_MAIL) {
  throw new Error('Run this browser smoke inside the disposable V1 upgrade test.');
}
const assets = resolve(fixture.FCM_BROWSER_ASSETS);
const origin = 'http://localhost:4297';
const { chromium } = await import(fixture.FCM_PLAYWRIGHT_MODULE
  ? pathToFileURL(resolve(fixture.FCM_PLAYWRIGHT_MODULE)).href : 'playwright');
const mime = { '.html': 'text/html', '.js': 'application/javascript', '.css': 'text/css', '.json': 'application/json',
  '.png': 'image/png', '.webmanifest': 'application/manifest+json', '.svg': 'image/svg+xml', '.mp3': 'audio/mpeg' };

const server = createServer(async (request, response) => {
  const path = new URL(request.url, origin).pathname;
  if (path === '/runtime-config.json') {
    response.writeHead(200, { 'Content-Type': 'application/json' });
    response.end(JSON.stringify({ apiOrigin: api.origin, hubOrigin: api.origin }));
    return;
  }
  const filename = resolve(assets, extname(path) ? '.' + path : 'index.html');
  if (!filename.startsWith(assets + sep)) { response.writeHead(404).end(); return; }
  try {
    const body = await readFile(filename);
    response.writeHead(200, { 'Content-Type': mime[extname(filename)] ?? 'application/octet-stream' }).end(body);
  } catch { response.writeHead(404).end(); }
});

async function mailLink(email) {
  for (let attempt = 0; attempt < 120; attempt++) {
    const files = await readdir(fixture.FCM_BROWSER_MAIL).catch(error => {
      if (error.code === 'ENOENT') return [];
      throw error;
    });
    for (const file of files.filter(file => file.endsWith('.eml'))) {
      const content = new TextDecoder().decode(await readFile(join(fixture.FCM_BROWSER_MAIL, file)));
      if (!content.startsWith('To: ' + email + '\r\n')) continue;
      const token = /\/verify\?token=([a-zA-Z0-9_-]{43})/.exec(content)?.[1];
      if (token) return origin + '/verify?token=' + token;
    }
    await setTimeout(100);
  }
  throw new Error('Verification email did not reach the disposable pickup folder.');
}

async function signIn(page, user, password) {
  await page.goto(origin + '/login');
  assert.ok(await page.getByRole('checkbox', { name: 'Allow location for this sign-in' }).isChecked());
  await page.getByLabel('Username', { exact: true }).fill(user);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
}

async function verifyPasswordHelp(browser) {
  const requester = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
  const admin = await browser.newContext({ viewport: { width: 1200, height: 800 } });
  try {
    const person = await requester.newPage();
    await person.goto(origin + '/login');
    await person.getByRole('link', { name: 'Forgot password?' }).click();
    await person.getByRole('link', { name: 'Ask Admin for a temporary password' }).click();
    await person.getByLabel('Username', { exact: true }).fill('fixturereview');
    await person.getByLabel(/Message to Admin/).fill('I lost the password used in this test.');
    await person.getByRole('button', { name: 'Request a temporary password' }).click();
    await person.getByText('I lost the password used in this test.', { exact: true }).waitFor();
    await person.reload();
    await person.getByText('I lost the password used in this test.', { exact: true }).waitFor();

    const logged = await admin.request.post(api.origin + '/api/v1/admin/login', {
      headers: { Origin: origin }, data: { username: 'fixtureadmin', password: fixture.FCM_BROWSER_ADMIN_PASSWORD, durationMinutes: 15 },
    });
    assert.equal(logged.status(), 200);
    const operator = await admin.newPage();
    await operator.goto(origin + '/admin/password-recovery');
    await operator.getByRole('button', { name: /^fixturereview/ }).click();
    await operator.getByLabel('Reply to requester').fill('I can reach you through your saved contact.');
    await operator.getByRole('button', { name: 'Send reply', exact: true }).click();
    await operator.getByText('I can reach you through your saved contact.', { exact: true }).waitFor();
    await person.getByRole('button', { name: 'Refresh conversation' }).click();
    await person.getByText('I can reach you through your saved contact.', { exact: true }).waitFor();
    await operator.getByRole('button', { name: 'Review saved contact' }).click();
    await operator.getByRole('checkbox', { name: 'I verified ownership through this saved contact.' }).check();
    await operator.getByRole('button', { name: 'Generate temporary password' }).click();
    const temporary = await operator.getByLabel('One-time password', { exact: true }).inputValue();
    assert.equal(temporary.length, 43);
    await operator.getByRole('button', { name: 'Hide password' }).click();

    const recovered = randomBytes(24).toString('base64url');
    await person.getByRole('link', { name: 'Use a temporary password' }).click();
    await person.getByLabel('Username', { exact: true }).fill('fixturereview');
    await person.getByLabel('Temporary password', { exact: true }).fill(temporary);
    await person.getByLabel('New password', { exact: true }).fill(recovered);
    await person.getByLabel('Confirm new password', { exact: true }).fill(recovered);
    await person.getByRole('button', { name: 'Change password', exact: true }).click();
    await person.getByText('Password changed. Sign in with your new password.').waitFor();
    await signIn(person, 'fixturereview', recovered);
    await person.waitForURL(url => url.pathname === '/app');
    await person.goto(origin + '/app/profile');
    await person.getByRole('link', { name: 'Change password', exact: true }).click();
    const changed = randomBytes(24).toString('base64url');
    await person.getByLabel('Current password', { exact: true }).fill(recovered);
    await person.getByLabel('New password', { exact: true }).fill(changed);
    await person.getByLabel('Confirm new password', { exact: true }).fill(changed);
    await person.getByRole('button', { name: 'Change password', exact: true }).click();
    await person.getByText('Password changed. Sign in with your new password.').waitFor();
    await signIn(person, 'fixturereview', changed);
    await person.waitForURL(url => url.pathname === '/app');
    console.log('Playwright Chromium verified signed-out recovery chat, Admin issuance, one-time replacement, and a member changing the password.');
  } finally {
    await Promise.all([requester.close(), admin.close()]);
  }
}

async function verifyPresence(context, page) {
  await page.close();
  const { HubConnectionBuilder, HttpTransportType, LogLevel } =
    createRequire(new URL('../frontend/package.json', import.meta.url))('@microsoft/signalr');
  const cookies = (await context.cookies(api.origin)).map(cookie => cookie.name + '=' + cookie.value).join('; ');
  const headers = { Cookie: cookies, Origin: origin };
  const consent = enabled => context.request.put(api.origin + '/api/v1/privacy', {
    headers, data: { analyticsAccepted: false, presenceAnalyticsAccepted: enabled },
  });
  const startHub = async () => {
    const transport = new HubConnectionBuilder().withUrl(api.origin + '/hubs/realtime', {
      skipNegotiation: true, transport: HttpTransportType.WebSockets, headers,
    }).configureLogging(LogLevel.None).build();
    await transport.start();
    return transport;
  };
  const observations = async () => (await (await context.request.get(api.origin + '/api/v1/privacy/export', { headers })).json()).observedPresence;
  assert.deepEqual(await observations(), []);
  assert.equal((await consent(true)).status(), 200);
  const [first, second] = await Promise.all([startHub(), startHub()]);
  try {
    const start = Date.now();
    await first.invoke('ReportPresence', true, true);
    await setTimeout(1300);
    await second.invoke('ReportPresence', true, true);
    await setTimeout(1800);
    await first.invoke('ReportPresence', true, true);
    await second.invoke('ReportPresence', true, true);
    const window = Math.ceil((Date.now() - start) / 1000) + 1;
    let report = [];
    for (let attempt = 0; attempt < 30 && report.length === 0; attempt++) {
      await setTimeout(1200);
      report = await observations();
    }
    assert.equal(report.length, 1);
    assert.ok(report[0].activeSeconds >= 2 && report[0].activeSeconds <= window);
    assert.ok(report[0].connectedSeconds >= report[0].activeSeconds && report[0].connectedSeconds <= window);
    assert.equal((await consent(false)).status(), 200);
    await first.invoke('ReportPresence', true, true);
    await setTimeout(1200);
    await first.invoke('ReportPresence', true, true);
    await setTimeout(31_000);
    assert.deepEqual(await observations(), report);
    console.log('Presence smoke verified separate consent, overlapping WebSocket intervals and opt-out.');
  } finally { await Promise.all([first.stop(), second.stop()]); }
}

await new Promise((done, fail) => server.once('error', fail).listen(4297, '127.0.0.1', done));
try {
  const browser = await chromium.launch({
    executablePath: fixture.FCM_CHROMIUM_PATH || undefined,
    args: fixture.FCM_BROWSER_TEST_MEDIA === 'true'
      ? ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream'] : [],
  });
  try {
    const desktop = await browser.newContext({ viewport: { width: 1366, height: 820 } });
    const page = await desktop.newPage();
    const problem = [];
    page.on('pageerror', error => problem.push(error.name));
    const suffix = randomBytes(5).toString('hex');
    const user = 'browser' + suffix;
    const email = user + '@example.test';
    const phoneNumber = '+1 202 555 0149';
    const password = randomBytes(18).toString('base64url') + '!App';
    const jsonHeaders = { Origin: origin };
    const requireVerification = fixture.FCM_BROWSER_STRICT_APPROVAL === 'true';

    await page.goto(origin + '/register');
    await page.getByLabel('Full name', { exact: true }).fill('Isolated browser member');
    await page.getByLabel('Username', { exact: true }).fill(user);
    await page.getByLabel('Email address', { exact: true }).fill(email);
    await page.getByLabel('Phone number', { exact: true }).fill(phoneNumber);
    await page.getByLabel('Password', { exact: true }).fill(password);
    await page.getByLabel('I acknowledge the privacy', { exact: true }).check();
    await page.getByRole('button', { name: 'Create account' }).click();
    await page.getByRole('dialog').getByRole('heading', {
      name: requireVerification ? 'Verify your email' : 'Admin approval pending', exact: true,
    }).waitFor();
    await signIn(page, user, password);
    if (requireVerification) {
      await page.getByRole('heading', { name: 'Verify your email', exact: true }).waitFor();
    } else {
      await page.getByText('Admin approval is pending. You can use FCM while you wait.', { exact: true }).waitFor();
      await page.goto(origin + '/account/status');
      await page.getByRole('heading', { name: 'Admin approval pending', exact: true }).waitFor();
    }
    const restricted = await desktop.request.get(api.origin + '/api/v1/conversations', { headers: jsonHeaders });
    assert.equal(restricted.status(), requireVerification ? 403 : 200);
    const pushUrl = api.origin + '/api/v1/notifications/push';
    const pendingAlerts = await desktop.request.get(pushUrl, { headers: jsonHeaders });
    assert.equal(pendingAlerts.status(), 200);
    const pendingCategories = (await pendingAlerts.json()).categories;
    if (requireVerification) {
      assert.deepEqual(Object.keys(pendingCategories).sort(), ['account', 'support']);
    } else {
      assert.equal(pendingCategories.messages, false);
      assert.equal(pendingCategories.gameInvites, false);
    }
    const preferences = await desktop.request.put(pushUrl + '/categories', {
      headers: jsonHeaders, data: { account: true, gameInvites: true },
    });
    assert.equal(preferences.status(), 204);
    const session = await (await desktop.request.get(api.origin + '/api/v1/auth/session')).json();

    if (requireVerification) {
      await page.goto(await mailLink(email));
      await page.getByRole('button', { name: 'Verify email', exact: true }).click();
      await page.getByRole('link', { name: 'Continue to sign in', exact: true }).waitFor();
    }
    const staff = await browser.newContext();
    const admin = await staff.request.post(api.origin + '/api/v1/admin/login',
      { headers: jsonHeaders, data: { username: 'fixtureadmin', password: fixture.FCM_BROWSER_ADMIN_PASSWORD, durationMinutes: 15 } });
    assert.equal(admin.status(), 200);
    const staffPage = await staff.newPage();
    await staffPage.goto(origin + '/admin/users');
    const account = staffPage.locator('.list-row').filter({ hasText: '@' + user });
    await account.getByRole('button', { name: 'Approve', exact: true }).click();
    await staffPage.getByText(email, { exact: true }).waitFor();
    await staffPage.getByText(phoneNumber, { exact: true }).waitFor();
    if (requireVerification) {
      await staffPage.getByLabel('Reason for approval').fill('Isolated Playwright browser acceptance');
    }
    await staffPage.getByRole('button', { name: 'Approve account', exact: true }).click();
    await staffPage.getByText('Account approved.', { exact: true }).waitFor();
    const reviewed = await (await desktop.request.get(api.origin + '/api/v1/auth/session')).json();
    assert.equal(reviewed.sessionId, session.sessionId);
    assert.equal(reviewed.status, 'approved');
    const approvedAlerts = await desktop.request.get(pushUrl, { headers: jsonHeaders });
    const { categories } = await approvedAlerts.json();
    assert.equal(categories.account, true);
    assert.equal(categories.gameInvites, !requireVerification);

    await page.goto(origin + '/app/roadmap');
    await page.getByRole('heading', { name: 'What’s Next', exact: true }).waitFor();
    await page.getByLabel('Title', { exact: true }).fill('A browser test suggestion');
    await page.getByLabel('Details', { exact: true }).fill('A suggestion in the disposable database.');
    await page.getByRole('button', { name: 'Submit suggestion' }).click();
    await page.getByRole('heading', { name: 'A browser test suggestion', exact: true }).waitFor();
    await page.getByRole('button', { name: 'Collapse sidebar' }).click();
    await page.getByRole('button', { name: 'Expand sidebar' }).waitFor();
    assert.deepEqual(problem, []);

    const mobile = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
    const phone = await mobile.newPage();
    await signIn(phone, 'fixturealice', fixture.FCM_BROWSER_LEGACY_PASSWORD);
    await phone.getByRole('link', { name: /^Coin wallet, \d+ coins$/ }).click();
    await phone.waitForURL(origin + '/app/wallet');
    const nav = phone.getByRole('navigation', { name: 'Quick navigation' });
    await nav.getByRole('link', { name: 'Explore', exact: true }).click();
    await phone.getByRole('heading', { name: 'Explore', exact: true }).waitFor();
    await phone.getByRole('button', { name: 'Create space', exact: true }).click();
    await phone.getByLabel('Name', { exact: true }).fill('Weekend ideas');
    await phone.getByRole('button', { name: 'Create and open', exact: true }).click();
    await phone.getByRole('heading', { name: 'Post in Weekend ideas', exact: true }).waitFor();
    await phone.getByLabel('Post type', { exact: true }).selectOption('poll');
    await phone.getByLabel('Post text', { exact: true }).fill('Where should we meet?');
    await phone.getByLabel('Choice 1', { exact: true }).fill('The park');
    await phone.getByLabel('Choice 2', { exact: true }).fill('The library');
    await phone.getByRole('button', { name: 'Publish', exact: true }).click();
    await phone.getByRole('button', { name: 'The park · 0 votes', exact: true }).click();
    await phone.getByRole('button', { name: 'The park · 1 vote', exact: true, pressed: true }).waitFor();
    await phone.getByRole('button', { name: 'Feed', exact: true }).click();
    await phone.getByText('Where should we meet?', { exact: true }).waitFor({ state: 'hidden' });
    await phone.goto(origin + '/app/challenges');
    await phone.getByRole('heading', { name: 'Daily challenge', exact: true }).waitFor();
    await phone.getByRole('button', { name: 'Join leaderboard', exact: true }).click();
    await phone.getByRole('button', { name: 'This month', exact: true }).click();
    await phone.getByRole('button', { name: 'This month', exact: true, pressed: true }).waitFor();
    await phone.getByRole('button', { name: 'Leave leaderboard', exact: true }).click();
    await phone.getByRole('button', { name: 'Join leaderboard', exact: true }).waitFor();
    await nav.getByRole('link', { name: 'Games', exact: true }).click();
    await phone.getByText('Draw and Guess', { exact: true }).waitFor();
    const prism = phone.getByRole('article').filter({ has: phone.getByRole('heading', { name: 'Prism Circuit', exact: true }) });
    await prism.getByRole('button', { name: 'Play solo', exact: true }).click();
    await phone.getByRole('button', { name: 'Create solo game', exact: true }).click();
    await phone.getByRole('button', { name: 'Mark ready', exact: true }).click();
    await phone.getByRole('button', { name: 'Start game', exact: true }).click();
    const table = phone.getByRole('region', { name: 'Prism Circuit', exact: true });
    await table.getByRole('button', { name: /^Day lane/i }).waitFor();
    await table.getByRole('button', { name: /^Night lane/i }).waitFor();
    await table.getByRole('group', { name: 'Cards in your hand' }).getByRole('button').first().waitFor();
    assert.equal(await phone.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    console.log('Playwright Chromium verified V2 signup, chat access policy, Admin contact review, roadmap, interest-space voting and leaderboard controls.');
    if (fixture.FCM_BROWSER_TEST_MEDIA === 'true') {
      await mobile.grantPermissions(['camera', 'microphone'], { origin });
      await phone.setViewportSize({ width: 320, height: 480 });
      await phone.goto(origin + '/app/chats/' + fixture.FCM_BROWSER_LEGACY_CONVERSATION);
      const thread = phone.getByRole('region', { name: 'Open conversation' });
      await phone.getByRole('button', { name: 'Add attachment', exact: true }).click();
      const image = await phone.evaluate(async () => {
        const canvas = document.createElement('canvas');
        canvas.width = 48;
        canvas.height = 192;
        const context = canvas.getContext('2d');
        context.fillStyle = 'yellow';
        context.fillRect(0, 0, canvas.width, canvas.height);
        const blob = await new Promise(done => canvas.toBlob(done, 'image/png'));
        return [...new Uint8Array(await blob.arrayBuffer())];
      });
      await phone.getByLabel('Choose a photo to attach').setInputFiles({
        name: 'test.png', mimeType: 'image/png', buffer: Buffer.from(image),
      });
      await phone.getByLabel('Caption', { exact: true }).fill('An isolated browser photo');
      const send = phone.getByRole('dialog', { name: 'Chat attachment' }).getByRole('button', { name: 'Send for 10 coins' });
      await send.waitFor();
      await phone.evaluate(() => {
        Object.defineProperty(window.visualViewport, 'height', { value: 265, configurable: true });
        window.visualViewport.dispatchEvent(new Event('resize'));
      });
      assert.ok(await send.evaluate(button => {
        const area = button.getBoundingClientRect();
        const viewport = window.visualViewport;
        const hit = document.elementFromPoint(area.left + area.width / 2, area.top + area.height / 2);
        return area.top >= viewport.offsetTop && area.bottom <= viewport.offsetTop + viewport.height + 1 && button.contains(hit);
      }), 'The attachment send action must stay inside the keyboard-sized visual viewport');
      await send.click();
      await phone.evaluate(() => {
        delete window.visualViewport.height;
        window.visualViewport.dispatchEvent(new Event('resize'));
      });
      await thread.getByText('An isolated browser photo', { exact: true }).waitFor();
      await phone.getByRole('button', { name: 'Add attachment', exact: true }).click();
      await phone.getByRole('button', { name: 'Record voice', exact: true }).click();
      await phone.getByText('Recording 2 s', { exact: true }).waitFor();
      await phone.getByRole('button', { name: 'Stop recording', exact: true }).click();
      await phone.getByLabel('Caption', { exact: true }).fill('An isolated browser recording');
      const recordingUpload = phone.waitForResponse(response => response.request().method() === 'PUT' &&
        /\/conversations\/[^/]+\/attachments\/[^/]+$/.test(response.url()));
      await phone.getByRole('button', { name: 'Send for 50 coins' }).click();
      const uploaded = await recordingUpload;
      assert.equal(uploaded.status(), 200, await uploaded.text());
      await thread.getByText('An isolated browser recording', { exact: true }).waitFor();
      await phone.goto(origin + '/app/explore');
      await phone.getByRole('combobox', { name: 'Post type', exact: true }).selectOption('photo');
      await phone.getByLabel('Choose a photo', { exact: true }).setInputFiles({
        name: 'explore-test.png', mimeType: 'image/png', buffer: Buffer.from(image),
      });
      await phone.getByRole('img', { name: 'Photo preview', exact: true }).waitFor();
      await phone.getByLabel('Caption or photo description', { exact: true }).fill('An isolated browser Explore photo');
      await phone.getByRole('button', { name: 'Publish', exact: true }).click();
      const published = phone.getByRole('article').filter({ hasText: 'An isolated browser Explore photo' });
      await published.getByRole('img', { name: 'Photo shared in Explore', exact: true }).waitFor();
      await phone.waitForFunction(() => [...document.images].some(image => image.alt === 'Photo shared in Explore' && image.naturalWidth > 0));
      await phone.setViewportSize({ width: 390, height: 844 });
      console.log('Playwright Chromium verified mobile attachment Send with a simulated keyboard, chat and Explore photos, and voice capture.');
    }
    await phone.goto(origin + '/app/peace');
    await phone.getByRole('heading', { name: 'Focus music', exact: true }).waitFor();
    await phone.getByLabel('Focus track', { exact: true }).selectOption({ label: 'Cloud Drift' });
    const music = phone.locator('audio[aria-label="Focus music player"]');
    await music.evaluate(audio => { audio.muted = true; return audio.play(); });
    await phone.waitForFunction(() => {
      const audio = document.querySelector('audio[aria-label="Focus music player"]');
      return !!audio && audio.currentTime > 0 && audio.currentSrc.endsWith('/music/cloud-drift.mp3');
    });
    await phone.route('https://www.youtube-nocookie.com/embed/**', route => route.fulfill({ body: 'Test radio player' }));
    assert.equal(await phone.locator('iframe[title="Lofi Girl live radio on YouTube"]').count(), 0);
    await phone.getByRole('button', { name: 'Show YouTube player' }).click();
    await phone.getByTitle('Lofi Girl live radio on YouTube').waitFor();
    assert.ok(await music.evaluate(audio => audio.paused));
    await phone.getByRole('button', { name: 'Close live player' }).click();
    await phone.getByTitle('Lofi Girl live radio on YouTube').waitFor({ state: 'detached' });
    console.log('Playwright Chromium verified Peace Zone music playback and the optional live player controls.');
    await phone.goto(origin + '/app/studio');
    await phone.getByLabel('Board name', { exact: true }).fill('A shared browser drawing');
    await phone.getByLabel('Invite a friend', { exact: true }).selectOption({ index: 1 });
    await phone.getByRole('button', { name: 'Create board and invite', exact: true }).click();
    const ownerCanvas = phone.getByLabel('Shared drawing canvas', { exact: true });
    await ownerCanvas.waitFor();

    const guest = await browser.newContext({ viewport: { width: 1200, height: 800 } });
    await guest.addInitScript(() => {
      Object.defineProperty(navigator, 'setAppBadge', { value: async count => { window.lastChatBadge = count; } });
    });
    const guestPage = await guest.newPage();
    await signIn(guestPage, 'fixturefriend', fixture.FCM_BROWSER_LEGACY_PASSWORD);
    await guestPage.waitForURL(url => url.pathname.startsWith('/app'));
    await guestPage.goto(origin + '/app/studio');
    await guestPage.getByRole('button', { name: /A shared browser drawing/ }).click();
    const joining = guestPage.waitForResponse(response => response.request().method() === 'POST' &&
      /\/studio\/boards\/[^/]+\/join$/.test(response.url()));
    await guestPage.getByRole('button', { name: 'Join board', exact: true }).click();
    const joined = await joining;
    assert.equal(joined.status(), 204, await joined.text());
    const refreshed = await guest.request.get(joined.url().replace(/\/join$/, ''));
    assert.equal(refreshed.status(), 200, await refreshed.text());
    assert.equal((await refreshed.json()).invited, false);
    await guestPage.getByLabel('Shared drawing canvas', { exact: true }).waitFor({ timeout: 10_000 }).catch(async error => {
      throw new Error('Shared canvas did not open after joining. ' + (await guestPage.getByRole('alert').allTextContents()).join(' '), { cause: error });
    });
    await guestPage.locator('.sidebar-foot').getByText('Connected', { exact: true }).waitFor();
    await ownerCanvas.press('Space');
    await ownerCanvas.press('ArrowRight');
    await ownerCanvas.press('Space');
    await guestPage.waitForFunction(() => {
      const canvas = document.querySelector('canvas[aria-label="Shared drawing canvas"]');
      const ink = canvas?.getContext('2d')?.getImageData(344, 255, 1, 1).data;
      return ink && ink[0] < 90 && ink[1] < 90 && ink[2] < 120;
    });
    console.log('Playwright Chromium verified an invited friend receiving a keyboard-drawn stroke in real time.');
    if (fixture.FCM_BROWSER_TEST_MEDIA === 'true') {
      const unread = await guest.request.get(api.origin + '/api/v1/conversations/unread?conversationId=' + fixture.FCM_BROWSER_LEGACY_CONVERSATION);
      assert.equal(unread.status(), 200, await unread.text());
      const before = await unread.json();
      await guestPage.waitForFunction(total => window.lastChatBadge === total, before.total);
      await phone.getByLabel('Scrapbook title', { exact: true }).fill('Studio design for my friend');
      await phone.locator('.studio-layout').getByRole('button', { name: 'Send to a friend', exact: true }).click();
      const share = phone.getByRole('dialog', { name: 'Send design to a friend' });
      await share.getByRole('img', { name: 'Design to send' }).waitFor();
      const friendPicker = share.getByRole('combobox', { name: 'Friend', exact: true });
      const options = await friendPicker.locator('option').allTextContents();
      const friend = options.find(label => label.includes('@fixturefriend'));
      assert.ok(friend, 'The friend picker must list the invited friend');
      await friendPicker.selectOption({ label: friend });
      await share.getByRole('button', { name: 'Send for 10 coins' }).click();
      await phone.waitForURL(origin + '/app/chats/' + fixture.FCM_BROWSER_LEGACY_CONVERSATION);
      await guestPage.getByText('New chat message', { exact: true }).waitFor();
      await guestPage.waitForFunction(total => window.lastChatBadge === total, before.total + 1);
      await guestPage.getByRole('link', { name: 'Open chat', exact: true }).click();
      await guestPage.getByRole('region', { name: 'Open conversation' })
        .getByText('Studio design for my friend', { exact: true }).waitFor();
      await guestPage.waitForFunction(total => window.lastChatBadge === total, before.total - before.conversationUnread);
      console.log('Playwright Chromium verified private Studio sharing and app badge changes when a friend receives and reads the message.');
    }
    await guest.close();
    if (!requireVerification) await verifyPasswordHelp(browser);
    if (fixture.FCM_BROWSER_TEST_PRESENCE === 'true') await verifyPresence(mobile, phone);
  } finally { await browser.close(); }
} finally { server.close(); }
