// Service worker: permite abrir la pantalla "Pedido sin conexión" sin Internet.
// Solo guarda esa pantalla y los archivos estáticos del sitio; no guarda datos del sistema.
const CACHE = 'mega-v6';
const PAGINA = '/SinConexion';
const ESTATICOS = [
    '/lib/bootstrap/dist/css/bootstrap.min.css',
    '/lib/bootstrap/dist/js/bootstrap.bundle.min.js',
    '/lib/jquery/dist/jquery.min.js',
    '/css/site.css',
    '/css/animaciones.css',
    '/js/site.js'
];

self.addEventListener('install', function (event) {
    event.waitUntil((async function () {
        const cache = await caches.open(CACHE);
        for (const url of [PAGINA].concat(ESTATICOS)) {
            try {
                const r = await fetch(url, { credentials: 'same-origin', cache: 'reload' });
                // no se guarda la pantalla de inicio de sesión si la sesión venció (redirección)
                if (r.ok && !r.redirected) await cache.put(url, r);
            } catch (e) { }
        }
        await self.skipWaiting();
    })());
});

self.addEventListener('activate', function (event) {
    event.waitUntil((async function () {
        for (const k of await caches.keys()) {
            if (k.startsWith('mega-') && k !== CACHE) await caches.delete(k);
        }
        await self.clients.claim();
    })());
});

self.addEventListener('fetch', function (event) {
    const req = event.request;
    if (req.method !== 'GET') return;

    const url = new URL(req.url);
    if (url.origin !== self.location.origin) return;

    // La pantalla sin conexión: primero la red; si no hay red, la copia guardada
    if (req.mode === 'navigate') {
        if (url.pathname.toLowerCase() === PAGINA.toLowerCase()) {
            event.respondWith(
                fetch(req).then(function (r) {
                    if (r.ok && !r.redirected) {
                        const copia = r.clone();
                        caches.open(CACHE).then(function (c) { c.put(PAGINA, copia); });
                    }
                    return r;
                }).catch(function () {
                    return caches.match(PAGINA);
                })
            );
        }
        return;
    }

    if (/^\/(lib|css|js)\//.test(url.pathname)) {
        event.respondWith(responderEstatico(req, url));
    }
});

async function responderEstatico(req, url) {
    const cache = await caches.open(CACHE);
    // Respeta la versión de la URL emitida por asp-append-version.
    const guardado = await cache.match(req);
    if (guardado) return guardado;

    let respuesta;
    try {
        respuesta = await fetch(req);
    } catch (error) {
        // La copia sin versión conserva los estilos precargados al abrir sin red.
        const respaldo = url.search ? await cache.match(url.pathname) : null;
        if (respaldo) return respaldo;
        throw error;
    }

    if (respuesta.ok && !respuesta.redirected) {
        try {
            await cache.put(req, respuesta.clone());
        } catch {}
    }
    return respuesta;
}
