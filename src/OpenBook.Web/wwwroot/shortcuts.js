// OpenBook: theme choice (auto / light / dark) and keyboard shortcuts. No dependencies.
(() => {
    const themeKey = 'ob-theme';
    const themes = ['auto', 'light', 'dark'];

    const storedTheme = () => {
        try { return localStorage.getItem(themeKey) || 'auto'; } catch { return 'auto'; }
    };

    // The <head> script sets data-theme before first paint; this keeps it (and the button) right after
    // enhanced navigation, which can reset attributes on <html>.
    const applyTheme = () => {
        const theme = storedTheme();
        if (theme === 'auto') document.documentElement.removeAttribute('data-theme');
        else document.documentElement.setAttribute('data-theme', theme);
        const button = document.getElementById('theme-toggle');
        if (button) {
            button.textContent = { auto: 'Theme: auto', light: 'Theme: light', dark: 'Theme: dark' }[theme];
            button.title = 'Switch between following the system, light and dark';
        }
    };

    document.addEventListener('click', e => {
        if (!(e.target instanceof Element) || !e.target.closest('#theme-toggle')) return;
        const next = themes[(themes.indexOf(storedTheme()) + 1) % themes.length];
        try { localStorage.setItem(themeKey, next); } catch { /* private mode: applies to this page only */ }
        if (next === 'auto') document.documentElement.removeAttribute('data-theme');
        else document.documentElement.setAttribute('data-theme', next);
        applyTheme();
    });

    // Bigger buttons and boxes (the Accessibility page), kept in this browser as the theme is. The bar's pages are
    // fitted again, since they take more room.
    const targetsKey = 'ob-targets';
    const largeTargets = () => { try { return localStorage.getItem(targetsKey) === 'large'; } catch { return false; } };
    const applyTargets = () => {
        const large = largeTargets();
        if (large) document.documentElement.setAttribute('data-targets', 'large');
        else document.documentElement.removeAttribute('data-targets');
    };
    // The Accessibility page's choices show what this browser keeps.
    const showDisplay = () => {
        applyTargets();
        const page = document.querySelector('[data-display-settings]');
        if (!page) return;
        page.querySelector('[data-large-targets] input').checked = largeTargets();
        for (const choice of page.querySelectorAll('[data-theme-choice] input')) choice.checked = choice.value === storedTheme();
        for (const part of page.querySelectorAll('[data-large-targets], [data-theme-choice]')) part.hidden = false;
    };
    document.addEventListener('change', e => {
        if (!(e.target instanceof HTMLInputElement)) return;
        if (e.target.closest('[data-large-targets]')) {
            try { if (e.target.checked) localStorage.setItem(targetsKey, 'large'); else localStorage.removeItem(targetsKey); } catch { e.target.checked = false; }
            applyTargets();
            window.dispatchEvent(new Event('resize'));
        } else if (e.target.closest('[data-theme-choice]')) {
            try { localStorage.setItem(themeKey, e.target.value); } catch { /* private mode: stays as it was */ }
            applyTheme();
        }
    });

    // Drop-down menus (<details class="menu">: the simple view's menu bar, the full view's drop-downs, the account menu,
    // a center's "New transaction"): one open at a time, closed by a click elsewhere or Esc; in a menu bar, while one is
    // open, pointing at another opens it.
    const openMenus = () => [...document.querySelectorAll('details.menu[open]')];
    document.addEventListener('click', e => {
        const inside = e.target instanceof Element ? e.target.closest('details.menu') : null;
        for (const menu of openMenus()) if (menu !== inside) menu.open = false;
    });
    document.addEventListener('toggle', e => {
        const menu = e.target;
        if (!(menu instanceof HTMLDetailsElement) || !menu.open || !menu.matches('details.menu')) return;
        for (const other of openMenus()) if (other !== menu) other.open = false;
    }, true);
    document.addEventListener('pointerover', e => {
        // A tap isn't pointing: it would open the menu, then its click would close it again.
        if (e.pointerType !== 'mouse') return;
        const summary = e.target instanceof Element ? e.target.closest('.menubar details.menu > summary, .full-menu details.menu > summary') : null;
        if (!summary || openMenus().length === 0) return;
        summary.parentElement.open = true;
    });
    document.addEventListener('keydown', e => {
        if (e.key !== 'Escape') return;
        const open = openMenus();
        if (open.length === 0) return;
        for (const menu of open) menu.open = false;
        open[0].querySelector('summary')?.focus();
    });

    // g + key goes somewhere; n + key starts something new.
    const go = { h: '/', s: '/sales', p: '/purchases', b: '/banking', i: '/inventory', j: '/journal', r: '/reports', a: '/accounts', c: '/customers', v: '/vendors' };
    const create = {
        i: '/sales/invoices/new', r: '/sales/receipts/new', p: '/sales/payments/new', e: '/sales/estimates/new',
        b: '/purchases/bills/new', x: '/banking', j: '/journal/new', c: '/customers/new', v: '/vendors/new', t: '/items/new',
    };
    let pending = null;
    let pendingTimer = 0;
    // Dictated words reach a page with no box focused as a burst of key presses, and "next" held n then e. Fingers don't
    // type that way, so a single key counts only after a pause, a pair only with a moment between its keys, and the page
    // is left only when no other key follows. Times are the keys' own (e.timeStamp), so a busy page doesn't change them.
    const pauseBefore = 400;
    const pairGap = 30;
    const pauseAfter = 200;
    let lastCharacter = -Infinity;
    let leaving = 0;
    // The keyboard shortcuts page's switch: single keys off in this browser (keys held with Ctrl or Alt stay).
    const singleKeys = 'ob-single-keys';
    const singleKeysOn = () => { try { return localStorage.getItem(singleKeys) !== 'off'; } catch { return true; } };
    const showSingleKeys = () => {
        const box = document.querySelector('[data-single-keys] input');
        if (!box) return;
        box.checked = singleKeysOn();
        box.closest('[data-single-keys]').hidden = false;
    };
    document.addEventListener('change', e => {
        if (!(e.target instanceof HTMLInputElement) || !e.target.closest('[data-single-keys]')) return;
        try { if (e.target.checked) localStorage.removeItem(singleKeys); else localStorage.setItem(singleKeys, 'off'); } catch { e.target.checked = true; }
    });
    const isTyping = el => el instanceof HTMLElement && (el.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(el.tagName));

    // On a Mac, ⌘ and ⌥ take the place of Ctrl and Alt in the lists of keys (<kbd data-key>); the handlers here and in
    // the other scripts take either.
    const onMac = /mac|iphone|ipad/i.test(navigator.userAgentData?.platform || navigator.platform || '');
    const macKeys = root => {
        if (!onMac || !root) return;
        for (const kbd of root.querySelectorAll('kbd[data-key="Ctrl"]')) { kbd.textContent = '⌘'; kbd.title = 'Command'; }
        for (const kbd of root.querySelectorAll('kbd[data-key="Alt"]')) { kbd.textContent = '⌥'; kbd.title = 'Option'; }
    };

    // The ? dialog shows the list from the shortcuts page (KeyboardShortcuts.razor), so there's one list to keep.
    let helpLoaded = false;
    const loadHelp = async body => {
        try {
            const response = await fetch('/shortcuts', { credentials: 'same-origin', headers: { Accept: 'text/html' } });
            const page = new DOMParser().parseFromString(await response.text(), 'text/html');
            const list = response.ok ? page.getElementById('shortcut-list') : null;
            if (!list) throw new Error('no list');
            list.removeAttribute('id');
            for (const heading of list.querySelectorAll('h2')) heading.outerHTML = `<h3>${heading.innerHTML}</h3>`;
            for (const labelled of list.querySelectorAll('[aria-labelledby]')) labelled.removeAttribute('aria-labelledby');
            body.replaceChildren(document.importNode(list, true));
            macKeys(body);
            helpLoaded = true;
        } catch {
            body.textContent = '';
        }
    };
    const toggleHelp = () => {
        let dialog = document.getElementById('shortcut-help');
        if (!dialog) {
            dialog = document.createElement('dialog');
            dialog.id = 'shortcut-help';
            dialog.setAttribute('aria-labelledby', 'shortcut-help-title');
            dialog.innerHTML = '<h2 id="shortcut-help-title">Keyboard shortcuts</h2><div class="shortcut-help-body"><p class="muted">Loading…</p></div>'
                + '<p><a href="/shortcuts">See all shortcuts</a> · <a href="/help">Open the user guide</a></p><form method="dialog"><button>Close</button></form>';
            document.body.appendChild(dialog);
        }
        if (dialog.open) { dialog.close(); return; }
        if (!helpLoaded) loadHelp(dialog.querySelector('.shortcut-help-body'));
        dialog.showModal();
    };

    // A page's own Print button (the shortcuts page).
    document.addEventListener('click', e => {
        if (e.target instanceof Element && e.target.closest('[data-print-page]')) window.print();
    });

    // A second submit of a form already on its way (a double click on a slow connection) would enter the document twice.
    // Only full-page posts: interactive forms have no method="post" and guard themselves, and print forms stay on the page.
    let posted = new WeakMap();
    const resubmitAfter = 5000;
    // A form with data-unsaved-watch has changes of its own; one with data-needs-saved works from what's saved.
    let unsaved = false;
    const watchChanges = e => {
        if (!(e.target instanceof Element) || !e.target.closest('form[data-unsaved-watch]')) return;
        unsaved = true;
        document.querySelectorAll('[data-unsaved-note]').forEach(note => { note.hidden = false; });
    };
    document.addEventListener('input', watchChanges);
    document.addEventListener('change', watchChanges);
    // The closing date password box on a refused page goes with whichever form is sent next.
    document.addEventListener('submit', e => {
        const box = document.getElementById('ob-closing-password');
        const form = e.target;
        if (!box || !box.value || !(form instanceof HTMLFormElement) || form.method !== 'post') return;
        if (form.querySelector('input[name="ClosingPassword"]')?.value) return;
        const field = form.querySelector('input[name="ClosingPassword"]') || form.appendChild(Object.assign(document.createElement('input'), { type: 'hidden', name: 'ClosingPassword' }));
        field.value = box.value;
    }, true);
    // Pin this page (<form data-pin> at the end of the top bar): a page the menus don't name goes on the bar under its
    // own title. Without script the server names it from its address.
    document.addEventListener('submit', e => {
        const form = e.target;
        if (!(form instanceof HTMLFormElement) || !form.hasAttribute('data-pin')) return;
        const name = form.querySelector('input[name="name"]');
        if (name && !name.value) name.value = document.title.replace(/\s*·\s*OpenBook\s*$/, '').trim().slice(0, 40);
    });
    document.addEventListener('submit', e => {
        const form = e.target;
        if (form instanceof HTMLFormElement && form.hasAttribute('data-needs-saved') && unsaved
            && !window.OpenBookConfirm.before(form, e.submitter, document.getElementById('ob-confirm')?.dataset.unsaved)) {
            e.preventDefault();
            e.stopImmediatePropagation();
            return;
        }
        if (!(form instanceof HTMLFormElement) || form.method !== 'post' || form.target === '_blank'
            || e.submitter?.formTarget === '_blank' || form.hasAttribute('data-print-form')
            // Scans follow each other quickly, and each has an id of its own (scan.js).
            || form.hasAttribute('data-scan-send')) return;
        const at = posted.get(form);
        if (at && Date.now() - at < resubmitAfter) {
            e.preventDefault();
            e.stopImmediatePropagation();
            return;
        }
        posted.set(form, Date.now());
    }, true);
    // The second click of a double click on a save button, for interactive pages: a quick server has finished the first
    // by then, so the page's own busy flag is off again. "Add line" buttons aren't saves, so two quick clicks there still count.
    window.addEventListener('click', e => {
        if (e.detail < 2 || !(e.target instanceof Element)) return;
        const button = e.target.closest('button');
        if (button && (button.type === 'submit' || button.closest('.actions'))) {
            e.preventDefault();
            e.stopImmediatePropagation();
        }
    }, true);
    // A page that came back (Back button, enhanced navigation) starts again.
    const startAgain = () => { posted = new WeakMap(); unsaved = false; };
    window.addEventListener('pageshow', startAgain);
    window.Blazor?.addEventListener?.('enhancedload', startAgain);

    document.addEventListener('keydown', e => {
        // Shift on its own is the start of typing ?, not a key of a g or n pair.
        if (['Shift', 'Control', 'Alt', 'Meta', 'CapsLock'].includes(e.key)) return;
        // Ctrl/Cmd + Enter: submit the form you're in, from any field (quick entry everywhere).
        if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
            const form = e.target instanceof Element ? e.target.closest('form') : null;
            // Before the last step of a form in steps, as Enter does: on to the next one.
            const next = form?.querySelector('[data-step-forward]:not([hidden])');
            if (form) { e.preventDefault(); if (!e.repeat) { if (next) next.click(); else form.requestSubmit(); } return; }
            // An interactive form has no form element, just its save button, which may be waiting for the field
            // being typed in: leaving the field sends its value, and the button comes alive once that's back.
            const save = () => [...document.querySelectorAll('.actions button:not(.secondary):not(.link)')].find(b => !b.closest('[data-scan-camera]'));
            if (save()) {
                e.preventDefault();
                if (e.repeat) return;
                if (document.activeElement instanceof HTMLElement) document.activeElement.blur();
                let tries = 0;
                const press = () => {
                    const button = save();
                    if (button && !button.disabled) button.click();
                    else if (button && ++tries < 30) setTimeout(press, 50);
                };
                setTimeout(press, 50);
            }
            return;
        }
        if (e.altKey && (e.key === 'q' || e.key === 'Q')) {
            const first = document.querySelector('[data-quick-first], .quick-entry input:not([type=hidden])');
            if (first) { e.preventDefault(); first.focus(); }
            return;
        }
        clearTimeout(leaving);
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        const since = e.timeStamp - lastCharacter;
        if (e.key.length === 1) lastCharacter = e.timeStamp;
        else if (e.key === 'Escape') lastCharacter = -Infinity;
        if (isTyping(document.activeElement)) return;
        if (e.repeat || !singleKeysOn()) return;
        // Part of a run: neither a pair nor a key of its own.
        if (since < (pending ? pairGap : pauseBefore)) { pending = null; return; }

        if (pending) {
            // g + ?: the guide's chapter for this page (the top bar's Help link knows which).
            const helpLink = pending === 'g' && e.key === '?' ? document.querySelector('a.help-topic') : null;
            // g + 1 to 9: that page on the person's top bar, counted after Home, whether it shows or sits in More.
            const onBar = pending === 'g' && /^[1-9]$/.test(e.key) ? barPages()[Number(e.key) - 1] : null;
            const url = helpLink ? helpLink.getAttribute('href')
                : onBar ? onBar.getAttribute('href')
                : (pending === 'g' ? go : create)[e.key.toLowerCase()];
            pending = null;
            if (url) { e.preventDefault(); leaving = setTimeout(() => { location.href = url; }, pauseAfter); }
            return;
        }
        if (e.key === '/') {
            // The page's own search box, or else the Go to box (the top bar's only box since 2026-12-21).
            const search = document.querySelector('form.search input');
            const goTo = document.querySelector('[data-goto-open]');
            if (search) { e.preventDefault(); search.focus(); search.select(); }
            else if (goTo) { e.preventDefault(); goTo.click(); }
        } else if (e.key === '?') {
            e.preventDefault();
            toggleHelp();
        } else if (e.key === 'g' || e.key === 'n') {
            pending = e.key;
            clearTimeout(pendingTimer);
            pendingTimer = setTimeout(() => { pending = null; }, 1500);
        }
    });

    // The top bar in the bar style (<nav data-bar>, 2026-12-17) stays within the rows the person chose (data-bar-rows, 1
    // to 3, 2026-12-21; phones always one): the last pages that don't fit move into More ▾, in their order, and come back
    // when there's room again. Home, More, Settings and the pin button always show. Without script the bar wraps as
    // before (on phones its row scrolls sideways).
    const barPages = () => [...document.querySelectorAll('nav[data-bar] a.bar-entry')];
    const fitBar = () => {
        const nav = document.querySelector('nav[data-bar]');
        const more = nav?.querySelector(':scope > [data-bar-more]');
        const pages = more?.querySelector('[data-bar-more-pages]');
        const summary = more?.querySelector('summary');
        if (!nav || !pages || !summary) return;
        // Measured closed, so its open list doesn't count as overflow.
        const wasOpen = more.open;
        more.open = false;
        for (const link of [...pages.children]) nav.insertBefore(link, more);
        more.hidden = true;
        const phone = window.matchMedia('(max-width: 760px)').matches;
        const rows = phone ? 1 : Math.min(3, Math.max(1, parseInt(nav.dataset.barRows || '1', 10) || 1));
        nav.classList.add('bar-fitted');
        nav.classList.toggle('bar-wraps', rows > 1);
        // Measured by where the items end, not scrollWidth: the top bar clips what sticks out past the screen (app.css),
        // so the page never scrolls sideways in the moment between a resize and the next fit. With more than one row,
        // the items wrap, and the bar overflows once they start a row past the last one allowed.
        // With more than one row, the bar overflows once it's taller than that many of its tallest item, with the gaps
        // between rows: what the items look like inside a row doesn't matter, only how far the bar has wrapped.
        const tooTall = () => {
            const shown = [...nav.children].filter(child => !child.hidden).map(child => child.getBoundingClientRect().height);
            const line = Math.max(0, ...shown);
            const gap = parseFloat(getComputedStyle(nav).rowGap) || 0;
            return nav.getBoundingClientRect().height > rows * line + (rows - 1) * gap + 2;
        };
        const overflows = () => {
            const end = nav.getBoundingClientRect().right;
            if ([...nav.children].some(child => !child.hidden && child.getBoundingClientRect().right > end + 1)) return true;
            return rows > 1 && tooTall();
        };
        if (overflows()) {
            more.hidden = false;
            const shown = [...nav.querySelectorAll(':scope > a.bar-entry')];
            while (shown.length && overflows()) pages.prepend(shown.pop());
        }
        // More reads as the current place when the page open is one of its own.
        const current = !!pages.querySelector('a.active');
        summary.classList.toggle('active', current);
        if (current) summary.setAttribute('aria-current', 'page'); else summary.removeAttribute('aria-current');
        more.open = wasOpen && !more.hidden;
    };
    let fitPending = false;
    const fitSoon = () => {
        if (fitPending) return;
        fitPending = true;
        requestAnimationFrame(() => { fitPending = false; fitBar(); });
    };
    window.addEventListener('resize', fitBar);
    document.fonts?.ready?.then(fitSoon);

    // Filter boxes (<input data-filter="#list">): hide the list's [data-filter-item]s that don't contain every word typed
    // (their text plus data-keywords), groups ([data-filter-group]) left empty, and show [data-filter-empty] when nothing
    // matches. Links that jump to a group (<a data-filter-jump="group id">) hide with their group. Without script the whole
    // list simply shows.
    document.addEventListener('input', e => {
        const box = e.target;
        if (!(box instanceof HTMLInputElement) || !box.dataset.filter) return;
        const list = document.querySelector(box.dataset.filter);
        if (!list) return;
        const words = box.value.toLowerCase().split(/\s+/).filter(w => w);
        let shown = 0;
        for (const item of list.querySelectorAll('[data-filter-item]')) {
            const text = (item.textContent + ' ' + (item.dataset.keywords || '')).toLowerCase();
            const match = words.every(w => text.includes(w));
            item.hidden = !match;
            if (match) shown++;
        }
        for (const group of list.querySelectorAll('[data-filter-group]')) {
            group.hidden = !group.querySelector('[data-filter-item]:not([hidden])');
            // A folded group (<details>) opens while a search finds something in it.
            if (group instanceof HTMLDetailsElement && words.length && !group.hidden) group.open = true;
        }
        for (const jump of document.querySelectorAll('[data-filter-jump]')) {
            const group = document.getElementById(jump.dataset.filterJump);
            if (group && list.contains(group)) jump.hidden = group.hidden;
        }
        const empty = list.parentElement?.querySelector('[data-filter-empty]');
        if (empty) empty.hidden = shown > 0;
    });

    // Parts of a form that only matter for some choices (<x data-shown-by="#select" data-shown-for="A B">): shown while
    // the select has one of those values. Without script everything shows, which still works.
    const showChosen = () => {
        for (const part of document.querySelectorAll('[data-shown-by]')) {
            const select = document.querySelector(part.dataset.shownBy);
            if (select) part.hidden = !(part.dataset.shownFor || '').split(' ').includes(select.value);
        }
    };
    document.addEventListener('change', e => {
        if (e.target instanceof HTMLSelectElement && document.querySelector('[data-shown-by]')) showChosen();
    });

    // Installable app: the service worker caches static files and shows an offline page (never your data).
    if ('serviceWorker' in navigator && window.isSecureContext)
        navigator.serviceWorker.register('/sw.js').catch(() => { });

    // A wide table (.table-wrap) or a long sample (pre) scrolls inside its box: while it does, the box takes keyboard focus, so the arrow keys
    // scroll it, and is named after the heading above it. A box that fits the screen stays out of the tab order.
    const plain = el => el?.textContent.replace(/\s+/g, ' ').trim() || '';
    const headingBefore = el => {
        for (let node = el; node && node !== document.body; node = node.parentElement) {
            for (let prev = node.previousElementSibling; prev; prev = prev.previousElementSibling) {
                const heading = /^H[1-6]$/.test(prev.tagName) ? prev : prev.querySelector?.('h1, h2, h3, h4, h5, h6');
                if (plain(heading)) return plain(heading);
            }
        }
        return plain(document.querySelector('h1')) || document.title;
    };
    const reachScrolling = () => {
        for (const wrap of document.querySelectorAll('.table-wrap, pre')) {
            const scrolls = wrap.scrollWidth > wrap.clientWidth + 1;
            if (scrolls && !wrap.hasAttribute('tabindex')) {
                wrap.setAttribute('tabindex', '0');
                wrap.setAttribute('role', 'region');
                // Two boxes under one heading are numbered: each region on a page needs a name of its own.
                const name = plain(wrap.querySelector('caption')) || headingBefore(wrap);
                // A section named by that same heading counts too, so its table is numbered as well.
                const taken = new Set([...document.querySelectorAll('[role="region"][aria-label]')].map(r => r.getAttribute('aria-label'))
                    .concat([...document.querySelectorAll('section[aria-labelledby]')].map(s => plain(document.getElementById(s.getAttribute('aria-labelledby'))))));
                let label = name;
                for (let n = 2; taken.has(label); n++) label = `${name} (${n})`;
                wrap.setAttribute('aria-label', label);
                wrap.dataset.scrollFocus = '';
            } else if (!scrolls && 'scrollFocus' in wrap.dataset) {
                wrap.removeAttribute('tabindex');
                wrap.removeAttribute('role');
                wrap.removeAttribute('aria-label');
                delete wrap.dataset.scrollFocus;
            }
        }
    };
    let reachPending = false;
    const reachSoon = () => {
        if (reachPending) return;
        reachPending = true;
        requestAnimationFrame(() => { reachPending = false; reachScrolling(); });
    };
    window.addEventListener('resize', reachSoon);
    // Interactive pages draw their tables after loading.
    new MutationObserver(reachSoon).observe(document.body, { childList: true, subtree: true });

    // A link to a part of a page that sits in a folded section (a record page's "More about…", 2026-12-21) opens the
    // sections around it, so the part is shown and scrolled to.
    const openTarget = () => {
        const id = decodeURIComponent((location.hash || '').slice(1));
        const target = id ? document.getElementById(id) : null;
        if (!target) return;
        let opened = false;
        for (let d = target.closest('details:not([open])'); d; d = d.parentElement?.closest('details:not([open])')) {
            d.open = true;
            opened = true;
        }
        if (opened) target.scrollIntoView();
    };
    window.addEventListener('hashchange', openTarget);
    // Blazor scrolls to a part of the page it's on without a hashchange, and leaves the focus on the link: open the part,
    // and put the focus there, so Tab and a screen reader go on from it (Skip to content, Void this invoice).
    document.addEventListener('click', e => {
        const link = e.target instanceof Element ? e.target.closest('a[href*="#"]') : null;
        if (!link || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey || link.target
            || link.pathname !== location.pathname || link.search !== location.search) return;
        setTimeout(() => {
            openTarget();
            const target = link.hash === location.hash ? document.getElementById(decodeURIComponent(link.hash.slice(1))) : null;
            if (!target) return;
            const into = target instanceof HTMLDetailsElement ? target.querySelector('summary') : target;
            if (into === target && !target.hasAttribute('tabindex')) target.setAttribute('tabindex', '-1');
            into?.focus({ preventScroll: true });
        });
    });

    // A refused save inside a folded section (a void form's reason, an option under More options) opens that section,
    // so the message isn't hidden.
    const openRefused = () => {
        document.querySelectorAll('details:not([open])').forEach(d => {
            if (d.querySelector(':scope .validation-message, :scope .alert.error')) d.open = true;
        });
    };

    // A click anywhere in a tick box's own cell ticks it: the box is a small target, the cell a big one.
    document.addEventListener('click', e => {
        const cell = e.target instanceof Element ? e.target.closest('td.check, th.check, td.select-col, th.select-col') : null;
        if (!cell || e.target.closest('a, button, input, select, textarea, label, summary')) return;
        const ticks = cell.querySelectorAll('input[type=checkbox]:enabled');
        if (ticks.length === 1) ticks[0].click();
    });

    // A panel over the page (+ Add, Change a product) says it's modal: while one is open, nothing behind it can be
    // reached with Tab, by voice or by a stray click, Esc closes it wherever the focus went, and closing puts the focus
    // back where it was. A <dialog> looks after itself, and the messages at the end of the page stay in reach.
    let heldBy = null;
    let heldFrom = null;
    const holdBehind = () => {
        const panels = document.querySelectorAll('.quick-add-backdrop');
        const panel = panels[panels.length - 1] || null;
        if (!panel && !heldBy) return;
        if (!heldBy) heldFrom = document.activeElement;
        const behind = new Set();
        for (let node = panel; node && node !== document.body; node = node.parentElement)
            for (const other of node.parentElement?.children ?? [])
                if (other !== node && !other.matches('dialog, script, style, link, #blazor-error-ui')) behind.add(other);
        for (const el of document.querySelectorAll('[data-behind-panel]')) {
            if (behind.has(el)) continue;
            el.inert = false;
            el.removeAttribute('data-behind-panel');
        }
        for (const el of behind) {
            if (el.inert) continue;
            el.inert = true;
            el.setAttribute('data-behind-panel', '');
        }
        const closed = heldBy && !panel;
        heldBy = panel;
        // The picker takes the focus back itself; this is for a panel opened any other way.
        if (closed) {
            const back = heldFrom;
            heldFrom = null;
            setTimeout(() => { if (back?.isConnected && (!document.activeElement || document.activeElement === document.body)) back.focus(); }, 50);
        }
    };
    new MutationObserver(holdBehind).observe(document.body, { childList: true, subtree: true });
    document.addEventListener('keydown', e => {
        if (e.key !== 'Escape' || !heldBy || heldBy.contains(document.activeElement) || document.querySelector('dialog[open]')) return;
        heldBy.querySelector('.actions button.secondary')?.click();
    });

    // Forms in steps (<div data-steps> holding <section data-step data-step-title>, first-look review 2026-12-21): one
    // step shows at a time, under "Step 1 of 3: title", with Back and Next; the form's Save row ([data-steps-save])
    // shows on the last step. Next checks the step's own boxes first. A box the browser or the server refuses opens the
    // step it's in. Without script every step shows, as one form.
    const formSteps = () => {
        for (const box of document.querySelectorAll('[data-steps="true"]:not([data-steps-ready])')) {
            box.dataset.stepsReady = '1';
            const steps = [...box.querySelectorAll(':scope > [data-step]')];
            const form = box.closest('form');
            const save = form?.querySelector('[data-steps-save]');
            if (steps.length < 2) continue;
            const head = document.createElement('p');
            head.className = 'form-step-head';
            head.setAttribute('aria-live', 'polite');
            box.prepend(head);
            const nav = document.createElement('div');
            nav.className = 'actions form-step-nav';
            const back = document.createElement('button');
            back.type = 'button'; back.className = 'secondary'; back.textContent = box.dataset.stepBack || 'Back';
            const next = document.createElement('button');
            next.type = 'button'; next.textContent = box.dataset.stepNext || 'Next'; next.dataset.stepForward = '';
            nav.append(back, next);
            box.append(nav);
            let at = 0;
            const show = i => {
                at = Math.max(0, Math.min(steps.length - 1, i));
                steps.forEach((s, n) => { s.hidden = n !== at; });
                head.textContent = (box.dataset.stepOf || 'Step {0} of {1}').replace('{0}', String(at + 1)).replace('{1}', String(steps.length))
                    + ': ' + (steps[at].dataset.stepTitle || '');
                back.hidden = at === 0;
                next.hidden = at === steps.length - 1;
                if (save) save.hidden = at !== steps.length - 1;
            };
            back.addEventListener('click', () => { show(at - 1); head.scrollIntoView({ block: 'nearest' }); });
            next.addEventListener('click', () => {
                // Only the boxes this step shows: a state's form hidden by its choice doesn't count.
                const bad = [...steps[at].querySelectorAll('input, select, textarea')].find(el => !el.closest('[hidden]') && !el.checkValidity());
                if (bad) { bad.reportValidity(); return; }
                show(at + 1);
                steps[at].querySelector('input:not([type=hidden]), select, textarea')?.focus();
            });
            // Enter presses a form's save button even while it's hidden: before the last step it goes on to the next one.
            form?.addEventListener('keydown', e => {
                if (e.key !== 'Enter' || e.defaultPrevented || e.isComposing || at === steps.length - 1) return;
                if (!(e.target instanceof HTMLInputElement) || /^(button|submit|reset|file|image)$/.test(e.target.type) || !box.contains(e.target)) return;
                e.preventDefault();
                if (!e.ctrlKey && !e.metaKey && !e.repeat) next.click();
            });
            form?.addEventListener('invalid', e => {
                const i = steps.findIndex(s => s.contains(e.target));
                if (i >= 0 && i !== at) show(i);
            }, true);
            const refused = steps.findIndex(s => s.querySelector('.validation-message, [aria-invalid="true"]'));
            show(refused >= 0 ? refused : 0);
        }
    };

    applyTheme();
    showDisplay();
    showSingleKeys();
    holdBehind();
    fitBar();
    formSteps();
    showChosen();
    reachScrolling();
    macKeys(document);
    openTarget();
    openRefused();
    if (window.Blazor && typeof window.Blazor.addEventListener === 'function') {
        window.Blazor.addEventListener('enhancedload', openTarget);
        window.Blazor.addEventListener('enhancedload', openRefused);
        window.Blazor.addEventListener('enhancedload', () => macKeys(document));
        window.Blazor.addEventListener('enhancedload', applyTheme);
        window.Blazor.addEventListener('enhancedload', showDisplay);
        window.Blazor.addEventListener('enhancedload', showSingleKeys);
        window.Blazor.addEventListener('enhancedload', fitBar);
        window.Blazor.addEventListener('enhancedload', formSteps);
        window.Blazor.addEventListener('enhancedload', showChosen);
        window.Blazor.addEventListener('enhancedload', reachScrolling);
    }
})();
