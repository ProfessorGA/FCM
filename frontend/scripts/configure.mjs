import { randomUUID } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';

function optionalOrigin(name) {
  const value = process.env[name]?.trim();
  if (!value) return '';

  const url = new URL(value);
  if (url.protocol !== 'https:' || value.replace(/\/$/, '') !== url.origin) {
    throw new Error(name + ' must be a public HTTPS origin without a path.');
  }
  return url.origin;
}

const config = {
  apiOrigin: optionalOrigin('FCM_PUBLIC_API_ORIGIN'),
  hubOrigin: optionalOrigin('FCM_PUBLIC_HUB_ORIGIN'),
};
await writeFile(
  new URL('../public/runtime-config.json', import.meta.url),
  JSON.stringify(config) + '\n',
);

const version = randomUUID();
const directory = new URL('../.angular/fcm-release/', import.meta.url);
const html = await readFile(new URL('../src/index.html', import.meta.url), 'utf8');
await mkdir(directory, { recursive: true });
await Promise.all([
  writeFile(new URL('index.html', directory), html.replace('</head>', '  <meta name="fcm-build" content="' + version + '">\n</head>')),
  writeFile(new URL('../public/fcm-release.json', import.meta.url), JSON.stringify({ version }) + '\n'),
]);
