// The page for scanning without a connection (L25 I6). scan.js runs the camera and the code box and hands each code to
// openBookScanTake; this names it from the lists scan-store.js keeps, asks for a lot or serial number when the product goes by
// one, and keeps the scan until it's sent. The server decides what each scan counts for, by the same rules as online.
(() => {
    'use strict';
    const store = window.openBookScanStore;
    const $ = id => document.getElementById(id);
    const PURPOSES = { Receive: 'Receiving', Count: 'Counting', Move: 'Moving', TakeOut: 'Damaged or used', Pick: 'Picking' };
    const SHOWN = 100;

    let lists = null;
    let codes = new Map();      // code as compared -> [{ product, code, unit }]
    let rows = [];              // kept here, in order
    const sent = new Map();     // session -> product -> how many went from here since the page was opened

    // ---- Codes, compared as the server does (Barcodes.Key, Gs1) ----

    function checks(digits) {
        let sum = 0;
        for (let i = 0; i < digits.length; i++) sum += Number(digits[digits.length - 1 - i]) * (i % 2 ? 3 : 1);
        return sum % 10 === 0;
    }

    const retail = code => /^\d{12,14}$/.test(code) && checks(code);
    const compared = code => retail(code) ? code.padStart(14, '0') : code.toUpperCase();

    // What's needed here of a GS1 label: the product, and whether it says a lot (10) or serial number (21).
    function label(text) {
        let code = text.replace(/^\](C1|e0|d2|Q3)/, '');
        const said = code !== text;
        code = code.replace(/\u241d/g, '\u001d');
        const fields = {};
        if (code.startsWith('(')) {
            for (const [, name, value] of code.matchAll(/\((\d{2,4})\)((?:(?!\(\d{2,4}\)).)*)/g)) fields[name] = value;
        } else if (said || code.includes('\u001d') || /^0[12]\d{14}./.test(code) && retail(code.slice(2, 16))) {
            const fixed = { '00': 18, '01': 14, '02': 14, '03': 14, 11: 6, 12: 6, 13: 6, 15: 6, 16: 6, 17: 6, 20: 2, 41: 14, 31: 8, 32: 8, 33: 8, 34: 8, 35: 8, 36: 8 };
            for (let at = 0; at < code.length;) {
                if (code[at] === '\u001d') { at++; continue; }
                const name = code.slice(at, at + 2);
                at += 2;
                const stop = code.indexOf('\u001d', at);
                const end = fixed[name] ? at + fixed[name] : stop < 0 ? code.length : stop;
                fields[name] = code.slice(at, end);
                at = end;
            }
        } else return null;
        const product = fields['01'] || fields['02'];
        return product || fields['10'] || fields['21'] ? { product: product && retail(product) ? product : null, lot: fields['10'], serial: fields['21'] } : null;
    }

    function find(code) {
        const found = codes.get(compared(code)) || [];
        const exact = found.find(f => f.code.toUpperCase() === code.toUpperCase());
        return exact ? [exact] : found;
    }

    function index() {
        codes = new Map();
        for (const product of lists?.products || []) {
            for (const one of product.codes) {
                const name = compared(one.code);
                const there = codes.get(name) || [];
                if (!there.some(t => t.product === product)) codes.set(name, [...there, { product, code: one.code, unit: one.unit, factor: one.factor }]);
            }
        }
    }

    // ---- Taking a scan ----

    let asked = null;           // { code, itemId, unit, product } waiting for its number

    async function take(raw) {
        const code = raw.trim();
        const sessionId = $('session').value;
        const said = label(code);
        if (said && !said.product) {
            const number = asked && (asked.product.tracking === 'Serial' ? said.serial : said.lot);
            if (number) return keep(asked, { lot: number });
            return say('That code holds a lot or serial number, not a product. Scan the product\'s barcode first.', false);
        }
        clearAsk();
        const place = lists?.places.find(p => p.code.toUpperCase() === code.toUpperCase());
        if (place) return sessionId ? keep({ code, name: place.name }, {}) : say(place.name, true);
        let found = find(code);
        if (!found.length && said) found = find(said.product);
        if (found.length > 1) return choose(code, found, said);
        if (!found.length) {
            if (!sessionId) return say(`No product kept here has the barcode ${code}.`, false);
            await keep({ code }, {}, false);
            return say(`No product kept here has the barcode ${code}. It's on the list, and is looked up when it's sent.`, false);
        }
        return known(code, found[0], said, false);
    }

    function known(code, match, said, chosen) {
        const one = { code, product: match.product, unit: match.unit, itemId: chosen ? match.product.id : undefined };
        if (!$('session').value) return say(match.product.name + (match.unit ? ` (${match.unit})` : ''), true);
        const tracking = match.product.tracking;
        if (tracking !== 'None' && !(tracking === 'Serial' ? said?.serial : said?.lot)) return askNumber(one);
        return keep(one, {});
    }

    async function keep(one, more, tell = true) {
        const session = $('session').value;
        // A scanner types the next product into the barcode's box again.
        if ($('ask').contains(document.activeElement) && cameraOff()) { $('scan-code').focus(); $('scan-code').select(); }
        clearAsk();
        const scan = { sessionId: session, code: one.code, itemId: one.itemId, unit: one.itemId ? one.unit || undefined : undefined, ...more };
        // Names are kept with the scan: the lists may have changed by the time it's shown again.
        const name = one.name || one.product && one.product.name + (one.unit ? ` (${one.unit})` : '');
        await store.add({ ...scan, name });
        await draw();
        if (tell) say(name, true, one.product && `${counted(session, name)} scanned here${more.lot ? ` · ${more.lot}` : ''}`);
        sync();
    }

    const counted = (session, name) => rows.filter(r => r.scan.sessionId === session && r.scan.name === name).length + (sent.get(session)?.get(name) || 0);

    function say(text, good, more) {
        const box = $('answer');
        box.replaceChildren(element('p', 'scan-name', text));
        if (more) box.append(element('p', 'muted', more));
        window.openBookScan?.signal(good);
    }

    function element(name, className, text) {
        const e = document.createElement(name);
        if (className) e.className = className;
        if (text != null) e.textContent = text;
        return e;
    }

    function button(text, press, className = 'secondary') {
        const b = element('button', className, text);
        b.type = 'button';
        b.addEventListener('click', press);
        return b;
    }

    const cameraOff = () => document.querySelector('[data-scan-view]').hidden;

    function clearAsk() { asked = null; $('ask').replaceChildren(); }

    function choose(code, found, said) {
        say('More than one product has that barcode, written differently.', false);
        const actions = element('div', 'actions');
        found.forEach(match => actions.append(button(match.product.name + (match.unit ? ` (${match.unit})` : ''), () => { clearAsk(); known(code, match, said, true); })));
        actions.append(button('None of these', () => { clearAsk(); say('Not counted.', false); }));
        const card = element('div', 'card');
        card.append(element('h2', '', 'Which one is it?'), actions);
        $('ask').replaceChildren(card);
    }

    // A form asking for one number; used for a scan just made and for one the server sent back.
    function numberForm(serial, id, done) {
        const form = element('form');
        const field = element('div', 'field');
        const name = element('label', '', serial ? 'Serial number' : 'Lot number');
        const box = element('div', 'scan-box');
        const input = element('input');
        name.htmlFor = input.id = id;
        input.required = true;
        input.maxLength = 200;
        input.autocomplete = 'off';
        input.setAttribute('autocapitalize', 'characters');
        const add = element('button', '', 'Add');
        add.type = 'submit';
        box.append(input, add);
        field.append(name, box);
        form.append(field);
        form.addEventListener('submit', e => { e.preventDefault(); if (input.value.trim()) done(input.value.trim()); });
        return form;
    }

    function askNumber(one) {
        const serial = one.product.tracking === 'Serial';
        say(one.product.name, false, serial ? 'Goes by serial number: scan or type the one on it.' : 'Goes by lot: scan or type the lot number on it.');
        asked = one;
        const card = element('div', 'card');
        const form = numberForm(serial, 'scan-lot', lot => {
            // The next product's own label or barcode, scanned here instead: it isn't this one's number.
            const said = label(lot);
            const product = said?.product || (retail(lot) ? lot : null);
            if (product && (said ? !find(product).some(f => f.product === one.product) : find(product).length)) {
                say(`That's another product's barcode, not a ${serial ? 'serial' : 'lot'} number. Scan the number on ${one.product.name}.`, false);
                input.focus();
                input.select();
                return;
            }
            keep(one, { lot });
        });
        const input = form.querySelector('input');
        input.setAttribute('data-scan-lot', '');
        card.append(form);
        if (purpose() === 'Receive') card.append(button('Add it without a number', () => keep(one, { withoutLot: true })));
        $('ask').replaceChildren(card);
        if (cameraOff()) input.focus();
    }

    // ---- Sending ----

    let telling = 0;

    async function sync(always = false, ask = always) {
        if (!navigator.onLine) return draw();
        try {
            const answer = await store.sync(ask);
            if (answer.wiped) {
                [lists, rows] = [null, []];
                index();
                message('This device\'s access was removed in OpenBook, so what it held has been cleared. Sign in again to keep scanning.', true);
            } else if (!answer.busy) {
                lists = await store.lists();
                index();
                for (const row of answer.sent) {
                    const names = sent.get(row.scan.sessionId) || sent.set(row.scan.sessionId, new Map()).get(row.scan.sessionId);
                    names.set(row.scan.name, (names.get(row.scan.name) || 0) + 1);
                }
                if (answer.others) message(`${answer.others === 1 ? 'One scan was' : `${answer.others} scans were`} made by someone else on this device, and wait until they sign in here.`, true);
                else if (answer.problems) message(answer.problems === 1 ? 'One scan needs you, below.' : `${answer.problems} scans need you, below.`, true);
                else if (answer.sent.length) message(answer.sent.length === 1 ? 'Sent.' : `Sent ${answer.sent.length} scans.`);
                else if (always || !$('message').hidden) message(always ? 'Everything is sent.' : null);
            }
        } catch (e) {
            if (e.signedOut) message('Sign in to send your scans. They\'re safe on this device meanwhile.', true, '/login?returnUrl=%2Fscan-offline.html');
            else if (always) message('OpenBook can\'t be reached. Your scans are safe here and are sent when it can.', true);
        }
        await draw();
    }

    function message(text, problem, link) {
        const box = $('message');
        clearTimeout(telling);
        box.hidden = !text;
        box.className = 'alert ' + (problem ? 'error' : 'notice');
        box.textContent = text ? text + ' ' : '';
        if (link) {
            const a = element('a', '', 'Sign in');
            a.href = link;
            box.append(a);
        } else if (text && !problem) telling = setTimeout(() => { box.hidden = true; }, 5000);
    }

    // ---- The page ----

    const purpose = () => lists?.sessions.find(s => s.id === $('session').value)?.purpose;

    // The list asked for: in the address of a scanning page opened without a connection, or in the link that led here.
    let wanted = new URLSearchParams(location.search).get('session') || /[0-9a-f]{8}-[0-9a-f-]{27}/i.exec(location.pathname)?.[0];

    function fillSessions() {
        const select = $('session');
        const chosen = select.value || wanted || '';
        const options = (lists?.sessions || []).map(s => new Option([PURPOSES[s.purpose], s.about].filter(Boolean).join(': '), s.id));
        // One started since the lists were kept, or finished meanwhile: scans for it still wait, and the server says.
        if (chosen && !options.some(o => o.value === chosen)) options.unshift(new Option('The list you were on', chosen));
        select.replaceChildren(new Option(options.length ? 'None: only look products up' : 'None: start one in OpenBook first', ''), ...options);
        select.value = chosen;
        wanted = null;      // only to begin with: "None" chosen by hand stays
    }

    async function draw() {
        rows = await store.all().catch(() => []);
        fillSessions();
        const waiting = rows.filter(r => r.status === 'Waiting');
        const problems = rows.filter(r => r.status !== 'Waiting');
        $('online').textContent = navigator.onLine ? 'Online' : 'No connection: scans wait here';
        $('waiting').textContent = waiting.length ? `${waiting.length} waiting to send` : 'Nothing waiting';
        $('unsent').hidden = !waiting.length;
        $('rows').replaceChildren(...waiting.slice(-SHOWN).reverse().map(row => {
            const li = element('li');
            li.append(element('span', '', describe(row)));
            const off = button('Take it off', async () => { await store.remove(row.id); draw(); }, 'link');
            off.setAttribute('aria-label', 'Take it off: ' + describe(row));
            li.append(off);
            return li;
        }));
        $('problems').hidden = !problems.length;
        // Not while someone is typing the number one of them needs.
        if (!$('problem-rows').contains(document.activeElement) || document.activeElement.tagName !== 'INPUT') $('problem-rows').replaceChildren(...problems.map(problem));
    }

    const describe = r => [r.scan.name || r.scan.code, r.scan.lot].filter(Boolean).join(' · ');

    function problem(row) {
        const li = element('li', 'problem');
        const again = async more => { await store.put({ ...row, status: 'Waiting', message: undefined, choices: undefined, scan: { ...row.scan, ...more } }); document.activeElement?.blur(); await draw(); sync(); };
        li.append(element('strong', '', describe(row)), element('p', '', row.message));
        const actions = element('div', 'actions');
        if (row.status === 'Lot') li.append(numberForm(/serial/i.test(row.message), 'lot-' + row.id, lot => again({ lot })));
        else if (row.status === 'Choose') (row.choices || []).forEach(c => actions.append(button(c.name + (c.unit ? ` (${c.unit})` : ''), () => again({ itemId: c.itemId, unit: c.unit || undefined, name: c.name }))));
        else actions.append(button('Try again', () => again({})));
        actions.append(button('Take it off', async () => { await store.remove(row.id); document.activeElement?.blur(); draw(); }));
        li.append(actions);
        return li;
    }

    async function start() {
        if (!window.isSecureContext || !crypto.subtle || !window.indexedDB) {
            message('Scanning without a connection works only when OpenBook is opened at an https address.', true);
            return;
        }
        if ('serviceWorker' in navigator) navigator.serviceWorker.register('/sw.js').catch(() => { });
        lists = await store.lists().catch(() => null);
        index();
        await draw();
        if (!lists && !navigator.onLine) message('Open this page once with a connection, so it can keep your products\' names here.', true);
        $('sync').addEventListener('click', () => sync(true));
        $('session').addEventListener('change', clearAsk);
        window.addEventListener('online', () => sync());
        window.addEventListener('offline', draw);
        setInterval(() => sync(), 60000);
        // Asks who's signed in, however fresh the lists are: the phone may have been someone else's.
        sync(false, true);
    }

    // One at a time, in the order scanned.
    let turn = Promise.resolve();
    window.openBookScanTake = code => { turn = turn.then(() => take(code)).catch(() => say('That scan couldn\'t be kept. Scan it again.', false)); };
    start();
})();
