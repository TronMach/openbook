// A refused save shows its message where the person is looking. Forms draw errors in a `.alert.error` box at the top,
// while the Save button sits at the bottom of a long form, so the message used to appear above the screen and Save
// looked dead (found by the usability pilot, tools/usability-pilot). When such a box appears or its text changes
// shortly after a button is pressed or a form is sent, and it isn't on screen, it's scrolled into view and focused (screen
// readers already announce it through role="alert"). Errors that appear while someone types are left where they are,
// so the page never jumps under the cursor.
(() => {
    const SELECTOR = '.alert.error';
    const WINDOW_MS = 8000;
    let lastPress = 0;

    function isButton(el) {
        const target = el && el.closest ? el.closest('button, input[type="submit"], input[type="button"], [role="button"]') : null;
        return !!target;
    }

    // Keyboard saves arrive here too: Enter in a form clicks its submit button, and Ctrl+S (shortcuts.js) clicks the
    // save button or submits the form.
    document.addEventListener('click', e => { if (isButton(e.target)) lastPress = Date.now(); }, true);
    document.addEventListener('submit', () => { lastPress = Date.now(); }, true);

    function offScreen(el) {
        const r = el.getBoundingClientRect();
        return r.bottom <= 0 || r.top >= window.innerHeight;
    }

    function show(el) {
        if (!el.isConnected || !el.textContent.trim()) return;
        if (Date.now() - lastPress > WINDOW_MS || !offScreen(el)) return;
        if (!el.hasAttribute('tabindex')) el.setAttribute('tabindex', '-1');
        const smooth = !window.matchMedia('(prefers-reduced-motion: reduce)').matches;
        el.scrollIntoView({ block: 'center', behavior: smooth ? 'smooth' : 'auto' });
        el.focus({ preventScroll: true });
    }

    function errorOf(node) {
        const el = node.nodeType === Node.ELEMENT_NODE ? node : node.parentElement;
        return el && el.closest ? el.closest(SELECTOR) : null;
    }

    const pending = new Set();
    let scheduled = false;

    new MutationObserver(records => {
        for (const record of records) {
            const own = errorOf(record.target);
            if (own) pending.add(own);
            for (const node of record.addedNodes) {
                if (node.nodeType !== Node.ELEMENT_NODE) continue;
                if (node.matches(SELECTOR)) pending.add(node);
                node.querySelectorAll(SELECTOR).forEach(el => pending.add(el));
            }
        }
        if (pending.size && !scheduled) {
            scheduled = true;
            // After the render settles, so the box has its final place.
            requestAnimationFrame(() => {
                scheduled = false;
                const first = [...pending].filter(el => el.isConnected)
                    .sort((a, b) => a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1)[0];
                pending.clear();
                if (first) show(first);
            });
        }
    }).observe(document.documentElement, { childList: true, subtree: true, characterData: true });
})();
