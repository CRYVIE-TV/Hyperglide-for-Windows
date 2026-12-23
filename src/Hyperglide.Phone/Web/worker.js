"use strict";
// Shows what the PC sent while the page is closed, and opens the page when it is tapped.
self.addEventListener("install", () => self.skipWaiting());
self.addEventListener("activate", e => e.waitUntil(self.clients.claim()));
self.addEventListener("push", e => {
  let n = {};
  try { n = e.data.json().notification; } catch { }
  e.waitUntil(self.registration.showNotification(n.title || "Jarvis", { body: n.body || "", icon: "/icon.png" }));
});
self.addEventListener("notificationclick", e => {
  e.notification.close();
  e.waitUntil(self.clients.matchAll({ type: "window" }).then(all => all.length ? all[0].focus() : self.clients.openWindow("/")));
});
