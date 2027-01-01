// The browser owns pointer capture and the temporary preview. Only a drop reaches the Lobby.
Blazor.registerCustomEventType('rosterdrop', {
    createEventArgs: event => event.detail
});

document.addEventListener('pointerdown', event => {
    if (!event.isPrimary || event.button !== 0) return;
    const grip = event.target.closest('.ww-roster-grip');
    if (!grip) return;
    const list = grip.closest('ol');
    const rows = [...list.children];
    if (rows.length < 2 || list.classList.contains('is-reordering')) return;

    const row = grip.closest('li');
    const from = rows.indexOf(row);
    const order = rows.map(item => item.dataset.playerId);
    const shell = list.closest('.ww-setup');
    const header = shell.querySelector('.ww-lobby-header');
    const footer = shell.querySelector('footer');
    const scroller = getComputedStyle(shell).overflowY === 'auto' ? shell : document.scrollingElement;
    const { pointerId, clientY: startY } = event;
    let x = event.clientX, y = startY;
    let frame, target = null;
    const listeners = new AbortController();
    const options = { signal: listeners.signal };

    event.preventDefault();
    grip.setPointerCapture(pointerId);
    grip.addEventListener('pointermove', move, options);
    grip.addEventListener('pointerup', release, options);
    grip.addEventListener('pointercancel', cancel, options);
    grip.addEventListener('lostpointercapture', cancel, options);
    window.addEventListener('blur', cancel, options);
    window.addEventListener('keydown', e => { if (e.key === 'Escape') cancel(); }, options);

    function move(e) {
        if (e.pointerId !== pointerId) return;
        x = e.clientX;
        y = e.clientY;
        if (!frame && Math.abs(y - startY) >= 5) {
            list.classList.add('is-reordering');
            row.classList.add('is-dragging');
            row.dataset.dragName = row.querySelector('.ww-player-name').textContent;
            preview();
        }
    }

    function destination() {
        const bounds = list.getBoundingClientRect();
        if (x < bounds.left || x > bounds.right || y < Math.max(header.getBoundingClientRect().bottom, bounds.top) ||
            y > bounds.bottom || y >= footer.getBoundingClientRect().top || y >= innerHeight) return null;
        // The gaps between rows belong to the closer seat.
        const step = center(rows[1]) - center(rows[0]);
        return rows[Math.round((y - center(rows[0])) / step)] ?? null;
    }

    function center(item) {
        const rect = item.getBoundingClientRect();
        return rect.top + rect.height / 2;
    }

    function preview() {
        if (!list.isConnected || rows.some((item, i) => list.children[i] !== item) ||
            list.children.length !== rows.length) return cancel();

        const top = Math.max(0, header.getBoundingClientRect().bottom);
        const bottom = Math.min(innerHeight, footer.getBoundingClientRect().top);
        const bounds = list.getBoundingClientRect();
        // Keep the first and last insertion lines clear of the sticky header and footer.
        if (x >= bounds.left && x <= bounds.right) {
            if (y < top + 32 && bounds.top < top + 8)
                scroller.scrollTop -= Math.min(top + 8 - bounds.top, 10, (top + 32 - y) / 3);
            else if (y > bottom - 32 && bounds.bottom > bottom - 8)
                scroller.scrollTop += Math.min(bounds.bottom - bottom + 8, 10, (y - bottom + 32) / 3);
        }

        const next = destination();
        if (target !== next) {
            target?.classList.remove('drop-before', 'drop-after');
            target = next;
            if (target && target !== row)
                target.classList.add(rows.indexOf(target) < from ? 'drop-before' : 'drop-after');
        }
        const previewY = Math.max(top + 20, Math.min(bottom - 20, y));
        row.style.setProperty('--drag-offset', (previewY - center(row)) + 'px');
        frame = requestAnimationFrame(preview);
    }

    function cancel() {
        listeners.abort();
        cancelAnimationFrame(frame);
        if (grip.hasPointerCapture(pointerId)) grip.releasePointerCapture(pointerId);
        list.classList.remove('is-reordering');
        row.classList.remove('is-dragging');
        delete row.dataset.dragName;
        row.style.removeProperty('--drag-offset');
        target?.classList.remove('drop-before', 'drop-after');
    }

    function release(e) {
        if (e.pointerId !== pointerId) return;
        x = e.clientX;
        y = e.clientY;
        const to = frame ? rows.indexOf(destination()) : -1;
        cancel();
        if (to >= 0 && to !== from)
            list.dispatchEvent(new CustomEvent('rosterdrop', { bubbles: true, detail: { from, to, order } }));
    }
});
