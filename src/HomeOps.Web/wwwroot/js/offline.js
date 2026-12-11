// Page hors ligne (sw.js) : rechargée dès que le serveur répond, pour qu'un écran sans personne, kiosque compris, reprenne
// seul l'adresse demandée ; ouverte pour elle-même ou masquée, elle ne demande rien. La sonde est une requête HEAD, que le service
// worker laisse au réseau.
const probe = location.pathname === '/offline.html' ? null : setInterval(() => document.hidden || fetch('/manifest.webmanifest', { method: 'HEAD', cache: 'no-store' })
    .then(response => { if (response.ok) { clearInterval(probe); location.reload(); } }, () => { /* toujours injoignable */ }), 15000);
