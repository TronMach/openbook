// The bar that asks before something is voided, removed or sent (ConfirmBar.razor draws it, in the person's language).
// The browser's own OK box could open with OK right under a resting pointer or gaze. This bar opens in the half of the
// window away from the button just pressed, its two choices stand far apart, the one that goes on takes no press in the
// first moment, and the focus starts on going back. Without the bar on the page, the browser's box asks as before.
(() => {
    const wait = 700;
    let answer = null;
    let timer = 0;
    // Buttons and forms whose question was just answered yes: their next press goes through.
    const agreed = new WeakSet();

    const bar = () => document.getElementById('ob-confirm');

    const finish = yes => {
        const done = answer;
        answer = null;
        clearTimeout(timer);
        const dialog = bar();
        if (dialog?.open) dialog.close();
        done?.(yes);
    };

    // What the button that goes on says: the pressed button's own words, "Void this invoice".
    const wordsOf = asker => {
        const text = (asker?.getAttribute?.('aria-label') || asker?.textContent || asker?.value || '').replace(/\s+/g, ' ').trim();
        return text.length > 1 && text.length <= 60 ? text : null;
    };

    const ask = (question, asker) => {
        const dialog = bar();
        if (!dialog || typeof dialog.showModal !== 'function') return Promise.resolve(window.confirm(question));
        finish(false);
        dialog.querySelector('[data-confirm-question]').textContent = question;
        const yes = dialog.querySelector('[data-confirm-yes]');
        yes.textContent = wordsOf(asker) || dialog.dataset.yes;
        yes.disabled = true;
        const at = asker?.getBoundingClientRect?.();
        dialog.classList.toggle('at-top', !!at && at.top + at.height / 2 > window.innerHeight / 2);
        dialog.showModal();
        dialog.querySelector('[data-confirm-no]').focus();
        timer = setTimeout(() => { yes.disabled = false; }, wait);
        return new Promise(resolve => { answer = resolve; });
    };

    document.addEventListener('click', e => {
        if (!(e.target instanceof Element)) return;
        if (e.target.closest('#ob-confirm [data-confirm-yes]')) finish(true);
        else if (e.target.closest('#ob-confirm [data-confirm-no]')) finish(false);
    });
    // Esc, or anything else that closes it, goes back.
    document.addEventListener('close', e => { if (e.target === bar()) finish(false); }, true);

    // A button that asks first. The question is data, so a name in it (a file's, say) can never run as script: an
    // inline onclick builds JavaScript from it, and HTML encoding doesn't stop that.
    window.addEventListener('click', e => {
        const asker = e.target instanceof Element ? e.target.closest('[data-confirm]') : null;
        if (!asker?.dataset.confirm) return;
        if (agreed.delete(asker)) return;
        e.preventDefault();
        e.stopImmediatePropagation();
        // A form with a box still to fill in says so before the question, not after it.
        const form = asker.form;
        if (form && asker.type === 'submit' && !form.noValidate && !asker.formNoValidate && !form.reportValidity()) return;
        ask(asker.dataset.confirm, asker).then(yes => {
            if (!asker.isConnected) return;
            if (!yes) { asker.focus(); return; }
            agreed.add(asker);
            asker.click();
            agreed.delete(asker);
        });
    }, true);

    window.OpenBookConfirm = {
        ask,
        // For a form already being sent: asks, then sends it again the way it was going.
        before(form, submitter, question) {
            if (agreed.delete(form)) return true;
            ask(question, submitter).then(yes => {
                if (!form.isConnected) return;
                if (!yes) { submitter?.focus(); return; }
                agreed.add(form);
                form.requestSubmit(submitter ?? undefined);
                agreed.delete(form);
            });
            return false;
        },
    };
})();
