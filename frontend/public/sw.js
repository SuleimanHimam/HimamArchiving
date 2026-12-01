/**
 * Service worker for the installed app.
 *
 * Deliberately narrow. An archiving system is a system of record: serving a stale document list
 * or a cached API response would show someone a register that no longer matches reality, which is
 * worse than showing nothing. So:
 *
 *   • /api/** is never touched — every request goes to the network, always.
 *   • Built assets (hashed filenames under /assets/) are cache-first: their name changes when the
 *     content does, so a cache hit can never be stale.
 *   • Navigations go to the network. When the server cannot be reached the window shows a plain
 *     "server unreachable" page that retries on its own — never a cached copy of the app.
 *
 * v1 kept index.html from the day the worker was installed and served it whenever the server was
 * down. After later deploys that copy was an older build, so a restart on the server swapped the
 * whole UI for an old Home page (QA, 2026-11-30). Bumping VERSION also deletes that cache.
 */

const VERSION = 'diwan-v2'
const ASSETS = `${VERSION}-assets`

const OFFLINE_HTML = `<!doctype html>
<html lang="ar" dir="rtl"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>الخادم غير متاح</title>
<style>
  body{margin:0;min-height:100vh;display:grid;place-items:center;font-family:system-ui,sans-serif;
    background:#f6f5f2;color:#1f2933}
  @media (prefers-color-scheme:dark){body{background:#15181c;color:#e6e6e6}}
  main{max-width:28rem;padding:1.5rem;text-align:center;line-height:1.7}
  button{font:inherit;padding:.45rem 1.2rem;border-radius:8px;border:1px solid currentColor;
    background:transparent;color:inherit;cursor:pointer}
</style></head>
<body><main>
  <h1 style="font-size:1.2rem">تعذّر الوصول إلى الخادم</h1>
  <p>الخادم لا يستجيب الآن. ستُعاد المحاولة تلقائيًا كل 10 ثوانٍ.</p>
  <p lang="en" dir="ltr" style="opacity:.7">The server is not responding. Retrying every 10 seconds.</p>
  <button onclick="location.reload()">إعادة المحاولة</button>
</main>
<script>setInterval(function(){fetch('/health',{cache:'no-store'}).then(function(r){if(r.ok)location.reload()}).catch(function(){})},10000)</script>
</body></html>`

self.addEventListener('install', () => self.skipWaiting())

self.addEventListener('activate', (event) => {
  // Drop caches from older versions so a deploy cannot be half-served from the previous one.
  event.waitUntil(
    caches.keys()
      .then((keys) => Promise.all(
        keys.filter((k) => !k.startsWith(VERSION)).map((k) => caches.delete(k)),
      ))
      .then(() => self.clients.claim()),
  )
})

self.addEventListener('fetch', (event) => {
  const { request } = event
  if (request.method !== 'GET') return

  const url = new URL(request.url)
  if (url.origin !== self.location.origin) return          // API host, fonts, anything external
  if (url.pathname.startsWith('/api/')) return             // never cache records

  if (request.mode === 'navigate') {
    event.respondWith(
      fetch(request).catch(() => new Response(OFFLINE_HTML, {
        status: 503,
        headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' },
      })),
    )
    return
  }

  if (url.pathname.startsWith('/assets/')) {
    event.respondWith(
      caches.match(request).then((hit) => hit ?? fetch(request).then((res) => {
        // Only complete, same-origin responses are worth keeping.
        if (res.ok && res.type === 'basic') {
          const copy = res.clone()
          caches.open(ASSETS).then((c) => c.put(request, copy))
        }
        return res
      })),
    )
  }
})
