// Touch implicitly captures the pointer. Release it so sliding off the button cancels the hold.
document.addEventListener("pointerdown", event => {
    const target = event.target;
    if (target.closest(".ww-hold-zone") && target.hasPointerCapture(event.pointerId)) {
        target.releasePointerCapture(event.pointerId);
    }
}, true);
