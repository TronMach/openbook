// The Scan page (/inventory/scan, L25): the camera, and looking a code up without leaving the page. A lookup fetches the
// page itself for ?code=… and puts its #scan-result in place, so the server draws every answer once, and the page works the
// same without this script. The barcode reader (zxing, about 1 MB, from this server) is loaded when the camera is first used.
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
        const result = page?.getElementById('scan-result');
        const shown = document.getElementById('scan-result');
        // Signed out, no access or an error: open it as a page, which says what's the matter.
        if (!result || !shown) { location.href = url; return; }
        shown.replaceWith(document.adoptNode(result));
        history.replaceState(history.state, '', url);
        document.dispatchEvent(new CustomEvent('ob:content'));
        signal(result.dataset.outcome === 'found');
        if (camera) result.scrollIntoView({ block: 'nearest' });
    }

    const lookUp = code => look(`/inventory/scan?code=${encodeURIComponent(code)}`);

    document.addEventListener('submit', e => {
        if (!(e.target instanceof HTMLFormElement) || !e.target.matches('[data-scan-form]')) return;
        const box = e.target.elements.namedItem('code');
        const code = box.value.trim();
        if (!code) return;
        e.preventDefault();
        box.select();           // the next scan types over this one
        lookUp(code);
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
                        if (box) box.value = code;
                        lookUp(code);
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
        const button = e.target instanceof Element ? e.target.closest('[data-scan-start], [data-scan-stop], [data-scan-light]') : null;
        if (!button) return;
        if (button.matches('[data-scan-start]')) start(button.closest('[data-scan-camera]'));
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
        if (!panel) return;
        const possible = window.isSecureContext && !!navigator.mediaDevices?.getUserMedia;
        panel.hidden = !possible;
        $('[data-scan-insecure]').hidden = window.isSecureContext;
        // Ready for a barcode scanner, which types; on a phone this would only bring the keyboard up.
        if (window.matchMedia('(pointer: fine)').matches && document.activeElement === document.body) $('#scan-code').select();
    }

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', begin);
    else begin();
    if (window.Blazor?.addEventListener) window.Blazor.addEventListener('enhancedload', begin);
})();
