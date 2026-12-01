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
const root = document.documentElement;
if (root.dataset.themeScope === 'local') {
    const picks = document.querySelectorAll('[data-theme-pick]');
    const press = () => picks.forEach(b => b.setAttribute('aria-pressed', String(b.dataset.themePick === root.dataset.theme)));
    picks.forEach(button => button.addEventListener('click', () => {
        root.dataset.theme = button.dataset.themePick;
        try { localStorage.setItem('homeops-theme', button.dataset.themePick); } catch { /* sans mémoire */ }
        press();
    }));
    press();
}

// Champs propres à un type de sonde : masqués pour les autres types (le serveur valide de toute façon).
const typeSelect = document.querySelector('select[name="Type"]');
if (typeSelect) {
    const sync = () => document.querySelectorAll('.field[data-show-for]:not([data-show-for="all"])').forEach(field => {
        field.hidden = !field.dataset.showFor.split(' ').includes(typeSelect.value);
    });
    typeSelect.addEventListener('change', sync);
    sync();
}
