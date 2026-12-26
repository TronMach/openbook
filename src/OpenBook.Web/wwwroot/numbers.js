// Show numbers (the # Numbers button in the top bar, or Alt + N): a number on every link, button and box in view. Typing or saying a
// number presses that link or button, or puts the cursor in that box. For people who work by voice, by gaze or by
// keyboard alone. The box the number goes into takes the focus, so dictated digits arrive as text, never as shortcuts.
// NumbersBar.razor draws the box, in the person's language.
(() => {
    const kept = 'ob-numbers';
    const candidates = 'a[href], button, input:not([type="hidden"]), select, textarea, summary, [role="button"], [contenteditable="true"]';
    const settle = 900;
    let on = false;
    let numbers = new Map();
    let taken = new WeakMap();
    let redraw = 0;
    let press = 0;

    const bar = () => document.getElementById('ob-numbers');
    // Made here from the page's <template>, since it moves into whichever dialog is open: a part the server drew would
    // confuse Blazor's page changes if it were moved.
    const make = () => {
        if (!bar()) {
            const drawn = document.getElementById('ob-numbers-template');
            if (drawn) document.body.append(document.importNode(drawn.content, true));
        }
        return bar();
    };
    const field = () => bar()?.querySelector('input');
    const always = () => { try { return localStorage.getItem(kept) === 'on'; } catch { return false; } };

    // Dictation writes small numbers as words, and some of them as the words they sound like.
    const ones = {
        zero: 0, one: 1, won: 1, two: 2, to: 2, too: 2, three: 3, four: 4, for: 4, five: 5, six: 6, seven: 7, eight: 8, ate: 8, nine: 9,
        ten: 10, eleven: 11, twelve: 12, thirteen: 13, fourteen: 14, fifteen: 15, sixteen: 16, seventeen: 17, eighteen: 18, nineteen: 19,
    };
    const tens = { twenty: 20, thirty: 30, forty: 40, fifty: 50, sixty: 60, seventy: 70, eighty: 80, ninety: 90 };
    const read = text => {
        const words = text.toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
        if (/^\d[\d ]*$/.test(words)) return Number(words.replace(/ /g, ''));
        let total = 0;
        let any = false;
        for (const word of words.split(' ')) {
            if (word === 'and' && any) continue;
            if (word === 'hundred' && any) { total *= 100; continue; }
            const value = /^\d+$/.test(word) ? Number(word) : tens[word] ?? ones[word];
            if (value === undefined) return null;
            total += value;
            any = true;
        }
        return any ? total : null;
    };

    // Whether a press on it would reach it: not off the screen, not under a menu or a panel, not behind a dialog.
    const inView = el => {
        const at = el.getBoundingClientRect();
        if (at.width < 2 || at.height < 2 || at.bottom <= 0 || at.right <= 0 || at.top >= innerHeight || at.left >= innerWidth) return null;
        const x = Math.min(Math.max(at.left + Math.min(at.width / 2, 40), 1), innerWidth - 2);
        const y = Math.min(Math.max(at.top + at.height / 2, 1), innerHeight - 2);
        const hit = document.elementFromPoint(x, y);
        return hit && (hit === el || el.contains(hit) || hit.contains(el) && hit.closest('label, td, th') === hit) ? at : null;
    };

    const topmost = () => {
        const open = [...document.querySelectorAll('dialog[open]')].filter(d => { try { return d.matches(':modal'); } catch { return true; } });
        return open.at(-1) ?? null;
    };

    const draw = () => {
        const box = bar();
        if (!on || !box) return;
        const dialog = topmost();
        // A dialog is drawn above everything else, so the numbers go inside it while it's open.
        const home = dialog ?? document.body;
        if (box.parentElement !== home) {
            const typing = document.activeElement === field();
            home.append(box);
            if (typing) field().focus();
        }
        const layer = box.querySelector('[data-numbers-layer]');
        const shown = [];
        for (const el of home.querySelectorAll(candidates)) {
            if (box.contains(el) || el.disabled || el.closest('[aria-hidden="true"], [inert]')) continue;
            const at = inView(el);
            if (at) shown.push([el, at]);
        }
        // What's still in view keeps its number, so one being said isn't moved to another button meanwhile.
        const next = new Map();
        const fresh = new WeakMap();
        for (const [el] of shown) {
            const n = taken.get(el);
            if (n && !next.has(n)) { next.set(n, el); fresh.set(el, n); }
        }
        let free = 1;
        for (const [el] of shown) {
            if (fresh.has(el)) continue;
            while (next.has(free)) free++;
            next.set(free, el);
            fresh.set(el, free);
        }
        numbers = next;
        taken = fresh;
        layer.replaceChildren(...shown.map(([el, at]) => {
            const tag = document.createElement('span');
            tag.textContent = String(fresh.get(el));
            tag.style.left = `${Math.max(at.left - 6, 0)}px`;
            tag.style.top = `${Math.max(at.top - 8, 0)}px`;
            return tag;
        }));
    };
    const later = (after = 120) => { if (!on) return; clearTimeout(redraw); redraw = setTimeout(draw, after); };

    const button = () => {
        for (const b of document.querySelectorAll('[data-numbers-toggle]')) b.setAttribute('aria-pressed', on ? 'true' : 'false');
    };
    const say = text => { const status = bar()?.querySelector('[data-numbers-status]'); if (status) status.textContent = text; };

    const show = focus => {
        const box = make();
        if (!box) return;
        on = true;
        taken = new WeakMap();
        field().value = '';
        say('');
        button();
        draw();
        if (focus) field().focus();
    };
    const hide = () => {
        on = false;
        clearTimeout(press);
        bar()?.remove();
        button();
    };

    const go = () => {
        clearTimeout(press);
        const box = field();
        const n = read(box.value);
        const el = n === null ? null : numbers.get(n);
        box.value = '';
        if (!el || !el.isConnected) { say(bar().dataset.none); return; }
        say('');
        const typed = el.matches('textarea, select, [contenteditable="true"], input:not([type="checkbox"], [type="radio"], [type="button"], [type="submit"], [type="reset"], [type="file"], [type="image"])');
        if (!always()) hide();
        el.focus();
        if (!typed) el.click();
        later();
    };

    document.addEventListener('click', e => {
        if (!(e.target instanceof Element)) return;
        if (e.target.closest('[data-numbers-toggle]')) { if (on) hide(); else show(true); return; }
        if (e.target.closest('[data-numbers-close]')) hide();
    });
    document.addEventListener('submit', e => {
        if (!(e.target instanceof Element) || !e.target.closest('#ob-numbers')) return;
        e.preventDefault();
        e.stopImmediatePropagation();
        go();
    }, true);
    document.addEventListener('input', e => {
        if (e.target !== field()) return;
        clearTimeout(press);
        say('');
        const n = read(e.target.value);
        if (n === null) return;
        // At once when no longer number starts the same way; otherwise after a moment, in case more digits come.
        const longer = [...numbers.keys()].some(k => k !== n && String(k).startsWith(String(n)));
        press = setTimeout(go, longer || !/^\s*\d+\s*$/.test(e.target.value) ? settle : 250);
    });
    window.addEventListener('keydown', e => {
        if (e.altKey && !e.ctrlKey && !e.metaKey && !e.shiftKey && (e.code === 'KeyN' || e.key === 'n')) {
            if (!on && !document.getElementById('ob-numbers-template')) return;
            e.preventDefault();
            e.stopImmediatePropagation();
            if (on) hide(); else show(true);
            return;
        }
        if (!on || e.ctrlKey || e.metaKey || e.altKey) return;
        if (e.key === 'Escape' && (document.activeElement === field() || !always())) {
            // Only the numbers go: a dialog or a menu under them stays open.
            e.preventDefault();
            e.stopImmediatePropagation();
            hide();
            return;
        }
        // A digit pressed or dictated outside a box is the start of a number.
        const at = e.target;
        const typing = at instanceof HTMLElement && (at.isContentEditable || /^(TEXTAREA|SELECT)$/.test(at.tagName) || at.tagName === 'INPUT' && !/^(checkbox|radio|button|submit)$/.test(at.type));
        if (!typing && /^\d$/.test(e.key)) field()?.focus();
    }, true);

    // The page moved or changed under the numbers.
    addEventListener('scroll', () => later(), { capture: true, passive: true });
    addEventListener('resize', () => later());
    document.addEventListener('toggle', () => later(), true);
    new MutationObserver(changes => {
        if (on && changes.some(c => !(c.target instanceof Element && c.target.closest('#ob-numbers')))) later();
    }).observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['hidden', 'open', 'disabled', 'class', 'style'] });

    const showKept = () => {
        const box = document.querySelector('[data-numbers-kept] input');
        if (!box) return;
        box.checked = always();
        box.closest('[data-numbers-kept]').hidden = false;
    };
    document.addEventListener('change', e => {
        if (!(e.target instanceof HTMLInputElement) || !e.target.closest('[data-numbers-kept]')) return;
        try { if (e.target.checked) localStorage.setItem(kept, 'on'); else localStorage.removeItem(kept); } catch { e.target.checked = false; }
        if (e.target.checked) show(false); else hide();
    });
    const start = () => { showKept(); if (always()) show(false); else if (on) hide(); };
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
    window.Blazor?.addEventListener?.('enhancedload', start);
    window.OpenBookNumbers = { read };
})();
