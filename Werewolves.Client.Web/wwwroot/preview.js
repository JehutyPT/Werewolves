// One writer per origin, including when Chrome has both a tab and an installed app.
// Rehearsals use their own ephemeral services and never request this lock.
function claimWindow() {
    return new Promise(resolve => {
        if (!navigator.locks) return resolve("unsupported");
        navigator.locks.request("werewolves-session", { ifAvailable: true }, lock => {
            resolve(lock ? "claimed" : "busy");
            if (!lock) return;
            window.addEventListener("pageshow", event => {
                if (event.persisted) location.reload();
            });
            return new Promise(release => window.addEventListener("pagehide", release, { once: true }));
        }).catch(() => resolve("unsupported"));
    }).catch(() => "unsupported");
}

let installer;
let installed = matchMedia("(display-mode: standalone)").matches;
let registration;
let footer;
let state = "installing";
let activationDeadline;

function show(status = state) {
    state = activationDeadline === undefined ? status : "applying";
    footer?.invokeMethodAsync("Refresh", state, Boolean(installer), installed);
}

window.addEventListener("beforeinstallprompt", event => {
    event.preventDefault();
    installer = event;
    show();
});
window.addEventListener("appinstalled", () => {
    installer = undefined;
    installed = true;
    show();
});

function observe() {
    const worker = registration.installing;
    if (!worker) {
        show(registration.waiting ? "waiting" : registration.active ? "ready" : "uncached");
        return;
    }

    show("installing");
    worker.addEventListener("statechange", () => {
        if (worker.state === "installed" && registration.active) show("waiting");
        if (worker.state === "activated") show("ready");
        if (worker.state === "redundant") show(registration.active ? "unavailable" : "uncached");
    });
}

async function register() {
    try {
        registration = await navigator.serviceWorker.register("service-worker.js", { updateViaCache: "none" });
        registration.addEventListener("updatefound", observe);
        observe();
    } catch {
        show("uncached");
    }
}

async function check() {
    if (!registration) return register();
    if (registration.waiting) return show("waiting");
    show("checking");
    try {
        await registration.update();
        if (state === "checking") show(registration.active ? "current" : "uncached");
    } catch {
        show(registration.active ? "unavailable" : "uncached");
    }
}

// No automatic reload. Only the live Landing screen that asked to activate may reload.
function apply() {
    if (!footer || state === "applying") return;
    if (!registration?.waiting) return check();
    show("applying");
    document.getElementById("app").inert = true;
    activationDeadline = setTimeout(() => cancelActivation("unavailable"), 10000);
    try {
        registration.waiting.postMessage("activate");
    } catch {
        cancelActivation("unavailable");
    }
}

function cancelActivation(reason) {
    clearTimeout(activationDeadline);
    activationDeadline = undefined;
    document.getElementById("app").inert = false;
    show(reason);
}

navigator.serviceWorker?.addEventListener("controllerchange", () => {
    if (state === "applying" && footer) {
        clearTimeout(activationDeadline);
        location.reload();
    }
});
navigator.serviceWorker?.addEventListener("message", event => {
    if (event.data === "other-windows" && state === "applying") {
        cancelActivation("busy");
    }
});

window.preview = {
    claimWindow, check, apply,
    subscribe(component) {
        footer = component;
        show();
    },
    unsubscribe() { footer = undefined; },
    async install() {
        const prompt = installer;
        installer = undefined;
        try {
            if (prompt) await prompt.prompt();
        } catch {
            // The browser's own install menu remains available.
        }
        show();
    }
};

register();
Blazor.start({ applicationCulture: "pt-PT" }).catch(() => {
    document.getElementById("blazor-error-ui").style.display = "block";
});
