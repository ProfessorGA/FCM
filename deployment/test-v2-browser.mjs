import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { randomBytes } from 'node:crypto';
import { readFile, readdir } from 'node:fs/promises';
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
  '.png': 'image/png', '.webmanifest': 'application/manifest+json', '.svg': 'image/svg+xml' };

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
  await page.getByLabel('Username', { exact: true }).fill(user);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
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
    const password = randomBytes(18).toString('base64url') + '!App';
    const jsonHeaders = { Origin: origin };

    await page.goto(origin + '/register');
    await page.getByLabel('Full name', { exact: true }).fill('Isolated browser member');
    await page.getByLabel('Username', { exact: true }).fill(user);
    await page.getByLabel('Email address', { exact: true }).fill(email);
    await page.getByLabel('Password', { exact: true }).fill(password);
    await page.getByLabel('I acknowledge the privacy', { exact: true }).check();
    await page.getByRole('button', { name: 'Create account' }).click();
    await page.getByRole('dialog').waitFor();
    await signIn(page, user, password);
    await page.getByRole('heading', { name: 'Verify your email', exact: true }).waitFor();
    const restricted = await desktop.request.get(api.origin + '/api/v1/conversations', { headers: jsonHeaders });
    assert.equal(restricted.status(), 403);
    const session = await (await desktop.request.get(api.origin + '/api/v1/auth/session')).json();

    await page.goto(await mailLink(email));
    await page.getByRole('button', { name: 'Verify email', exact: true }).click();
    await page.getByRole('link', { name: 'Continue to sign in', exact: true }).waitFor();
    const staff = await browser.newContext();
    const admin = await staff.request.post(api.origin + '/api/v1/admin/login',
      { headers: jsonHeaders, data: { username: 'fixtureadmin', password: fixture.FCM_BROWSER_ADMIN_PASSWORD, durationMinutes: 15 } });
    assert.equal(admin.status(), 200);
    const approval = await staff.request.patch(api.origin + '/api/v1/admin/users/' + session.id,
      { headers: jsonHeaders, data: { status: 'approved', reason: 'Isolated Playwright browser acceptance' } });
    assert.equal(approval.status(), 200);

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
    const nav = phone.getByRole('navigation', { name: 'Quick navigation' });
    await nav.getByRole('link', { name: 'Explore', exact: true }).click();
    await phone.getByRole('heading', { name: 'Explore', exact: true }).waitFor();
    await nav.getByRole('link', { name: 'Games', exact: true }).click();
    await phone.getByText('Draw and Guess', { exact: true }).waitFor();
    assert.equal(await phone.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    console.log('Playwright Chromium verified V2 signup, restricted chat, email verification, approval, roadmap and mobile navigation.');
    if (fixture.FCM_BROWSER_TEST_MEDIA === 'true') {
      await mobile.grantPermissions(['camera', 'microphone'], { origin });
      await phone.goto(origin + '/app/chats/' + fixture.FCM_BROWSER_LEGACY_CONVERSATION);
      const thread = phone.getByRole('region', { name: 'Open conversation' });
      await phone.getByRole('button', { name: 'Add attachment', exact: true }).click();
      const image = await phone.evaluate(async () => {
        const canvas = document.createElement('canvas');
        canvas.width = canvas.height = 24;
        const context = canvas.getContext('2d');
        context.fillStyle = 'yellow';
        context.fillRect(0, 0, 24, 24);
        const blob = await new Promise(done => canvas.toBlob(done, 'image/png'));
        return [...new Uint8Array(await blob.arrayBuffer())];
      });
      await phone.getByLabel('Choose a photo to attach').setInputFiles({
        name: 'test.png', mimeType: 'image/png', buffer: Buffer.from(image),
      });
      await phone.getByLabel('Caption', { exact: true }).fill('An isolated browser photo');
      await phone.getByRole('button', { name: 'Send for 10 coins' }).click();
      await thread.getByText('An isolated browser photo', { exact: true }).waitFor();
      await phone.getByRole('button', { name: 'Add attachment', exact: true }).click();
      await phone.getByRole('button', { name: 'Record voice', exact: true }).click();
      await phone.getByText('Recording 1 s', { exact: true }).waitFor();
      await phone.getByRole('button', { name: 'Stop recording', exact: true }).click();
      await phone.getByLabel('Caption', { exact: true }).fill('An isolated browser recording');
      await phone.getByRole('button', { name: 'Send for 50 coins' }).click();
      await thread.getByText('An isolated browser recording', { exact: true }).waitFor();
      console.log('Playwright Chromium verified photo preparation and voice recording with a simulated capture device.');
    }
  } finally { await browser.close(); }
} finally { server.close(); }
