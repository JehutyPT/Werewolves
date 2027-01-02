// Dialog modality keeps the live screen mounted while the rules are being read.
export function show(dialog, opener) {
    if (!dialog?.isConnected) return;
    const origin = opener ?? document.activeElement;
    const header = dialog.querySelector("header");
    const resume = dialog.querySelector("footer button");
    const dismiss = () => resume.click();
    const native = typeof dialog.showModal === "function";

    // The parent also removes inert in the close render. Restore focus after that batch.
    const observer = new MutationObserver(changes => {
        for (const change of changes) {
            if (change.attributeName === "data-filtered" && change.target.dataset.filtered === "false") {
                change.target.scrollTop = Number(change.target.dataset.browseTop ?? 0);
            }
        }
        if (dialog.isConnected) return;
        observer.disconnect();
        document.documentElement.classList.remove("ww-guide-modal");
        document.removeEventListener("focusin", containFocus);
        if (origin?.isConnected) origin.focus({ preventScroll: true });
    });
    observer.observe(dialog.parentNode, { childList: true });
    observer.observe(dialog, { subtree: true, attributeFilter: ["data-filtered"] });

    // The earliest supported iOS WebViews predate both modal dialogs and inert.
    function containFocus(event) {
        if (dialog.isConnected && !dialog.contains(event.target)) header.focus({ preventScroll: true });
    }
    if (native) {
        dialog.showModal();
    } else {
        dialog.classList.add("ww-guide-fallback");
        dialog.setAttribute("open", "");
        document.addEventListener("focusin", containFocus);
        dialog.addEventListener("keydown", event => {
            if (event.key !== "Tab") return;
            const first = dialog.querySelector("button, input, summary");
            if (event.shiftKey && (event.target === first || event.target === header)) {
                event.preventDefault();
                resume.focus();
            } else if (!event.shiftKey && event.target === resume) {
                event.preventDefault();
                first.focus();
            }
        });
    }
    document.documentElement.classList.add("ww-guide-modal");
    header.focus({ preventScroll: true });

    dialog.addEventListener("cancel", event => {
        event.preventDefault();
        dismiss();
    });
    dialog.addEventListener("keydown", event => {
        if (event.key !== "Escape" || event.isComposing) return;
        event.preventDefault(); // Also dismiss from a non-empty search field.
        dismiss();
    });

    // A native dialog receives clicks on its backdrop. Ignore releases that began inside.
    function outside(event) {
        const rect = dialog.getBoundingClientRect();
        return event.target === dialog && (event.clientY < rect.top || event.clientY > rect.bottom ||
            event.clientX < rect.left || event.clientX > rect.right);
    }
    let backdrop = false;
    dialog.addEventListener("pointerdown", event => { backdrop = outside(event); });
    dialog.addEventListener("click", event => {
        if (backdrop && outside(event)) dismiss();
        backdrop = false;
        // A pointer activation does not focus buttons on Safari.
        const topic = event.target.closest("[data-topic]");
        if (topic) topic.focus({ preventScroll: true });
        if (event.target.closest(".ww-guide-filter button")) {
            dialog.querySelector("input").focus({ preventScroll: true });
        }
    });
    dialog.addEventListener("input", event => {
        if (event.target.type !== "search") return;
        const scroll = event.target.closest(".ww-guide-scroll");
        if (scroll.dataset.filtered === "false" && event.target.value.trim()) {
            scroll.dataset.browseTop = scroll.scrollTop;
        }
        if (event.target.value.trim()) scroll.scrollTop = 0;
    });
    enablePullDown(dialog, header, dismiss);
}

export function readPlace(dialog) {
    if (!dialog?.isConnected) return null;
    const scroll = dialog.querySelector(".ww-guide-scroll");
    return {
        scrollTop: scroll.scrollTop,
        browseTop: Number(scroll.dataset.browseTop ?? 0),
        detailsOpen: !!scroll.querySelector("details[open]"),
        topic: document.activeElement?.dataset.topic
    };
}

export function position(dialog, place) {
    if (!dialog?.isConnected) return;
    const scroll = dialog.querySelector(".ww-guide-scroll");
    scroll.dataset.browseTop = place?.browseTop ?? 0;
    const details = scroll.querySelector("details");
    if (details) details.open = !!place?.detailsOpen;
    const origin = place?.topic && scroll.querySelector(`[data-topic="${CSS.escape(place.topic)}"]`);
    (origin || dialog.querySelector("header")).focus({ preventScroll: true });
    scroll.scrollTop = place?.scrollTop ?? 0;
}

function enablePullDown(dialog, header, dismiss) {
    let drag;
    function start(event) {
        const target = event.target;
        if (target.closest("button, input, summary") || !dialog.contains(target)) return;
        const scroll = target.closest(".ww-guide-scroll");
        if (header.contains(target) || (scroll && scroll.scrollTop <= 0)) {
            drag = { startY: event.clientY, distance: 0 };
        }
    }

    function move(y) {
        const distance = Math.max(0, y - drag.startY);
        if (!drag.distance && distance < 6) return;
        drag.distance = distance;
        dialog.classList.add("is-pulling");
        dialog.style.transform = `translateY(${distance}px)`;
    }

    function release(commit) {
        if (!drag) return;
        const close = commit && drag.distance >= Math.min(90, dialog.offsetHeight * 0.18);
        drag = null;
        dialog.style.transform = "";
        dialog.classList.remove("is-pulling");
        if (close) dismiss();
    }

    dialog.addEventListener("pointerdown", event => {
        if (!event.isPrimary || event.button !== 0 || event.pointerType === "touch") return;
        start(event);
        if (drag) {
            event.preventDefault();
            drag.id = event.pointerId;
            dialog.setPointerCapture(event.pointerId);
        }
    });
    dialog.addEventListener("pointermove", event => {
        if (drag?.id === event.pointerId) move(event.clientY);
    });
    dialog.addEventListener("pointerup", event => {
        if (drag?.id === event.pointerId) release(true);
    });
    dialog.addEventListener("lostpointercapture", event => {
        if (drag?.id === event.pointerId) release(false);
    });

    // Keep native scrolling on the body. Claim a touch only for a downward pull from the top.
    dialog.addEventListener("touchstart", event => {
        if (event.touches.length === 1) start(event.touches[0]);
        else release(false);
    }, { passive: true });
    dialog.addEventListener("touchmove", event => {
        if (!drag) return;
        const y = event.touches[0].clientY;
        if (!event.cancelable || (y < drag.startY && !drag.distance)) {
            release(false);
            return;
        }
        if (y > drag.startY || drag.distance) {
            event.preventDefault();
            move(y);
        }
    }, { passive: false });
    dialog.addEventListener("touchend", () => release(true));
    dialog.addEventListener("touchcancel", () => release(false));
}
