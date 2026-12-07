// Page hors ligne (sw.js) : rechargée dès que le serveur répond, pour qu'un écran sans personne, kiosque compris, reprenne
// seul l'adresse demandée ; ouverte pour elle-même, elle ne se recharge pas. La sonde est une requête HEAD, que le service
// worker laisse au réseau.
const probe = location.pathname === '/offline.html' ? null : setInterval(() => fetch('/manifest.webmanifest', { method: 'HEAD', cache: 'no-store' })
    .then(response => { if (response.ok) { clearInterval(probe); location.reload(); } }, () => { /* toujours injoignable */ }), 15000);
