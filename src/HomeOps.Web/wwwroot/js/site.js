// Afficher ou masquer un champ secret ; le bouton annonce son état par aria-pressed.
document.querySelectorAll('.reveal').forEach(button => {
    button.addEventListener('click', () => {
        const input = document.getElementById(button.getAttribute('aria-controls'));
        const shown = input.type === 'password';
        input.type = shown ? 'text' : 'password';
        button.setAttribute('aria-pressed', String(shown));
    });
});

// Couleur de la barre du navigateur et de l'application installée : le fond du thème affiché (REQ-U08).
const root = document.documentElement;
const tint = document.querySelector('meta[name="theme-color"]');
const paint = () => { if (tint) tint.content = getComputedStyle(root).getPropertyValue('--bg').trim(); };
paint();

// PWA (REQ-U04, REQ-U05) : le service worker ne garde que la page hors ligne et ses ressources anonymes (sw.js).
if ('serviceWorker' in navigator) navigator.serviceWorker.register('/sw.js').catch(() => { /* sans mode hors ligne */ });

// Choix de thème local (avant connexion) : appliqué et mémorisé dans ce navigateur, sans envoi au serveur.
if (root.dataset.themeScope === 'local') {
    const picks = document.querySelectorAll('[data-theme-pick]');
    const press = () => picks.forEach(b => b.setAttribute('aria-pressed', String(b.dataset.themePick === root.dataset.theme)));
    picks.forEach(button => button.addEventListener('click', () => {
        root.dataset.theme = button.dataset.themePick;
        try { localStorage.setItem('homeops-theme', button.dataset.themePick); } catch { /* sans mémoire */ }
        press();
        paint();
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
// à 10 minutes et suspendue onglet masqué (REQ-ECO02) ; une commande déjà envoyée continue sans la page.
const tracked = document.querySelector('[data-intervention]');
if (tracked) {
    const started = Date.now();
    const poll = async () => {
        if (document.hidden) {
            document.addEventListener('visibilitychange', poll, { once: true });
            return;
        }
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

// Actualisation automatique de la synthèse (REQ-ACC06, REQ-U03, REQ-ECO02) : un seul appel groupé, rendu par le serveur,
// suspendu en pause ou onglet masqué et relancé aussitôt au retour. La synthèse reçue est fusionnée en place : seuls les
// textes, attributs et blocs changés sont touchés, les autres nœuds gardent leur identité, donc le focus et la sélection ;
// une session expirée ou révoquée recharge la page, qui mène à la connexion ou à l'activation.
const region = document.querySelector('[data-refresh]');
const bar = document.querySelector('.refresh');
if (region && bar) {
    const state = bar.querySelector('.refresh-state');
    const news = bar.querySelector('[data-refresh-news]');
    const every = Number(region.dataset.every) * 1000;
    let paused = false, timer = 0, turn = 0;
    const show = (text, failed = false) => {
        if (state.textContent !== text) state.textContent = text;
        bar.toggleAttribute('data-failed', failed);
    };
    const plan = () => {
        clearTimeout(timer);
        if (!paused && !document.hidden) timer = setTimeout(refresh, every);
    };
    const keyOf = element => element.id ? `#${CSS.escape(element.id)}`
        : element.hasAttribute('href') ? `[href="${CSS.escape(element.getAttribute('href'))}"]` : null;
    const merge = (old, fresh) => {
        const before = [...old.childNodes], after = [...fresh.childNodes];
        if (before.length !== after.length) old.replaceChildren(...after);
        else before.forEach((node, i) => morph(node, after[i]));
    };
    const morph = (old, fresh) => {
        if (old.isEqualNode(fresh)) return;
        if (old.nodeName !== fresh.nodeName) old.replaceWith(fresh);
        else if (old.nodeType !== Node.ELEMENT_NODE) old.nodeValue = fresh.nodeValue;
        else {
            for (const { name } of [...old.attributes]) if (!fresh.hasAttribute(name)) old.removeAttribute(name);
            for (const { name, value } of fresh.attributes) if (old.getAttribute(name) !== value) old.setAttribute(name, value);
            merge(old, fresh);
        }
    };
    const swap = fresh => {
        const key = region.contains(document.activeElement) ? keyOf(document.activeElement) : null;
        merge(region, fresh);
        // Secours : l'élément actif a disparu avec un bloc remplacé, le focus va à son homologue (même id ou même adresse).
        if (key && !region.contains(document.activeElement)) region.querySelector(key)?.focus({ preventScroll: true });
        if (fresh.dataset.announce !== region.dataset.announce) news.textContent = region.dataset.announce = fresh.dataset.announce;
    };
    const refresh = async () => {
        const mine = ++turn;
        try {
            const response = await fetch(region.dataset.refresh,
                { cache: 'no-store', redirect: 'manual', signal: AbortSignal.timeout(every) });
            if (response.type === 'opaqueredirect' || response.status === 401) {
                location.reload();
                return;
            }
            const fresh = response.ok
                && new DOMParser().parseFromString(await response.text(), 'text/html').querySelector('[data-refresh]');
            if (mine !== turn) return; // pause ou onglet masqué entre-temps : rien n'est remplacé
            if (!fresh) throw new Error(`HTTP ${response.status}`);
            swap(fresh);
            show('Actualisation automatique');
        } catch {
            if (mine !== turn) return;
            show(`Actualisation impossible : nouvel essai dans ${every / 1000} s`, true);
        }
        plan();
    };
    bar.querySelector('button').addEventListener('click', () => {
        paused = !paused;
        turn++;
        bar.toggleAttribute('data-paused', paused);
        show(paused ? 'Actualisation en pause' : 'Actualisation automatique');
        if (paused) clearTimeout(timer);
        else refresh();
    });
    document.addEventListener('visibilitychange', () => {
        turn++;
        if (document.hidden) clearTimeout(timer);
        else if (!paused) refresh();
    });
    bar.hidden = false;
    plan();
}
