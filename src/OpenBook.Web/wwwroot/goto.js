// Go to anything (Ctrl + K, or the Go to button in the top bar): a box that finds any page, report, setting or record
// as people type and opens it. The box is drawn by GoToBox.razor (its texts are its data- attributes, in the person's
// language); its matches come from /go/find. Without script the button opens the /go page, which finds the same.
(() => {
    const box = () => document.getElementById('goto-box');
    const input = dialog => dialog.querySelector('#goto-q');
    let timer = 0;
    let controller = null;

    const open = () => {
        const dialog = box();
        if (!dialog) return;
        if (!dialog.open) dialog.showModal();
        const field = input(dialog);
        field.focus();
        field.select();
        if (field.value.trim()) find(dialog, field.value);
    };

    const close = dialog => {
        if (dialog?.open) dialog.close();
    };

    // A link of the matches, built from text only (nothing typed or found is read as markup).
    const row = place => {
        const li = document.createElement('li');
        const a = document.createElement('a');
        a.href = place.href;
        const label = document.createElement('span');
        label.className = 'goto-label';
        label.textContent = place.label;
        const where = document.createElement('span');
        where.className = 'goto-where';
        where.textContent = place.where;
        a.append(label, where);
        li.append(a);
        return li;
    };

    const group = (heading, places) => {
        const section = document.createElement('section');
        const h = document.createElement('h3');
        h.className = 'goto-heading';
        h.textContent = heading;
        const list = document.createElement('ul');
        list.className = 'goto-results';
        list.setAttribute('aria-label', heading);
        places.forEach(p => list.append(row(p)));
        section.append(h, list);
        return section;
    };

    const show = (dialog, found) => {
        const body = dialog.querySelector('#goto-list');
        const status = dialog.querySelector('#goto-status');
        const t = dialog.dataset;
        body.replaceChildren();
        const count = found.places.length + found.records.length;
        if (count === 0) {
            const p = document.createElement('p');
            p.className = 'goto-nothing';
            p.textContent = t.gotoNothing;
            body.append(p);
            status.textContent = t.gotoNothing;
            return;
        }
        if (found.nothingMatched) {
            // Nothing matched: say so, then offer where to look next (the guide, settings, the AI guide).
            const p = document.createElement('p');
            p.className = 'goto-nothing';
            p.textContent = t.gotoNothing;
            body.append(p);
        }
        if (found.places.length) body.append(group(t.gotoPlaces, found.places));
        if (found.records.length) body.append(group(t.gotoRecords, found.records));
        body.querySelector('.goto-results a')?.classList.add('goto-first');
        const all = document.createElement('a');
        all.className = 'goto-all';
        all.href = '/go?q=' + encodeURIComponent(found.query);
        all.textContent = t.gotoAll;
        const p = document.createElement('p');
        p.append(all);
        body.append(p);
        status.textContent = (t.gotoCount || '{0}').replace('{0}', String(count));
    };

    const failed = dialog => {
        const body = dialog.querySelector('#goto-list');
        const p = document.createElement('p');
        p.className = 'goto-nothing';
        p.textContent = dialog.dataset.gotoFailed;
        body.replaceChildren(p);
        dialog.querySelector('#goto-status').textContent = dialog.dataset.gotoFailed;
    };

    const find = async (dialog, text) => {
        const query = text.trim();
        controller?.abort();
        if (!query) {
            dialog.querySelector('#goto-list').replaceChildren();
            dialog.querySelector('#goto-status').textContent = '';
            return;
        }
        controller = new AbortController();
        const signal = controller.signal;
        try {
            const response = await fetch(dialog.dataset.gotoUrl + '?q=' + encodeURIComponent(query),
                { signal, headers: { Accept: 'application/json' }, credentials: 'same-origin' });
            // A signed-out session answers with the sign-in page, not matches.
            if (!response.ok || !(response.headers.get('content-type') || '').includes('json')) throw new Error('No matches');
            const found = await response.json();
            // Only the answer for what's in the box now: a slower earlier one is dropped.
            if (signal.aborted || input(dialog).value.trim() !== query) return;
            show(dialog, found);
        } catch (error) {
            if (!signal.aborted) failed(dialog);
        }
    };

    document.addEventListener('input', e => {
        if (!(e.target instanceof HTMLInputElement) || e.target.id !== 'goto-q') return;
        const dialog = e.target.closest('dialog');
        // Until the matches for the new text are in, Enter opens the /go page rather than an old first match.
        dialog.querySelector('#goto-list a.goto-first')?.classList.remove('goto-first');
        clearTimeout(timer);
        timer = setTimeout(() => find(dialog, e.target.value), 150);
    });

    document.addEventListener('click', e => {
        if (!(e.target instanceof Element)) return;
        const opener = e.target.closest('[data-goto-open]');
        if (opener && box()) {
            e.preventDefault();
            open();
            return;
        }
        const dialog = box();
        if (!dialog?.open) return;
        // The Close button, or a click on the dimmed page around the box.
        if (e.target.closest('[data-goto-close]') || e.target === dialog) {
            close(dialog);
            return;
        }
        // A match: the box closes, and the link goes on as any link does.
        if (e.target.closest('#goto-list a')) close(dialog);
    });

    document.addEventListener('keydown', e => {
        if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && (e.key === 'k' || e.key === 'K')) {
            // In an email's message box, Ctrl + K makes a link (email.js).
            if (e.target instanceof Element && e.target.closest('[data-email-body]')) return;
            const dialog = box();
            if (!dialog) return;
            e.preventDefault();
            if (dialog.open) close(dialog); else open();
            return;
        }
        const dialog = box();
        if (!dialog?.open || !(e.target instanceof Element) || !dialog.contains(e.target)) return;
        const links = [...dialog.querySelectorAll('#goto-list .goto-results a')];
        const at = links.indexOf(document.activeElement);
        if (e.key === 'ArrowDown') {
            e.preventDefault();
            (links[at + 1] || links[at])?.focus();
        } else if (e.key === 'ArrowUp') {
            e.preventDefault();
            if (at <= 0) input(dialog).focus(); else links[at - 1].focus();
        } else if (e.key === 'Enter' && e.target.id === 'goto-q') {
            // The first match, once the matches are for what's typed; until then the form opens the /go page.
            const first = dialog.querySelector('#goto-list a.goto-first');
            if (first) {
                e.preventDefault();
                close(dialog);
                first.click();
            }
        }
    });
})();
