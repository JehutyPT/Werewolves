// The SDK generates this inventory from the actual publish, including optional local audio.
importScripts("./service-worker-assets.js");

const prefix = "werewolves-assets-";
const cacheName = prefix + self.assetsManifest.version;
const index = new URL("index.html", self.registration.scope).href;
const assets = new Map(self.assetsManifest.assets
    .filter(asset => !["service-worker.js", "service-worker-assets.js"].includes(asset.url))
    .map(asset => [new URL(asset.url, self.registration.scope).href, asset.hash]));

self.addEventListener("install", event => event.waitUntil(install()));
self.addEventListener("activate", event => event.waitUntil(activate()));
self.addEventListener("message", event => {
    if (event.data === "activate") event.waitUntil(approveUpdate(event.source));
});
self.addEventListener("fetch", event => {
    const request = event.request;
    if (request.method !== "GET") return;
    const url = new URL(request.url);
    if (url.origin !== self.location.origin) return;
    const key = request.mode === "navigate" && url.pathname === "/" ? index : url.href;
    if (assets.has(key)) {
        event.respondWith(fromBuild(key));
    } else if (url.pathname.startsWith("/Audio/")) {
        // A silent or partially recorded build must not fetch clips from a newer release.
        event.respondWith(new Response(null, { status: 204 }));
    }
});

async function install() {
    const cache = await caches.open(cacheName);
    // addAll is atomic. A partial upload or failed integrity check cannot replace a working build.
    const requests = Array.from(assets, ([url, integrity]) =>
        new Request(url, { integrity, cache: "no-cache" }));
    await cache.addAll(requests);
}

async function approveUpdate(source) {
    const windows = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
    if (windows.some(client => client.id !== source.id)) {
        source.postMessage("other-windows");
        return;
    }
    await self.skipWaiting();
}

async function activate() {
    for (const name of await caches.keys()) {
        if (name.startsWith(prefix) && name !== cacheName) await caches.delete(name);
    }
    await self.clients.claim();
}

async function fromBuild(url) {
    const cache = await caches.open(cacheName);
    const response = await cache.match(url);
    if (response) return response;
    // Even after eviction, never mix an old tab's assets with the next release.
    return fetch(url, { integrity: assets.get(url), cache: "no-cache" });
}
