// The Scan page (/inventory/scan, L25): the camera, and looking a code up without leaving the page. A lookup fetches the
// page itself for ?code=… and puts its #scan-result in place, so the server draws every answer once, and the page works the
// same without this script. On a sale's form (data-scan-live) a code is handed to the form's own circuit. On a delivery being scanned (/inventory/receive/{id}) a scan is posted instead, one after the
// other, and the answer put in place the same way. The barcode reader (zxing, about 1 MB, from this server) is loaded when the camera is first used.
(() => {
    const formats = ['EAN13', 'EAN8', 'UPCA', 'UPCE', 'Code128', 'Code39', 'ITF', 'Codabar', 'QRCode', 'DataMatrix'];
    const readEvery = 100;      // ms between reads
    const quietFor = 1000;      // a code still in view is the same scan until it's been away this long
    const $ = selector => document.querySelector(selector);

    let camera = null;          // { stream, video, timer }
    let reader = null;
    let sound = null;
    let lookup = 0;

    // ---- Looking up ----

    async function look(url) {
        const mine = ++lookup;
        let page = null;
        try {
            const response = await fetch(url, { headers: { Accept: 'text/html' }, credentials: 'same-origin' });
            if (response.ok) page = new DOMParser().parseFromString(await response.text(), 'text/html');
        } catch { /* no connection: the page is opened below, and says so */ }
        if (mine !== lookup) return;
        // Signed out, no access or an error: open it as a page, which says what's the matter.
        if (!answer(page)) { location.href = url; return; }
        history.replaceState(history.state, '', url);
    }

    function answer(page) {
        const result = page?.getElementById('scan-result');
        const shown = document.getElementById('scan-result');
        if (!result || !shown) return false;
        shown.replaceWith(document.adoptNode(result));
        const said = $('[data-scan-said]');
        if (said) said.textContent = result.dataset.said ?? '';
        document.dispatchEvent(new CustomEvent('ob:content'));
        if (result.dataset.outcome) signal(result.dataset.outcome === 'found');
        if (camera) result.scrollIntoView({ block: 'nearest' });
        return true;
    }

    const lookUp = code => look(`/inventory/scan?code=${encodeURIComponent(code)}`);

    // ---- Adding to a delivery ----

    // Waiting to be saved, in order. One that didn't get through stays first and is sent again with the same id, which the
    // server adds only once, whether or not the first try reached it.
    const waiting = [];
    let sending = false;

    function send(form) {
        waiting.push({ url: form.action, body: new FormData(form), page: location.pathname });
        pump();
    }

    async function pump() {
        if (sending) return;
        sending = true;
        unsent(false);
        let tries = 0;
        while (waiting.length) {
            let saved = false;
            try {
                const response = await fetch(waiting[0].url, { method: 'POST', body: waiting[0].body, headers: { Accept: 'text/html' }, credentials: 'same-origin' });
                const page = response.ok ? new DOMParser().parseFromString(await response.text(), 'text/html') : null;
                // Saved once the delivery's page answers. Drawn only while that delivery is still the one open.
                saved = !!page?.getElementById('scan-result');
                if (saved && waiting[0].page === location.pathname) answer(page);
            } catch { /* no connection */ }
            if (saved) { waiting.shift(); tries = 0; }
            else if (++tries > 1) { unsent(true); signal(false); break; }
            else await new Promise(done => setTimeout(done, 700));
        }
        sending = false;
    }

    function unsent(on) {
        const box = $('[data-scan-unsent]');
        if (!box) return;
        box.hidden = !on;
        if (on) box.querySelector('[data-scan-waiting]').textContent = String(waiting.length);
    }

    // crypto.randomUUID is only there at https addresses.
    const newId = () => {
        const b = crypto.getRandomValues(new Uint8Array(16));
        b[6] = b[6] & 15 | 64;
        b[8] = b[8] & 63 | 128;
        const hex = [...b].map(x => x.toString(16).padStart(2, '0')).join('');
        return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
    };

    // On an interactive form (a new invoice, say): the form listens to a hidden box of its own, so every code is told, the same
    // one twice too, without the server's drawing getting in the way of the next one being typed.
    function tell(box, code) {
        const hidden = box.closest('[data-scan-lines]')?.querySelector('[data-scan-code]');
        if (!hidden || !code) return;
        hidden.value = code;
        hidden.dispatchEvent(new Event('change', { bubbles: true }));
        box.select();
    }

    document.addEventListener('keydown', e => {
        if (e.key !== 'Enter' || e.isComposing || !(e.target instanceof HTMLInputElement) || !e.target.matches('[data-scan-live]')) return;
        e.preventDefault();
        tell(e.target, e.target.value.trim());
    });

    // Opened: the camera is offered and a scanner's box is ready, as when a scanning page opens. Closed: the camera is let go.
    document.addEventListener('toggle', e => {
        if (!(e.target instanceof Element) || !e.target.matches('[data-scan-lines]')) return;
        if (!e.target.open) { stop(); return; }
        begin();
        if (window.matchMedia('(pointer: fine)').matches) $('#scan-code').select();
    }, true);

    function take(form, code) {
        if (form.method !== 'post') { lookUp(code); return; }
        form.elements.namedItem('entry').value = newId();
        send(form);
    }

    window.addEventListener('beforeunload', e => { if (waiting.length) e.preventDefault(); });

    document.addEventListener('submit', e => {
        if (!(e.target instanceof HTMLFormElement)) return;
        if (e.target.matches('[data-scan-send]:not([data-scan-form])')) { e.preventDefault(); send(e.target); return; }
        if (!e.target.matches('[data-scan-form]')) return;
        const box = e.target.elements.namedItem('code');
        const code = box.value.trim();
        if (!code) return;
        e.preventDefault();
        box.select();           // the next scan types over this one
        take(e.target, code);
    });

    // Found: one high note and a short buzz. Not found (or more than one): two low notes and two buzzes.
    function signal(found) {
        navigator.vibrate?.(found ? 60 : [120, 80, 120]);
        if (!sound || sound.state !== 'running') return;
        for (const at of found ? [0] : [0, 0.18]) {
            const note = sound.createOscillator(), volume = sound.createGain();
            note.frequency.value = found ? 1320 : 300;
            volume.gain.value = 0.15;
            note.connect(volume).connect(sound.destination);
            note.start(sound.currentTime + at);
            note.stop(sound.currentTime + at + 0.11);
        }
    }

    // ---- The camera ----

    function loadReader(panel) {
        return reader ??= new Promise((resolve, reject) => {
            const script = document.createElement('script');
            script.src = panel.dataset.reader;
            script.onload = () => {
                const wasm = new URL(panel.dataset.wasm, document.baseURI).href;
                // Before the first read: the package would otherwise fetch the .wasm from a public content network.
                Promise.resolve(window.ZXingWASM.prepareZXingModule({ overrides: { locateFile: (path, prefix) => path.endsWith('.wasm') ? wasm : prefix + path }, fireImmediately: true }))
                    .then(() => resolve(window.ZXingWASM), reject);
            };
            script.onerror = reject;
            document.head.appendChild(script);
        }).catch(error => { reader = null; throw error; });
    }

    function fail(panel, text) {
        const box = panel.querySelector('[data-scan-error]');
        box.textContent = text ?? '';
        box.hidden = !text;
    }

    function show(panel, on) {
        panel.querySelector('[data-scan-start]').hidden = on;
        panel.querySelector('[data-scan-stop]').hidden = !on;
        panel.querySelector('[data-scan-view]').hidden = !on;
        if (!on) panel.querySelector('[data-scan-light]').hidden = true;
        // The button just pressed is gone: the one in its place gets the focus.
        if (document.activeElement === document.body || panel.contains(document.activeElement)) panel.querySelector(on ? '[data-scan-stop]' : '[data-scan-start]').focus();
    }

    async function start(panel) {
        const button = panel.querySelector('[data-scan-start]');
        if (camera || button.disabled) return;
        button.disabled = true;
        fail(panel);
        // Made inside the tap, or the phone keeps it silent.
        try { sound ??= new AudioContext(); sound.resume(); } catch { sound = null; }
        let stream = null;
        try {
            stream = await navigator.mediaDevices.getUserMedia({ audio: false, video: { facingMode: { ideal: 'environment' }, width: { ideal: 1280 }, height: { ideal: 720 } } });
            const zxing = await loadReader(panel);
            const video = panel.querySelector('video');
            video.srcObject = stream;
            await video.play();
            if (!panel.isConnected) throw new Error('left the page');
            camera = { stream, video, panel };
            show(panel, true);
            const track = stream.getVideoTracks()[0];
            panel.querySelector('[data-scan-light]').hidden = !track.getCapabilities?.().torch;
            read(zxing, camera);
        } catch (error) {
            stream?.getTracks().forEach(t => t.stop());
            fail(panel, error?.name === 'NotAllowedError' ? panel.dataset.refused : error?.name === 'NotFoundError' ? panel.dataset.missing : panel.dataset.failed);
        } finally {
            button.disabled = false;
        }
    }

    function stop() {
        if (!camera) return;
        clearTimeout(camera.timer);
        camera.stream.getTracks().forEach(t => t.stop());
        camera.video.srcObject = null;
        if (camera.panel.isConnected) {
            show(camera.panel, false);
            camera.panel.querySelector('[data-scan-light]').setAttribute('aria-pressed', 'false');
        }
        camera = null;
    }

    async function read(zxing, mine) {
        const canvas = document.createElement('canvas');
        const context = canvas.getContext('2d', { willReadFrequently: true });
        let last = '', taken = '', seen = 0;
        const once = async () => {
            if (camera !== mine) return;
            if (!mine.video.isConnected) { stop(); return; }
            try {
                const { videoWidth: w, videoHeight: h } = mine.video;
                if (w && h) {
                    // The middle of the picture, where the frame is drawn: less to read, and not the code beside it.
                    canvas.width = Math.round(w * 0.8);
                    canvas.height = Math.round(h * 0.6);
                    context.drawImage(mine.video, (w - canvas.width) / 2, (h - canvas.height) / 2, canvas.width, canvas.height, 0, 0, canvas.width, canvas.height);
                    const [found] = await zxing.readBarcodes(context.getImageData(0, 0, canvas.width, canvas.height), { formats, tryHarder: true, maxNumberOfSymbols: 1 });
                    if (camera !== mine) return;
                    const now = performance.now();
                    if (taken && now - seen > quietFor) taken = '';
                    const code = found?.isValid ? printed(found) : '';
                    if (code && code === taken) seen = now;
                    // Two reads alike before it counts: a single one can be wrong.
                    else if (code && code === last) {
                        taken = code;
                        seen = now;
                        const box = $('#scan-code');
                        if (box?.matches('[data-scan-live]')) {
                            box.value = code;
                            tell(box, code);
                        } else if (box?.form) {
                            box.value = code;
                            take(box.form, code);
                        }
                    }
                    last = code;
                }
            } catch { /* one picture that couldn't be read: the next one may */ }
            if (camera === mine) mine.timer = setTimeout(once, readEvery);
        };
        once();
    }

    // The reader gives a UPC as 13 digits with a zero in front; the 12 under the bars are what people see.
    const printed = found => found.symbology === 'EANUPC' && /^0\d{12}$/.test(found.text) ? found.text.slice(1) : found.text.trim();

    document.addEventListener('click', async e => {
        const button = e.target instanceof Element ? e.target.closest('[data-scan-start], [data-scan-stop], [data-scan-light], [data-scan-again], [data-scan-add]') : null;
        if (!button) return;
        if (button.matches('[data-scan-again]')) pump();
        else if (button.matches('[data-scan-add]')) { const box = $('#scan-code'); tell(box, box.value.trim()); }
        else if (button.matches('[data-scan-start]')) start(button.closest('[data-scan-camera]'));
        else if (button.matches('[data-scan-stop]')) stop();
        else if (camera) {
            const on = button.getAttribute('aria-pressed') !== 'true';
            try {
                await camera.stream.getVideoTracks()[0].applyConstraints({ advanced: [{ torch: on }] });
                button.setAttribute('aria-pressed', String(on));
            } catch { button.hidden = true; }
        }
    });

    document.addEventListener('visibilitychange', () => { if (document.hidden) stop(); });
    window.addEventListener('pagehide', stop);

    function begin() {
        if (camera && !camera.video.isConnected) stop();
        const panel = $('[data-scan-camera]');
        if (waiting.length) pump();         // left by a page moved on from while there was no connection
        if (!panel) return;
        const possible = window.isSecureContext && !!navigator.mediaDevices?.getUserMedia;
        panel.hidden = !possible;
        $('[data-scan-insecure]').hidden = window.isSecureContext;
        // Ready for a barcode scanner, which types; on a phone this would only bring the keyboard up.
        if (window.matchMedia('(pointer: fine)').matches && document.activeElement === document.body) $('#scan-code').select();
    }

    window.openBookScan = { signal };

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', begin);
    else begin();
    if (window.Blazor?.addEventListener) window.Blazor.addEventListener('enhancedload', begin);
})();
