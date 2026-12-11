// Service worker HomeOps (REQ-U04, REQ-U05) : il ne garde que la page hors ligne et les ressources statiques, anonymes,
// qu'elle affiche. Aucune réponse authentifiée, aucune commande, aucune file d'attente : hors réseau, rien n'est rejoué.
// Le nom du cache porte l'empreinte de offline.html et de js/offline.js (PwaTests) : les modifier change ce script, et le
// nouveau service worker les recopie à son installation.
const cache = 'homeops-5832fd00';
const kept = ['/offline.html', '/js/offline.js', '/css/site.css', '/js/theme.js', '/fonts/geist.woff2', '/icons/icon.svg'];
const offline = response => caches.match('/offline.html').then(page => page ?? response ?? Response.error());

self.addEventListener('install', event => {
    // Copies relues sur le serveur, jamais dans le cache HTTP du navigateur.
    event.waitUntil(caches.open(cache).then(c => c.addAll(kept.map(path => new Request(path, { cache: 'reload' }))))
        .then(() => self.skipWaiting()));
});

self.addEventListener('activate', event => {
    event.waitUntil(caches.keys()
        .then(names => Promise.all(names.filter(name => name !== cache).map(name => caches.delete(name))))
        .then(() => self.clients.claim()));
});

// Navigation : toujours le réseau, sans copie. S'il ne répond pas, ou si le proxy ne joint plus le serveur (502, 504) : page
// demandée, la page hors ligne à sa place ; formulaire envoyé, jamais rejoué, retour par une lecture (303) à la page de HomeOps
// qui le portait, à défaut l'accueil, hors ligne à son tour et rechargée seule au retour du réseau. Sinon l'app installée
// resterait sur la page d'erreur du navigateur, sans bouton pour recharger (ANO-124). Ressource gardée : le réseau d'abord, qui
// rafraîchit la copie ; la copie s'il ne répond pas. Tout le reste : le réseau seul.
self.addEventListener('fetch', event => {
    const request = event.request;
    if (request.mode === 'navigate') {
        const back = request.referrer.startsWith(location.origin + '/') ? request.referrer : '/';
        const failed = request.method === 'GET' ? offline : () => Response.redirect(back, 303);
        event.respondWith(fetch(request).then(response => response.status === 502 || response.status === 504 ? failed(response) : response, () => failed()));
        return;
    }
    if (request.method !== 'GET') return;
    const url = new URL(request.url);
    if (url.origin !== location.origin || !kept.includes(url.pathname)) return;
    event.respondWith(fetch(request).then(response => {
        if (response.status === 200 && !response.redirected) {
            const copy = response.clone();
            event.waitUntil(caches.open(cache).then(c => c.put(url.pathname, copy)));
        }
        return response;
    }).catch(() => caches.match(url.pathname)));
});
