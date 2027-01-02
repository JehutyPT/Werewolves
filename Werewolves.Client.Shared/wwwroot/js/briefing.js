export function scrollTop(checklist) {
    return checklist?.scrollTop ?? 0;
}

export function restore(checklist, button, top) {
    if (!checklist?.isConnected) return;
    button.focus({ preventScroll: true });
    checklist.scrollTop = top;
}

export function showNotice(checklist, id) {
    const notice = checklist?.querySelector(`[data-source="${CSS.escape(id)}"]`);
    notice?.scrollIntoView({ block: "nearest" });
}
