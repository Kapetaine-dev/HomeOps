// Avant connexion, thème choisi localement dans ce navigateur (spec §12.5) : appliqué avant l'affichage,
// sans jamais écrire de réglage serveur. Connecté, c'est le thème de l'instance qui s'applique.
(() => {
    const root = document.documentElement;
    if (root.dataset.themeScope !== 'local') return;
    try {
        const theme = localStorage.getItem('homeops-theme');
        if (['light', 'dark', 'red'].includes(theme)) root.dataset.theme = theme;
    } catch { /* stockage indisponible : thème de l'instance */ }
})();
