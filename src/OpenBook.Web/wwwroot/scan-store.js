// What a phone keeps to go on scanning without a connection (L25 I6): the products' names and codes, and the scans not sent
// yet, sealed in IndexedDB by the same rules as the capture page (capture.js). Shared by scan-offline.js and scan.js.
// Scans are sent to /api/inventory/scan/entries, in order; each has its own id, so one sent twice counts once.
(() => {
    'use strict';
    if (window.openBookScanStore) return;

    const DB = 'openbook-scan';
    const READY = 'openbook-scan-ready';    // in localStorage: this browser keeps the lists, so other pages freshen them
    const AT_A_TIME = 200;                  // the server's limit
    const FRESH = 10 * 60 * 1000;
    const READER = ['/zxing/zxing-reader.js', '/zxing/zxing_reader.wasm'];

    // ---- Storage: an AES-GCM key that can't be read out of the browser ----

    function open() {
        return new Promise((resolve, reject) => {
            const request = indexedDB.open(DB, 1);
            request.onupgradeneeded = () => {
                request.result.createObjectStore('meta');
                request.result.createObjectStore('scans', { keyPath: 'id' });
            };
            request.onsuccess = () => resolve(request.result);
            request.onerror = () => reject(request.error);
        });
    }

    async function tx(store, mode, work) {
        const db = await open();
        return new Promise((resolve, reject) => {
            const t = db.transaction(store, mode);
            let result;
            Promise.resolve(work(t.objectStore(store), r => { result = r; })).catch(reject);
            t.oncomplete = () => { db.close(); resolve(result); };
            t.onerror = () => { db.close(); reject(t.error); };
            // A full phone gives up without an error.
            t.onabort = () => { db.close(); reject(t.error || new Error('not kept')); };
        });
    }

    const req = r => new Promise((resolve, reject) => { r.onsuccess = () => resolve(r.result); r.onerror = () => reject(r.error); });
    const getMeta = key => tx('meta', 'readonly', async (s, done) => done(await req(s.get(key))));
    const setMeta = (key, value) => tx('meta', 'readwrite', s => s.put(value, key));

    async function key() {
        const kept = await getMeta('key');
        if (kept) return kept;
        const made = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
        // Two made at once: the first one stored is everyone's.
        return tx('meta', 'readwrite', async (s, done) => {
            const first = await req(s.get('key'));
            if (!first) s.put(made, 'key');
            done(first || made);
        });
    }

    async function seal(value) {
        const iv = crypto.getRandomValues(new Uint8Array(12));
        return { iv, data: await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, await key(), new TextEncoder().encode(JSON.stringify(value))) };
    }

    async function unseal(box) {
        return JSON.parse(new TextDecoder().decode(await crypto.subtle.decrypt({ name: 'AES-GCM', iv: box.iv }, await key(), box.data)));
    }

    // A scan: { id, order, user, status, scan: { sessionId, code, at, itemId, unit, lot, withoutLot }, message, choices }.
    // Waiting, or what the server needs to know first: Lot, Choose, Refused.
    let last = 0;

    // user: who's scanning, when the page knows; else whoever the lists were kept for.
    async function add(scan, id, user) {
        last = Math.max(Date.now(), last + 1);
        const row = { id: id || crypto.randomUUID(), order: last, user: user || await getMeta('me') || null, status: 'Waiting', scan: { at: new Date().toISOString(), ...scan } };
        await put(row);
        return row;
    }

    async function put({ scan, ...rest }) {
        // Sealed first: a transaction closes if it waits on anything else.
        const box = await seal(scan);
        await tx('scans', 'readwrite', s => s.put({ ...rest, box }));
    }

    async function all() {
        const rows = await tx('scans', 'readonly', async (s, done) => done(await req(s.getAll())));
        return (await Promise.all(rows.map(async ({ box, ...r }) => ({ ...r, scan: await unseal(box) })))).sort((a, b) => a.order - b.order);
    }

    const remove = id => tx('scans', 'readwrite', s => s.delete(id));

    async function wipe() {
        localStorage.removeItem(READY);
        await tx('scans', 'readwrite', s => s.clear());
        await tx('meta', 'readwrite', s => s.clear());
        await new Promise(resolve => { const r = indexedDB.deleteDatabase(DB); r.onsuccess = r.onerror = r.onblocked = () => resolve(); });
    }

    async function lists() {
        const box = await getMeta('lists');
        return box ? unseal(box) : null;
    }

    // ---- The server ----

    const failed = (why, more) => Object.assign(new Error(why), more);

    async function ask(url, body) {
        const response = await fetch(url, body === undefined ? { credentials: 'same-origin' }
            : { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
        if (response.ok) return response.json();
        if (response.status === 401) throw failed('signed out', { signedOut: true });
        if (response.status === 410) throw failed('removed', { removed: true });
        const answer = await response.json().catch(() => ({}));
        if (response.status === 409 && answer.code === 'capture.device_other_user') throw failed('someone else', { someoneElse: true });
        throw failed(answer.message || answer.title || `error ${response.status}`);
    }

    async function device() {
        let id = await getMeta('deviceId');
        if (!id) {
            const platform = navigator.userAgentData?.platform || navigator.platform || 'browser';
            id = (await ask('/api/inventory/scan/devices', { name: `Scanning on ${platform}` })).id;
            await setMeta('deviceId', id);
        }
        return id;
    }

    async function revoked() {
        const id = await getMeta('deviceId');
        if (!id) return false;
        try { return (await (await fetch('/capture/device-status/' + encodeURIComponent(id))).json()).revoked === true; }
        catch { return false; }
    }

    async function freshen(id) {
        const got = await ask('/api/inventory/scan/lists?device=' + encodeURIComponent(id));
        await setMeta('lists', await seal(got));
        await setMeta('me', got.me);
        await setMeta('device:' + got.me, id);
        await setMeta('listsAt', Date.now());
        localStorage.setItem(READY, 'yes');
        // Through the service worker, which keeps them: the camera then works without a connection too.
        if (navigator.serviceWorker?.controller) READER.forEach(file => fetch(file).catch(() => { }));
        return got;
    }

    // Sends what's waiting and freshens the lists. Answers with { sent: the scans that went, problems: how many didn't, others: how many
    // are someone else's }, or { wiped } when this phone's access was removed. user: who's signed in, when the page knows.
    async function send(always, user) {
        const rows = await all();
        if (!always && (!user || user === await getMeta('me')) && !rows.some(r => r.status === 'Waiting') && Date.now() - (await getMeta('listsAt') || 0) < FRESH) return { sent: [], problems: 0, others: 0 };
        try {
            let id = await device();
            let got;
            try {
                got = await freshen(id);
            } catch (e) {
                if (!e.someoneElse) throw e;
                // Someone else signed in on this phone: their own registration of it, or a new one the first time.
                const who = await ask('/api/me').catch(() => ({}));
                await setMeta('deviceId', who.username && await getMeta('device:' + who.username) || null);
                id = await device();
                got = await freshen(id);
            }
            // Each person's scans go in under their own name; another's wait until they sign in here.
            const mine = rows.filter(r => r.status === 'Waiting' && (!r.user || r.user === got.me));
            const sent = [];
            let problems = 0;
            for (let at = 0; at < mine.length; at += AT_A_TIME) {
                const part = mine.slice(at, at + AT_A_TIME);
                const answers = await ask('/api/inventory/scan/entries', { deviceId: id, now: new Date().toISOString(), scans: part.map(r => ({ id: r.id, ...r.scan })) });
                for (const answer of answers) {
                    const row = part.find(r => r.id === answer.id);
                    if (!row) continue;
                    if (answer.status === 'Added') { sent.push(row); await remove(row.id); }
                    else { problems++; await put({ ...row, status: answer.status, message: answer.message, choices: answer.choices }); }
                }
            }
            return { sent, problems, others: rows.filter(r => r.status === 'Waiting').length - mine.length };
        } catch (e) {
            if (e.removed || e.signedOut && await revoked()) { await wipe(); return { wiped: true }; }
            throw e;
        }
    }

    // One tab at a time. The server would count a scan once anyway; this saves the work.
    const sync = (always, user) => navigator.locks
        ? navigator.locks.request('openbook-scan-sync', { ifAvailable: true }, lock => lock ? send(always, user) : { busy: true })
        : send(always, user);

    window.openBookScanStore = { add, put, all, remove, lists, sync };
})();
