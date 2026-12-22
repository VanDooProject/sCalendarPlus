// Web push part of the service worker (`workbox.importScripts` in vite.config.ts). The payload is
// PushContent of the backend: { title, body, url }, in the user's language.
self.addEventListener('push', (event) => {
  const { title, body, url } = event.data.json()
  event.waitUntil(
    self.registration.showNotification(title, { body, icon: '/icon-192.png', data: { url } }),
  )
})

// A new window rather than navigating an open one, which could hold a half-filled form.
self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  event.waitUntil(self.clients.openWindow(event.notification.data.url ?? '/'))
})
