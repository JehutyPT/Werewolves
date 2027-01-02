(() => {
    let keepAwake = false;
    let wakeLock;
    let requesting = false;

    async function syncWakeLock() {
        try {
            if (!keepAwake || document.hidden) {
                const previous = wakeLock;
                wakeLock = null;
                await previous?.release();
            } else if (navigator.wakeLock && !requesting && (!wakeLock || wakeLock.released)) {
                requesting = true;
                try {
                    wakeLock = await navigator.wakeLock.request("screen");
                } finally {
                    requesting = false;
                }
                // The Moderator may have left gameplay while permission was pending.
                if (!keepAwake || document.hidden) await syncWakeLock();
            }
        } catch {
            // Power saving and browser policies can deny this optional request.
        }
    }

    document.addEventListener("visibilitychange", syncWakeLock);

    function createPlayer(bytes) {
        const audio = new Audio();
        const url = URL.createObjectURL(new Blob([bytes]));
        audio.src = url;
        const listeners = new AbortController();
        const options = { signal: listeners.signal };
        let wanted = false;

        function play() {
            wanted = true;
            if (document.hidden) return;
            if (!audio.loop) audio.currentTime = 0;
            // play() can be denied on launch or interrupted by a new cue.
            audio.play().catch(() => {});
        }

        function stop() {
            wanted = false;
            audio.pause();
        }

        function resumeLoop() {
            if (wanted && audio.loop && audio.paused) play();
        }

        // A gesture can unlock a blocked loop. One-shot effects always require a new press.
        document.addEventListener("click", resumeLoop, options);
        document.addEventListener("keydown", resumeLoop, options);
        document.addEventListener("visibilitychange", () => {
            if (document.hidden) audio.pause();
            else resumeLoop();
        }, options);

        return {
            audio, play, stop,
            dispose() {
                listeners.abort();
                stop();
                audio.removeAttribute("src");
                audio.load();
                URL.revokeObjectURL(url);
            }
        };
    }

    window.werewolvesDevice = {
        createPlayer,
        keepAwake(value) {
            keepAwake = value;
            void syncWakeLock();
        },
        vibrate(milliseconds) {
            try {
                if (!document.hidden) navigator.vibrate?.(milliseconds);
            } catch {
                // Browser policy may deny vibration even after a gesture.
            }
        }
    };
})();
