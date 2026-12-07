self.addEventListener('push', event => {
  let payload;
  try { payload = event.data?.json(); } catch { return; }
  if (!payload?.fcmReceipt || !payload.notification) return;
  event.stopImmediatePropagation();
  event.waitUntil((async () => {
    const { title, ...details } = payload.notification;
    await Promise.all([
      self.registration.showNotification(title, details),
      payload.fcmChatBadge ? syncChatBadge() : Promise.resolve(),
    ]);
    // This confirms that the browser API accepted the display request.
    // The operating system can still apply quiet mode and other display settings.
    await fetch('/api/v1/notifications/push/confirm', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload.fcmReceipt),
    }).catch(() => undefined);
  })());
});

async function syncChatBadge() {
  if (typeof self.navigator.setAppBadge !== 'function') return;
  try {
    const response = await fetch('/api/v1/conversations/unread', { credentials: 'same-origin', cache: 'no-store' });
    if (!response.ok) return;
    const { total } = await response.json();
    if (Number.isSafeInteger(total) && total >= 0) await self.navigator.setAppBadge(total);
  } catch { /* The next foreground sync updates the badge. */ }
}

importScripts('./ngsw-worker.js');
