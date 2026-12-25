// Typing kept through a refused save. A plain form's save that's refused comes back as a new page, which used to be
// empty. Each form sent from a signed-in page is noted in this tab (sessionStorage) and put back when the page returns
// with a message (?error=…), or after signing in again when the session had ended (?lost=1, LostPost.cs). The note is for
// one page, one person and one company (main's data-who, an opaque mark), is taken out by the next page that opens, and
// counts for half an hour. Passwords, Social Security, tax, bank and card numbers, keys and codes are never kept, nor
// anything marked data-sensitive: the page says what has to be typed again. Loaded before shortcuts.js, so form steps
// and choices are drawn from the values put back.
(() => {
    const key = 'ob-typed';
    const keepFor = 30 * 60 * 1000;
    const maxLength = 500000;

    // What a box is called, in words: "Input.BankAccountNumber" reads "input bank account number".
    const words = text => (text || '').replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/[^\p{L}\p{N}]+/gu, ' ').trim().toLowerCase();
    const secretNames = new RegExp([
        '\\b(password|passphrase|passcode|secret|token|credential|pin|ssn|ein|fein|tin|itin|iban|bic|swift|cvv|cvc|routing)s?\\b',
        'social security', '\\bbirth', 'taxpayer', '\\btax (id|identification|number)', 'employer identification',
        '\\b(api|access|private|signature|license|licence) key', '\\b(setup|security|verification|recovery|one time) code',
        '\\baccount (no|num|number|sid)s?\\b', '\\bcard (no|num|number)s?\\b', '\\bwithholding (id|no|num|number)s?\\b', '\\bdol account', '\\borigin id\\b'
    ].join('|'));
    const labelOf = field => (field.labels?.[0]?.textContent || field.getAttribute('aria-label') || '').replace(/\s+/g, ' ').trim();
    const sensitive = field => field.type === 'password' || !!field.closest('[data-sensitive]')
        || /^(cc-|one-time-code|(current|new)-password)/.test(field.getAttribute('autocomplete') || '')
        || [field.name, field.id, labelOf(field)].some(name => secretNames.test(words(name)));

    // A Social Security, tax or card number typed into a box with another name (a memo).
    const passesLuhn = digits => [...digits].reverse().reduce((sum, d, i) => {
        const n = i % 2 ? d * 2 : +d;
        return sum + (n > 9 ? n - 9 : n);
    }, 0) % 10 === 0;
    const looksSecret = value => /(^|\D)(\d{3}[- ]\d{2}[- ]\d{4}|\d{2}-\d{7}|\d{9})(?!\d)/.test(value)
        || (value.match(/\d(?:[ -]?\d){12,18}/g) || []).some(run => passesLuhn(run.replace(/\D/g, '')));

    // A box ticked to say "I'm sure" is ticked again by hand.
    const surety = /^(confirm|agree|anyway)$/i;
    const boxes = form => [...form.elements].filter(field => field.name && !field.disabled
        && /^(INPUT|SELECT|TEXTAREA)$/.test(field.tagName) && !/^(hidden|submit|button|image|reset)$/.test(field.type));
    // The form's own hidden values (whose record, and its version): a form that shows something else now, or a record
    // someone changed meanwhile, isn't filled in over.
    const fixed = form => JSON.stringify([...form.elements]
        .filter(field => field.type === 'hidden' && field.name && !/^(__RequestVerificationToken|returnUrl|back|ClosingPassword)$/i.test(field.name) && !sensitive(field))
        .map(field => [field.name, field.value]));

    const read = () => { try { return JSON.parse(sessionStorage.getItem(key)); } catch { return null; } };
    const forget = () => { try { sessionStorage.removeItem(key); } catch { /* nothing kept */ } };
    const who = () => document.getElementById('main')?.dataset.who;

    document.addEventListener('submit', e => {
        const form = e.target;
        if (e.defaultPrevented || !(form instanceof HTMLFormElement) || form.method !== 'post') return;
        if (form.getAttribute('action') === '/logout') { forget(); return; }
        const person = who();
        if (!person || !form.closest('#main') || form.target === '_blank' || e.submitter?.formTarget === '_blank' || form.hasAttribute('data-print-form')) return;
        const kept = [];
        const again = [];
        const seen = {};
        for (const field of boxes(form)) {
            const at = seen[field.name] = (seen[field.name] ?? -1) + 1;
            if (field.type === 'file') {
                if (field.files?.length) again.push([field.name, at, labelOf(field)]);
            } else if (field.type === 'checkbox' || field.type === 'radio') {
                if (!sensitive(field) && !surety.test(field.name)) kept.push([field.name, at, field.checked, field.value]);
            } else if (field instanceof HTMLSelectElement) {
                if (!sensitive(field)) kept.push([field.name, at, [...field.selectedOptions].map(o => o.value)]);
            } else if (sensitive(field) || looksSecret(field.value)) {
                if (field.value) again.push([field.name, at, labelOf(field)]);
            } else kept.push([field.name, at, field.value]);
        }
        forget();
        if (kept.length + again.length === 0) return;
        const note = JSON.stringify({ who: person, at: Date.now(), page: location.pathname, action: form.getAttribute('action'), fixed: fixed(form), counts: seen, kept, again });
        if (note.length > maxLength) return;
        try { sessionStorage.setItem(key, note); } catch { /* the form just comes back empty */ }
    });

    // Puts one value back; true when it's text the person typed.
    const put = (field, value, own) => {
        if (field.type === 'checkbox' || field.type === 'radio') {
            if (field.value === own) field.checked = value === true;
            return false;
        }
        if (field instanceof HTMLSelectElement) {
            if (!Array.isArray(value)) return false;
            for (const v of value) {
                if ([...field.options].some(o => o.value === v)) continue;
                // A long list shared by many rows sits in one datalist (searchselect.js): the row holds only its choice.
                const listed = field.dataset.options ? [...document.querySelectorAll(`${field.dataset.options} option`)].find(o => o.value === v) : null;
                if (!listed) return false;
                field.add(new Option(listed.text, v));
            }
            for (const option of field.options) option.selected = value.includes(option.value);
            return false;
        }
        if (typeof value !== 'string' || field.type === 'file') return false;
        field.value = value;
        return value.trim().length > 0;
    };

    const putBack = () => {
        const note = read();
        if (!note) return;
        const person = who();
        if (!(Date.now() - note.at < keepFor)) { forget(); return; }
        // A sign-in page: whoever signs in next finds the note, or, being someone else, ends it.
        if (!person) return;
        forget();
        const query = [...new URLSearchParams(location.search).keys()];
        if (note.who !== person || note.page !== location.pathname || !query.some(name => name === 'lost' || /error$/i.test(name))) return;
        const main = document.getElementById('main');
        const form = [...main.querySelectorAll('form')].find(f => f.method === 'post' && f.getAttribute('action') === note.action && fixed(f) === note.fixed);
        if (!form) return;

        const alert = main.querySelector('.alert.error');
        const said = alert?.textContent || '';
        const byName = {};
        for (const field of boxes(form)) (byName[field.name] ??= []).push(field);
        const boxAt = (name, at) => byName[name]?.length === note.counts[name] + 1 ? byName[name][at] : null;
        let typed = 0;
        let refused = null;
        for (const [name, at, value, own] of note.kept) {
            const field = boxAt(name, at);
            if (!field || sensitive(field) || !put(field, value, own)) continue;
            typed++;
            // The box the message quotes ("'22,5x' isn't a number"): marked, and a form in steps opens at its step.
            if (!refused && [`'${value.trim()}'`, `"${value.trim()}"`].some(quoted => said.includes(quoted))) refused = field;
        }
        if (refused) {
            refused.setAttribute('aria-invalid', 'true');
            refused.addEventListener('input', () => refused.removeAttribute('aria-invalid'), { once: true });
        }
        // One the page filled in itself (a number on file) needs no second go.
        const again = note.again.filter(([name, at, label]) => label && boxAt(name, at)?.value === '').map(([, , label]) => label);
        if (typed + again.length === 0) return;
        const line = document.createElement('p');
        line.className = 'alert notice';
        line.setAttribute('role', 'status');
        line.dataset.typedBack = '';
        line.textContent = [typed ? main.dataset.typedBack : null, again.length ? `${main.dataset.typeAgain} ${again.join(', ')}.` : null].filter(Boolean).join(' ');
        if (alert) alert.after(line); else form.before(line);
    };
    putBack();
    window.Blazor?.addEventListener?.('enhancedload', putBack);
})();
