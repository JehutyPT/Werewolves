globalThis.werewolvesScreening = (() => {
    const url = new URL("screening-worker.js", document.currentScript.src);
    const pending = new Map();

    function evaluate(id, request, timeout) {
        return new Promise(resolve => {
            const deadline = performance.now() + timeout;
            const worker = new Worker(url, { type: "module" });
            const stop = () => finish(null);
            const timer = setTimeout(stop, timeout);

            function finish(reply) {
                clearTimeout(timer);
                worker.terminate();
                pending.delete(id);
                resolve(reply);
            }

            pending.set(id, stop);
            worker.onerror = worker.onmessageerror = stop;
            worker.onmessage = ({ data }) =>
                finish(typeof data === "string" && performance.now() < deadline ? data : null);
            try {
                worker.postMessage(request);
            } catch {
                stop();
            }
        });
    }

    return { evaluate, cancel: id => pending.get(id)?.() };
})();
