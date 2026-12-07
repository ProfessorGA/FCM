import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { extname, resolve, sep } from 'node:path';
import { pathToFileURL } from 'node:url';

assert.equal(process.argv.length, 4, 'Pass the browser output directories from two production builds');
const directories = process.argv.slice(2).map(dir => resolve(dir));
const versions = await Promise.all(directories.map(async dir =>
  JSON.parse(await readFile(resolve(dir, 'fcm-release.json'), 'utf8')).version));
assert.notEqual(versions[0], versions[1]);
const { chromium } = await import(process.env.FCM_PLAYWRIGHT_MODULE
  ? pathToFileURL(resolve(process.env.FCM_PLAYWRIGHT_MODULE)).href : 'playwright');

const mime = {
  '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.json': 'application/json',
  '.webmanifest': 'application/manifest+json', '.png': 'image/png', '.ico': 'image/x-icon',
};
let directory = directories[0];
const server = createServer(async (request, response) => {
  const path = new URL(request.url, 'http://localhost').pathname;
  response.setHeader('Cache-Control', 'no-store');
  if (path.startsWith('/api/')) {
    response.writeHead(401).end();
    return;
  }
  const file = resolve(directory, extname(path) ? '.' + path : 'index.html');
  if (!file.startsWith(directory + sep)) {
    response.writeHead(404).end();
    return;
  }
  try {
    const body = await readFile(file);
    response.setHeader('Content-Type', mime[extname(file)] ?? 'application/octet-stream');
    response.end(body);
  } catch {
    response.writeHead(404).end();
  }
});
await new Promise((done, fail) => server.once('error', fail).listen(4298, '127.0.0.1', done));

async function waitForVersion(page, expected) {
  await page.waitForFunction(version => document.querySelector('meta[name="fcm-build"]')?.content === version, expected);
}

async function checkUpdate(browser, serviceWorkers) {
  directory = directories[0];
  const context = await browser.newContext({ viewport: { width: 320, height: 520 }, isMobile: true, serviceWorkers });
  try {
    const page = await context.newPage();
    await page.goto('http://localhost:4298/login?view=compact');
    await page.getByLabel('Username', { exact: true }).fill('localfixture');
    await waitForVersion(page, versions[0]);
    if (serviceWorkers === 'allow') {
      await page.waitForFunction(() => !!navigator.serviceWorker.controller, null, { timeout: 20000 });
      await page.waitForFunction(async () => (await caches.keys()).some(key =>
        /^ngsw:\/:[^:]+:assets:shell:cache$/.test(key)));
    }

    directory = directories[1];
    await page.evaluate(() => window.dispatchEvent(new Event('focus')));
    const popup = page.getByRole('dialog', { name: 'An FCM update is ready' });
    await popup.getByRole('button', { name: 'Later', exact: true }).click();
    assert.equal(await page.getByLabel('Username', { exact: true }).inputValue(), 'localfixture');
    await page.waitForFunction(() => document.documentElement.scrollWidth <= window.innerWidth);

    if (serviceWorkers === 'allow') {
      await context.setOffline(true);
      await page.getByRole('button', { name: 'Update app', exact: true }).click();
      await popup.getByRole('button', { name: 'Refresh now', exact: true }).click();
      await popup.getByRole('alert').getByText('Connect to the internet and try refreshing again.').waitFor();
      await waitForVersion(page, versions[0]);
      await context.setOffline(false);
      await popup.getByRole('button', { name: 'Refresh now', exact: true }).click();
    } else {
      await page.getByRole('button', { name: 'Update app', exact: true }).click();
      await popup.getByRole('button', { name: 'Refresh now', exact: true }).click();
    }
    await waitForVersion(page, versions[1]);
    await page.getByLabel('Username', { exact: true }).waitFor();
    assert.equal(new URL(page.url()).searchParams.get('view'), 'compact');
    assert.equal(await page.getByRole('button', { name: 'Update app', exact: true }).count(), 0);

    await page.goto('http://localhost:4298/help?view=compact');
    await page.getByRole('button', { name: 'Refresh app', exact: true }).click();
    await page.evaluate(async () => {
      await caches.open('ngsw:/:fixture-version:assets:shell:cache');
      await caches.open('test-other-cache');
      localStorage.setItem('fcm:refresh-fixture', 'retained');
    });
    const networkNavigation = page.waitForRequest(request => request.isNavigationRequest() &&
      new URL(request.url()).searchParams.has('fcm-refresh'));
    await page.getByRole('button', { name: 'Hard refresh', exact: true }).click();
    await networkNavigation;
    await page.getByRole('heading', { name: 'Help with FCM' }).waitFor();
    assert.deepEqual(await page.evaluate(async () => {
      const keys = await caches.keys();
      return {
        oldAssets: keys.includes('ngsw:/:fixture-version:assets:shell:cache'),
        otherCache: keys.includes('test-other-cache'),
        setting: localStorage.getItem('fcm:refresh-fixture'),
      };
    }), { oldAssets: false, otherCache: true, setting: 'retained' });
    assert.equal(new URL(page.url()).search, '?view=compact');
    if (serviceWorkers === 'allow') {
      const scope = await page.evaluate(async () => (await navigator.serviceWorker.getRegistration())?.active?.scriptURL);
      assert.ok(scope?.endsWith('/push-sw.js'));
    }
    console.log('Verified update prompt, later, header refresh and scoped hard refresh with service workers ' + serviceWorkers + '.');
  } finally {
    await context.close();
  }
}

try {
  const browser = await chromium.launch({ executablePath: process.env.FCM_CHROMIUM_PATH || undefined });
  try {
    await checkUpdate(browser, 'allow');
    await checkUpdate(browser, 'block');
  } finally {
    await browser.close();
  }
} finally {
  server.close();
}
