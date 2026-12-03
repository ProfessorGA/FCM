self.addEventListener('push', event => {
  let payload;
  try { payload = event.data?.json(); } catch { return; }
  if (!payload?.fcmReceipt || !payload.notification) return;
  event.stopImmediatePropagation();
  event.waitUntil((async () => {
    const { title, ...details } = payload.notification;
    await self.registration.showNotification(title, details);
    // This confirms that the browser API accepted the display request.
    // The operating system can still apply quiet mode and other display settings.
    await fetch('/api/v1/notifications/push/confirm', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload.fcmReceipt),
    }).catch(() => undefined);
  })());
});

importScripts('./ngsw-worker.js');
