(() => {
    let context;
    let enabled = true;
    let warning = "";
    const clips = new Map();
    const alerts = new Map();
    const preference = "homeapp.sound";
    const blocked = "Browser audio paused. Click anywhere or press a key to allow alerts.";
    try {
        enabled = localStorage.getItem(preference) !== "off";
    } catch (error) {
        console.warn("Sound preference unavailable. Using the default for this page.", error);
    }

    async function play(key, volume, duration, id) {
        if (!Number.isInteger(volume) || volume < 1 || volume > 100)
            throw new Error("Enter a volume from 1 to 100.");
        if (!clips.has(key)) {
            const response = await fetch(`/${key}.wav`);
            if (!response.ok) throw new Error(`Sound unavailable (${response.status})`);
            clips.set(key, await context.decodeAudioData(await response.arrayBuffer()));
        }
        if (id && !enabled) return;
        if (context.state !== "running") throw new Error(blocked);
        const source = context.createBufferSource();
        const gain = context.createGain();
        source.buffer = clips.get(key);
        gain.gain.value = volume / 100;
        source.connect(gain).connect(context.destination);
        if (!id) {
            source.start();
            return;
        }
        alerts.get(id)?.stop();
        source.loop = true;
        source.onended = () => {
            if (alerts.get(id) === source) alerts.delete(id);
        };
        source.start(0, 0, duration);
        alerts.set(id, source);
    }

    function update() {
        if (!enabled) {
            for (const source of alerts.values()) source.stop();
            alerts.clear();
        }
        const alert = document.querySelector("[data-sound-warning]");
        if (alert) {
            alert.hidden = !enabled || !warning;
            alert.textContent = warning;
        }
        const button = document.querySelector("[data-enable-sound]");
        if (!button) return;
        button.setAttribute("aria-pressed", String(enabled));
        button.textContent = enabled ? "Disable sound" : "Enable sound";
        button.parentElement.querySelector("[data-sound-status]").textContent =
            enabled ? "Sound enabled in this browser." : "Sound disabled in this browser.";
    }

    function audio() {
        if (!context) {
            context = new AudioContext();
            context.onstatechange = () => {
                warning = context.state === "running" ? "" : blocked;
                update();
            };
        }
        return context;
    }

    // Autoplay policy can leave resume() pending until a trusted user gesture.
    function unlock() {
        if (!enabled || context?.state === "running") return;
        try {
            const player = audio();
            player.resume().catch(error => {
                warning = `${blocked} ${error.message}`;
                update();
            });
            if (player.state === "suspended") {
                warning = blocked;
                update();
            }
        } catch (error) {
            warning = `Browser audio unavailable. ${error.message}`;
            update();
        }
    }

    window.initializeDeviceSound = () => {
        if (!context) unlock();
        update();
    };
    document.addEventListener("DOMContentLoaded", () => {
        Blazor.addEventListener("enhancedload", update);
        window.initializeDeviceSound();
    });
    document.addEventListener("click", unlock, true);
    document.addEventListener("keydown", unlock, true);
    window.addEventListener("storage", event => {
        if (event.key !== preference && event.key !== null) return;
        enabled = event.newValue !== "off";
        unlock();
        update();
    });

    // Start audio in the native click, before a Blazor Server round trip loses user activation.
    document.addEventListener("click", async event => {
        const button = event.target.closest("[data-enable-sound], [data-test-sound]");
        if (!button) return;
        const preview = button.dataset.testSound;
        if (!preview) {
            enabled = !enabled;
            warning = "";
            try {
                localStorage.setItem(preference, enabled ? "on" : "off");
            } catch (error) {
                console.warn("Sound preference applies only to this page.", error);
            }
            update();
            if (!enabled) return;
        }
        const status = button.parentElement.querySelector("[data-sound-status]");
        button.disabled = true;
        try {
            await audio().resume();
            await play(preview || "classic", preview ? Number(button.dataset.volume) : 40);
            if (preview) status.textContent = "Playing preview.";
        } catch (error) {
            status.textContent = `Could not play sound. Check browser audio settings. ${error.message}`;
        } finally {
            button.disabled = false;
        }
    });

    window.playDeviceSound = async (key, volume, duration, id) => {
        if (!enabled) return;
        if (context?.state !== "running") {
            warning = blocked;
            update();
            return;
        }
        try {
            if (!id || !Number.isInteger(duration) || duration < 1 || duration > 300)
                throw new Error("Invalid alert or playback duration.");
            await play(key, volume, duration, id);
            warning = "";
        } catch (error) {
            warning = `Could not play alert. ${error.message}`;
        }
        update();
    };
})();
