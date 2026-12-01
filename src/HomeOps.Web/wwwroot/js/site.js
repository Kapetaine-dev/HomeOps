// Afficher ou masquer un champ secret ; le bouton annonce son état par aria-pressed.
document.querySelectorAll('.reveal').forEach(button => {
    button.addEventListener('click', () => {
        const input = document.getElementById(button.getAttribute('aria-controls'));
        const shown = input.type === 'password';
        input.type = shown ? 'text' : 'password';
        button.setAttribute('aria-pressed', String(shown));
    });
});

// Choix de thème local (avant connexion) : appliqué et mémorisé dans ce navigateur, sans envoi au serveur.
document.querySelectorAll('.theme-switch[data-local="true"]').forEach(form => {
    form.addEventListener('click', event => {
        const button = event.target.closest('[data-theme-pick]');
        if (!button) return;
        event.preventDefault();
        document.documentElement.dataset.theme = button.dataset.themePick;
        try { localStorage.setItem('homeops-theme', button.dataset.themePick); } catch { /* sans mémoire */ }
        form.querySelectorAll('[data-theme-pick]').forEach(b => b.setAttribute('aria-pressed', String(b === button)));
    });
    const current = document.documentElement.dataset.theme;
    form.querySelectorAll('[data-theme-pick]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.themePick === current)));
});
