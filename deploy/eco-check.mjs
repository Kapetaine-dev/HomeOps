// Écoconception et premier affichage (REC34, spec §17.1) : Edge ou Chrome sans interface, piloté par son protocole de
// débogage (CDP), sans paquet à installer.
//   REQ-ECO01 : chaque vue principale ouverte à froid (ni cache ni service worker) transfère moins de 500 Kio, copies du service
//               worker comprises, depuis HomeOps seul, sans média, textes compressés ;
//   REQ-ECO02 : synthèse seule rafraîchie, toutes les 15 s ; rien tant que l'onglet est masqué, rafraîchie au retour ;
//               kiosque visible rafraîchi ; suivi d'une intervention suspendu de même ;
//   REQ-PERF03 : première page utile en moins de 3 s sur le profil mobile ci-dessous, pire de 5 ouvertures à froid.
// Usage : HOMEOPS_PASSWORD=… node deploy/eco-check.mjs [https://localhost:8443]   (Node 20 ou plus, lab initialisé)
// Compte Admin, secret du kiosque lu dans deploy/secrets ; BROWSER désigne un autre navigateur.
import { spawn } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const base = process.argv[2] ?? 'https://localhost:8443';
const password = process.env.HOMEOPS_PASSWORD;
const kioskSecret = readFileSync(new URL('./secrets/kiosk_secret', import.meta.url), 'utf8').trim();
// Téléphone en 4G lente, bridage de Lighthouse par CDP : 150 ms et 1,6 Mbit/s nominaux, corrigés en 562,5 ms par requête et
// 1,47 Mbit/s parce que CDP ne ralentit ni TCP ni TLS ; processeur ÷ 4.
const phone = { width: 390, height: 844, deviceScaleFactor: 3, mobile: true };
const slow4g = { offline: false, latency: 562.5, downloadThroughput: 1474.56e3 / 8, uploadThroughput: 675e3 / 8 };
const appearance = 350; // apparition de la page en fondu (site.css), comptée en plus

const executable = [process.env.BROWSER, 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    '/usr/bin/google-chrome', '/usr/bin/microsoft-edge', '/usr/bin/chromium'].find(path => path && existsSync(path));
if (!password || !executable) {
    console.error(password ? 'navigateur introuvable (BROWSER)' : 'HOMEOPS_PASSWORD absent');
    process.exit(2);
}

// Navigateur jetable, piloté par un tube : aucun port ouvert. L'autorité du lab n'est pas approuvée par le poste.
const profile = mkdtempSync(join(tmpdir(), 'homeops-eco-'));
const browser = spawn(executable, ['--headless=new', '--remote-debugging-pipe', '--ignore-certificate-errors', '--no-first-run',
    `--user-data-dir=${profile}`, 'about:blank'], { stdio: ['ignore', 'ignore', 'ignore', 'pipe', 'pipe'] });
const calls = new Map(), listeners = new Map();
let lastId = 0, buffer = '';
browser.stdio[4].setEncoding('utf8').on('data', chunk => {
    const messages = (buffer + chunk).split('\0');
    buffer = messages.pop();
    for (const message of messages.map(m => JSON.parse(m))) {
        const call = calls.get(message.id);
        if (call) {
            calls.delete(message.id);
            if (message.error) call.reject(new Error(`${call.method} : ${message.error.message}`));
            else call.resolve(message.result);
        } else listeners.get(message.sessionId)?.(message.method, message.params);
    }
});
browser.on('exit', code => { for (const call of calls.values()) call.reject(new Error(`navigateur arrêté (${code})`)); });
const send = (method, params = {}, sessionId) => new Promise((resolve, reject) => {
    const id = ++lastId;
    const timer = setTimeout(() => { calls.delete(id); reject(new Error(`${method} : sans réponse`)); }, 30000);
    calls.set(id, { method, resolve: v => { clearTimeout(timer); resolve(v); }, reject: e => { clearTimeout(timer); reject(e); } });
    browser.stdio[3].write(JSON.stringify({ id, method, params, sessionId }) + '\0');
});
const sleep = seconds => new Promise(resolve => setTimeout(resolve, seconds * 1000));
async function until(test, what, seconds = 30) {
    for (const end = Date.now() + seconds * 1000; Date.now() < end; await sleep(0.1)) if (await test()) return;
    throw new Error(`délai dépassé : ${what}`);
}

let failed = 0;
const check = (label, ok) => {
    console.log(`${ok ? 'ok    ' : 'ÉCHEC '} ${label}`);
    if (!ok) failed = 1;
};
const kib = bytes => (bytes / 1024).toFixed(1).replace('.', ',');
const seconds = ms => (ms / 1000).toFixed(2).replace('.', ',');

/** Navigation privée : ni cache ni service worker ; cookies repris d'une session ouverte. */
async function open(cookies = []) {
    const { browserContextId } = await send('Target.createBrowserContext');
    if (cookies.length) await send('Storage.setCookies', { cookies, browserContextId });
    const { targetId } = await send('Target.createTarget', { url: 'about:blank', browserContextId });
    const { sessionId } = await send('Target.attachToTarget', { targetId, flatten: true });
    const page = { browserContextId, targetId, requests: [], worker: false, loaded: false };
    const requests = new Map();
    const listen = session => listeners.set(session, (method, p) => {
        const request = requests.get(p?.requestId);
        if (method === 'Network.requestWillBeSent' && !p.request.url.startsWith('data:')) {
            const entry = { url: new URL(p.request.url), type: p.type, bytes: 0 };
            if (request) entry.bytes = p.redirectResponse?.encodedDataLength ?? 0; // redirection : en-têtes de la première réponse
            requests.set(p.requestId, entry);
            page.requests.push(entry);
        } else if (method === 'Network.responseReceived' && request)
            Object.assign(request, { status: p.response.status, encoding: p.response.headers['content-encoding'] ?? p.response.headers['Content-Encoding'], mime: p.response.mimeType });
        else if (method === 'Network.loadingFinished' && request) request.bytes += p.encodedDataLength;
        else if (method === 'Page.loadEventFired') page.loaded = true;
        else if (method === 'Target.attachedToTarget') {
            // Service worker, arrêté à sa naissance le temps d'écouter ses propres téléchargements.
            page.worker ||= p.targetInfo.type === 'service_worker';
            listen(p.sessionId);
            send('Network.enable', {}, p.sessionId).catch(() => {});
            if (page.network) send('Network.emulateNetworkConditions', page.network, p.sessionId).catch(() => {});
            send('Runtime.runIfWaitingForDebugger', {}, p.sessionId).catch(() => {});
        }
    });
    listen(sessionId);
    page.send = (method, params) => send(method, params, sessionId);
    await page.send('Page.enable');
    await page.send('Network.enable');
    await page.send('Target.setAutoAttach', { autoAttach: true, waitForDebuggerOnStart: true, flatten: true });
    page.eval = async expression => {
        const { result, exceptionDetails } = await page.send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
        if (exceptionDetails) throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text);
        return result.value;
    };
    page.go = async path => {
        page.loaded = false;
        page.requests.length = 0;
        let errorText;
        for (let i = 0; i < 5; i++, await sleep(1)) {
            ({ errorText } = await page.send('Page.navigate', { url: base + path }));
            if (errorText !== 'net::ERR_CERT_VERIFIER_CHANGED') break; // Chrome finit de démarrer : seul cas repris
        }
        if (errorText) throw new Error(`${path} : ${errorText}`);
        await until(() => page.loaded, `chargement de ${path}`);
    };
    // Service worker installé : ses copies ne se mêlent plus aux requêtes comptées.
    page.settled = async () => {
        await page.eval('navigator.serviceWorker.ready.then(() => true)');
        await sleep(0.5);
    };
    page.close = () => send('Target.disposeBrowserContext', { browserContextId });
    return page;
}

/** Ouvre une session par le formulaire de la page ; renvoie ses cookies. */
async function signIn(path, action, values, landing) {
    const page = await open();
    await page.go(path);
    await page.eval(`(() => {
        const form = document.querySelector('form[action="${action}"]');
        for (const [name, value] of Object.entries(${JSON.stringify(values)})) form.elements[name].value = value;
        form.requestSubmit();
    })()`);
    await until(async () => await page.eval('location.pathname').catch(() => '') === landing, `session ${path}`);
    const { cookies } = await send('Storage.getCookies', { browserContextId: page.browserContextId });
    await page.close();
    return cookies;
}

/** Vue ouverte à froid : trafic une fois le service worker installé, et délai de la page utile. */
async function cold(path, cookies, mobile) {
    const page = await open(cookies);
    if (mobile) {
        await page.send('Emulation.setDeviceMetricsOverride', phone);
        await page.send('Emulation.setCPUThrottlingRate', { rate: 4 });
        page.network = slow4g; // service worker compris
        await page.send('Network.emulateNetworkConditions', slow4g);
    }
    await page.go(path);
    const shown = await page.eval(`new Promise(resolve => setTimeout(() => {
        const observer = new PerformanceObserver(() => {});
        observer.observe({ type: 'largest-contentful-paint', buffered: true });
        resolve({ path: location.pathname, title: document.querySelector('h1')?.textContent ?? '', load: performance.getEntriesByType('navigation')[0].loadEventEnd,
            largest: observer.takeRecords().at(-1)?.startTime ?? 0 });
    }, 500))`);
    await page.settled();
    const result = { ...shown, useful: Math.max(shown.load, shown.largest) + appearance, worker: page.worker, requests: [...page.requests] };
    await page.close();
    if (shown.path !== path || !shown.title || !shown.load) throw new Error(`${path} : page inattendue (${shown.path})`);
    return result;
}

async function traffic(path, cookies) {
    const { requests, worker } = await cold(path, cookies, false);
    const total = requests.reduce((sum, r) => sum + r.bytes, 0);
    const texts = requests.filter(r => /html|css|javascript/.test(r.mime ?? ''));
    const part = test => kib(requests.filter(test).reduce((sum, r) => sum + r.bytes, 0));
    console.log(`mesure ${path} : ${kib(total)} Kio, ${requests.length} requêtes (page ${part(r => r.type === 'Document')}, styles ${part(r => r.type === 'Stylesheet')}, scripts ${part(r => r.type === 'Script')}, polices ${part(r => r.type === 'Font')} ; le reste : icônes, décor et copies du service worker)`);
    check(`REQ-ECO01 ${path} : moins de 500 Kio à froid, HomeOps seul, ni média ni erreur, textes compressés`,
        worker && requests.some(r => r.url.pathname === '/offline.html') && total < 500 * 1024
        && requests.every(r => r.url.origin === new URL(base).origin && r.type !== 'Media' && r.status < 400)
        && texts.length > 2 && texts.every(r => r.encoding || r.bytes < 1024));
}

/** Requêtes émises pendant une durée, hors chargement : adresses, sans répétition, et nombre. */
async function during(page, time) {
    page.requests.length = 0;
    await sleep(time);
    return page.requests.map(r => r.url.pathname);
}
/** Page visible avant d'être mesurée : sans quoi rien de ce qui suit n'est éprouvé. */
const visible = async (page, what) => check(`REQ-ECO02 ${what} : onglet visible à l'ouverture`, !await page.eval('document.hidden'));
const only = (paths, path, min, max) => paths.every(p => p === path) && paths.length >= min && paths.length <= max;
/** Masque l'onglet en passant un autre devant dans la même fenêtre, puis le ramène. */
async function hide(page) {
    const { targetId } = await send('Target.createTarget', { url: 'about:blank', browserContextId: page.browserContextId });
    await send('Target.activateTarget', { targetId });
    await until(() => page.eval('document.hidden'), 'onglet masqué', 5);
}
async function show(page) {
    page.requests.length = 0;
    await send('Target.activateTarget', { targetId: page.targetId });
    await until(() => page.eval('!document.hidden'), 'onglet visible', 5);
}

async function polling(admin, kiosk) {
    const page = await open(admin);
    await page.send('Page.addScriptToEvaluateOnNewDocument', { source: `window.seen = [document.visibilityState];
        document.addEventListener('visibilitychange', () => seen.push(Math.round(performance.now()) + ' ms ' + document.visibilityState));` });
    await page.go('/');
    await page.settled();
    await visible(page, "vue d'ensemble");
    let seen = await during(page, 40);
    const bytes = page.requests.map(r => r.bytes);
    if (seen.length < 2) // ANO-172 : de quoi trancher entre le navigateur et HomeOps
        console.log(`info   ${await page.eval(`location.pathname + ', ' + seen.join(' > ') + ', ' + (document.querySelector('.refresh-state')?.textContent ?? 'sans barre')`)}`);
    if (bytes.length) console.log(`mesure synthèse : ${kib(Math.max(...bytes))} Kio par actualisation, ${(Math.max(...bytes) * 240 / 1048576).toFixed(1).replace('.', ',')} Mio par heure d'onglet visible`);
    check(`REQ-ECO02 vue d'ensemble visible : la synthèse seule, 2 ou 3 fois en 40 s (${seen.length})`, only(seen, '/summary', 2, 3));
    await hide(page);
    seen = await during(page, 40);
    check(`REQ-ECO02 vue d'ensemble masquée : aucune requête en 40 s (${seen.length})`, seen.length === 0);
    await show(page);
    await sleep(3);
    seen = page.requests.map(r => r.url.pathname);
    check(`REQ-ECO02 retour à la vue d'ensemble : actualisée aussitôt (${seen.length})`, only(seen, '/summary', 1, 1));
    await page.close();

    // Suivi d'une intervention : page factice, seul le script de HomeOps est vrai ; l'intervention n'existe pas (404).
    const tracked = `/api/interventions/${crypto.randomUUID()}`;
    const fake = await open(admin);
    await fake.go('/offline.html'); // sans site.js, qui ne se charge pas deux fois
    await fake.eval(`document.body.innerHTML = '<span hidden data-intervention="${tracked}" data-label="-"></span>';
        new Promise(resolve => { const s = document.createElement('script'); s.src = '/js/site.js'; s.onload = resolve; document.body.append(s); })`);
    await fake.settled();
    await visible(fake, "suivi d'une intervention");
    seen = await during(fake, 9);
    check(`REQ-ECO02 suivi d'une intervention visible : toutes les 2 s (${seen.length} en 9 s)`, only(seen, tracked, 3, 5));
    await hide(fake);
    await sleep(0.5);
    seen = await during(fake, 9);
    check(`REQ-ECO02 suivi d'une intervention masqué : aucune requête (${seen.length})`, seen.length === 0);
    await show(fake);
    await sleep(1);
    seen = fake.requests.map(r => r.url.pathname);
    check(`REQ-ECO02 suivi d'une intervention repris au retour (${seen.length})`, only(seen, tracked, 1, 1));
    await fake.close();

    const screen = await open(kiosk);
    await screen.go('/kiosk');
    await screen.settled();
    await visible(screen, 'kiosque');
    seen = await during(screen, 40);
    check(`REQ-ECO02 kiosque visible : sa synthèse seule, 2 ou 3 fois en 40 s (${seen.length})`, only(seen, '/kiosk/summary', 2, 3));
    await screen.close();
}

async function firstPage(path, cookies) {
    const runs = [];
    for (let i = 0; i < 5; i++) runs.push(await cold(path, cookies, true));
    const useful = runs.map(r => r.useful).sort((a, b) => a - b);
    console.log(`mesure ${path} sur mobile, 5 ouvertures à froid (s) : utile médiane ${seconds(useful[2])}, pire ${seconds(useful[4])} ; plus grand élément affiché, pire ${seconds(Math.max(...runs.map(r => r.largest)))}`);
    check(`REQ-PERF03 ${path} : page utile en moins de 3 s`, runs.every(r => r.largest > 0) && useful[4] < 3000);
}

try {
    const { product } = await send('Browser.getVersion');
    console.log(`info   ${product}, ${base} ; mobile : 390 × 844, processeur ÷ 4, 1,47 Mbit/s descendant, 0,675 montant, 562,5 ms par requête`);
    const admin = await signIn('/auth/login', '/auth/login', { Login: 'Admin', Password: password }, '/');
    const kiosk = await signIn('/kiosk/activate', '/kiosk/activate', { KioskSecret: kioskSecret }, '/kiosk');
    for (const path of ['/auth/login', '/kiosk/activate']) await traffic(path);
    for (const path of ['/', '/services', '/incidents', '/energy', '/settings', '/profile']) await traffic(path, admin);
    const list = await open(admin);
    await list.go('/services');
    const service = await list.eval(`document.querySelector('a.row-svc')?.getAttribute('href') ?? ''`);
    await list.close();
    if (service) await traffic(service, admin);
    await traffic('/kiosk', kiosk);
    await polling(admin, kiosk);
    await firstPage('/auth/login');
    await firstPage('/', admin);
    await firstPage('/kiosk', kiosk);
} catch (error) {
    console.error(`ÉCHEC  ${error.message}`);
    failed = 1;
} finally {
    await Promise.race([send('Browser.close').catch(() => {}), sleep(5)]);
    await sleep(1);
    browser.kill();
    try { rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 }); } catch { /* dossier temporaire encore tenu */ }
}
process.exit(failed);
