// Line grids (table.entry: invoice, bill, journal and order lines; L20 E3). Up and Down go to the same column one row up
// or down; Left and Right go to the next box only at the edge of the text; Enter in a picker chooses and goes on to the
// line's quantity (or amount); Ctrl + Delete removes the line, Alt + Up / Down moves it, Ctrl + D copies it, Ctrl + E
// opens the panel that changes its item (L20 E5; the focus comes back to the same box when it closes). The page
// keeps the lines: this only moves the focus and presses the row's buttons (LineActions). Pickers' lists keep their own
// keys while open (searchselect.js); in a grid a closed list opens on typing, a click or Alt + Down.
(() => {
    const boxSelector = 'input:not([type="hidden"]):not([hidden]), select, textarea';

    const rowOf = el => el instanceof Element ? el.closest('table.entry > tbody > tr') : null;
    const rows = table => [...table.tBodies[0]?.rows ?? []];
    const boxes = row => [...row.querySelectorAll(boxSelector)].filter(b => !b.disabled && b.offsetParent !== null);
    const cellIndex = el => el.closest('td')?.cellIndex ?? -1;

    // The box in a row nearest a column: the one in that cell, else the nearest cell before it that has one.
    const boxAt = (row, column) => {
        for (let c = column; c >= 0; c--) {
            const cell = row.cells[c];
            const box = cell ? boxes(row).find(b => b.closest('td') === cell) : null;
            if (box) return box;
        }
        return boxes(row)[0] ?? null;
    };

    const focus = box => {
        if (!box) return false;
        box.focus();
        if (box instanceof HTMLInputElement && /^(text|search|)$/.test(box.type)) box.select();
        return true;
    };

    // After the server redraws: tries for a second, until the wanted box is there. On a slow connection the redraw can
    // come after the person has gone on to another box: the focus moves only if it's still where the key was pressed
    // (or nowhere, its box having been removed), never pulled away from where they went since. The item panel takes
    // the focus itself, so it waits with anywhere: true. With a delay, the check is made again when the delay is up: a
    // click or typing elsewhere in between keeps its focus (it once came back to the box just picked for, selected, and
    // the next keys replaced what was there).
    const whenDrawn = (find, then, anywhere = false, delay = 0) => {
        const from = document.activeElement;
        const unmoved = () => anywhere || document.activeElement === from || !document.activeElement || document.activeElement === document.body;
        let tries = 0;
        const attempt = () => {
            if (!unmoved()) return;
            const found = find();
            if (found && delay > 0) setTimeout(() => { if (unmoved() && found.isConnected) then(found); }, delay);
            else if (found) then(found);
            else if (++tries < 40) setTimeout(attempt, 25);
        };
        setTimeout(attempt, 0);
    };

    const atStart = el => !(el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) || el.type === 'checkbox'
        || (el.selectionStart === 0 && el.selectionEnd === 0);
    const atEnd = el => !(el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) || el.type === 'checkbox'
        || (el.selectionStart === el.value.length && el.selectionEnd === el.value.length);
    const listOpen = el => el.classList?.contains('search-input') && el.getAttribute('aria-expanded') === 'true';

    const press = (row, action) => {
        const button = row.querySelector(`[data-line-action="${action}"]`);
        if (!button) return false;
        // What's typed in the box reaches the page first (it's sent on change), so a copy or a move has it.
        const typing = document.activeElement;
        if ((typing instanceof HTMLInputElement && typing.type !== 'checkbox') || typing instanceof HTMLTextAreaElement)
            typing.dispatchEvent(new Event('change', { bubbles: true }));
        button.click();
        return true;
    };

    document.addEventListener('keydown', e => {
        const box = e.target;
        const row = rowOf(box);
        if (!row || e.defaultPrevented || !box.matches?.(boxSelector)) return;
        const table = row.closest('table.entry');
        const all = rows(table);
        const at = all.indexOf(row);
        const ctrl = e.ctrlKey || e.metaKey;

        // Line keys.
        if (ctrl && !e.altKey && e.key === 'Delete') {
            e.preventDefault();
            const column = cellIndex(box);
            if (press(row, 'remove'))
                whenDrawn(() => !row.isConnected && rows(table)[Math.min(at, rows(table).length - 1)], next => focus(boxAt(next, column)));
            return;
        }
        if (ctrl && !e.altKey && !e.shiftKey && (e.key === 'd' || e.key === 'D')) {
            e.preventDefault();
            const column = cellIndex(box);
            const count = all.length;
            if (press(row, 'copy'))
                whenDrawn(() => rows(table).length > count && rows(table)[at + 1], copy => focus(boxAt(copy, column)));
            return;
        }
        if (ctrl && !e.altKey && !e.shiftKey && (e.key === 'e' || e.key === 'E')) {
            // Ctrl + E is the browser's search box otherwise: kept from it on a line even without an item.
            e.preventDefault();
            if (press(row, 'edit-item')) {
                whenDrawn(() => document.querySelector('.item-panel'), panel => {
                    const back = setInterval(() => {
                        if (panel.isConnected) return;
                        clearInterval(back);
                        if (box.isConnected && (document.activeElement === document.body || !document.activeElement)) box.focus();
                    }, 100);
                }, true);
            }
            return;
        }
        if (e.altKey && !ctrl && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
            // In a picker, Alt + Down opens its list (searchselect.js) and an open list keeps its keys.
            if (box.classList.contains('search-input') && (listOpen(box) || e.key === 'ArrowDown')) return;
            e.preventDefault();
            const step = e.key === 'ArrowUp' ? -1 : 1;
            if (press(row, step < 0 ? 'up' : 'down'))
                whenDrawn(() => rows(table).indexOf(row) === at + step && row, () => { if (document.activeElement !== box) box.focus(); });
            return;
        }
        if (e.altKey || ctrl || e.shiftKey) return;

        // Moving between boxes.
        if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
            if (listOpen(box) || box instanceof HTMLTextAreaElement) return;
            e.preventDefault();
            const next = all[at + (e.key === 'ArrowUp' ? -1 : 1)];
            if (next) focus(boxAt(next, cellIndex(box)));
        } else if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
            const left = e.key === 'ArrowLeft';
            if (listOpen(box) || !(left ? atStart(box) : atEnd(box))) return;
            const order = all.flatMap(boxes);
            const next = order[order.indexOf(box) + (left ? -1 : 1)];
            if (next) { e.preventDefault(); focus(next); }
        }
    });

    // A click into a number box (quantity, rate, amount) selects what's in it, as Tab and the arrows do, so typing
    // replaces it: a click into a Qty of 1 followed by 2 once gave 21. A click in a box that has the focus already
    // places the caret as usual.
    let clicked = null;
    document.addEventListener('pointerdown', e => {
        const box = e.target;
        clicked = box instanceof HTMLInputElement && box.inputMode === 'decimal' && rowOf(box) && document.activeElement !== box ? box : null;
    }, true);
    document.addEventListener('click', e => {
        if (clicked && e.target === clicked && document.activeElement === clicked) clicked.select();
        clicked = null;
    }, true);

    // Enter in a picker chose something (searchselect.js): on to the line's quantity or amount once the row is redrawn.
    document.addEventListener('ob-picked', e => {
        const picker = e.target;
        const row = rowOf(picker);
        if (!row) return;
        const after = () => {
            const order = boxes(row);
            const from = order.indexOf(picker);
            return order.slice(from + 1).find(b => b.hasAttribute('data-after-pick')) ?? null;
        };
        // The list closes with the server's answer, which also fills in the line.
        whenDrawn(() => picker.getAttribute('aria-expanded') !== 'true' ? after() : null, focus, false, 30);
    });
})();
