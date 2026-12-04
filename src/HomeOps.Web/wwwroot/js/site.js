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

// Champs propres à un type de sonde : masqués et désactivés pour les autres types, sinon le navigateur bloquerait l'envoi
// sur un champ invisible, sans message (REQ-ACC03). Le serveur ignore de toute façon ces champs.
const typeSelect = document.querySelector('select[name="Type"]');
if (typeSelect) {
    const sync = () => document.querySelectorAll('.field[data-show-for]:not([data-show-for="all"])').forEach(field => {
        field.hidden = !field.dataset.showFor.split(' ').includes(typeSelect.value);
        field.querySelectorAll('input, select, textarea').forEach(input => input.disabled = field.hidden);
    });
    typeSelect.addEventListener('change', sync);
    sync();
}

// Suivi d'une intervention Docker en file ou en cours (spec §10.4) : la fiche se recharge dès que son libellé change. Bornée
// à 10 minutes ; une commande déjà envoyée continue sans la page.
const tracked = document.querySelector('[data-intervention]');
if (tracked) {
    const started = Date.now();
    const poll = async () => {
        try {
            const response = await fetch(tracked.dataset.intervention, { headers: { Accept: 'application/json' }, cache: 'no-store' });
            if (response.ok && (await response.json()).label !== tracked.dataset.label) {
                location.replace(location.pathname);
                return;
            }
        } catch { /* nouvel essai au prochain tour */ }
        if (Date.now() - started < 600_000)
            setTimeout(poll, 2000);
    };
    setTimeout(poll, 2000);
}
