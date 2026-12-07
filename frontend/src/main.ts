import { provideHttpClient } from '@angular/common/http';
import { isDevMode } from '@angular/core';
import { bootstrapApplication } from '@angular/platform-browser';
import { provideRouter, withInMemoryScrolling } from '@angular/router';
import { provideServiceWorker } from '@angular/service-worker';
import { App, routes } from './app/app';
import { RUNTIME_CONFIG, RuntimeConfig } from './app/core';

async function start() {
  const currentUrl = new URL(window.location.href);
  if (currentUrl.searchParams.has('fcm-refresh')) {
    currentUrl.searchParams.delete('fcm-refresh');
    currentUrl.searchParams.delete('ngsw-bypass');
    history.replaceState(history.state, '', currentUrl);
  }
  const config: RuntimeConfig = { apiOrigin: '', hubOrigin: '' };
  try {
    const response = await fetch('/runtime-config.json', { signal: AbortSignal.timeout(4000) });
    if (response.ok) Object.assign(config, await response.json());
  } catch {
    // The app shell remains available offline.
  }
  await bootstrapApplication(App, {
    providers: [
      { provide: RUNTIME_CONFIG, useValue: config },
      provideHttpClient(),
      provideRouter(routes, withInMemoryScrolling({ scrollPositionRestoration: 'enabled' })),
      provideServiceWorker('push-sw.js', { enabled: !isDevMode(), registrationStrategy: 'registerWhenStable:3000' }),
    ],
  });
}

void start().catch(console.error);
