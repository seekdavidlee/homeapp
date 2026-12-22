window.doorVideo = (() => {
    const sessions = new Map();
    function close(canvas) {
        const active = sessions.get(canvas);
        if (active) {
            sessions.delete(canvas);
            active.lifetime.abort();
            if (active.decoder && active.decoder.state !== "closed") active.decoder.close();
            if (active.url) {
                active.video.removeAttribute("src");
                active.video.load();
                URL.revokeObjectURL(active.url);
            }
        }
    }
    new MutationObserver(() => {
        for (const canvas of sessions.keys())
            if (!canvas.isConnected) close(canvas);
    }).observe(document.body, { childList: true, subtree: true });

    function reset(canvas, video) {
        close(canvas);
        const session = { canvas, video, drawn: 0, started: performance.now(), lifetime: new AbortController() };
        sessions.set(canvas, session);
        const webCodecs = typeof VideoDecoder === "function";
        canvas.hidden = !webCodecs;
        video.hidden = webCodecs;
        if (!webCodecs)
            return window.MediaSource || window.ManagedMediaSource ? "media-source" : "unsupported";

        const context = canvas.getContext("2d");
        session.decoder = new VideoDecoder({
            output(frame) {
                if (canvas.width !== frame.displayWidth || canvas.height !== frame.displayHeight) {
                    canvas.width = frame.displayWidth;
                    canvas.height = frame.displayHeight;
                }
                context.drawImage(frame, 0, 0);
                frame.close();
                session.drawn = Date.now();
            },
            error(reason) { session.error = reason; }
        });
        return "webcodecs";
    }

    function push(canvas, key, bytes) {
        const { decoder, drawn, error, started } = sessions.get(canvas);
        if (error) throw error;
        if (drawn ? Date.now() - drawn > 6000 : performance.now() - started > 20000) return -1;
        if (decoder.state === "unconfigured") {
            if (!key) return 0;
            // Use the actual profile, constraints and level from the Annex B sequence header.
            const sps = bytes.findIndex((b, i) => i >= 3 && (b & 31) === 7 &&
                bytes[i - 1] === 1 && bytes[i - 2] === 0 && bytes[i - 3] === 0);
            if (sps < 0) throw new Error("Missing H.264 sequence header");
            const codec = "avc1." + Array.from(bytes.subarray(sps + 1, sps + 4),
                b => b.toString(16).padStart(2, "0")).join("");
            decoder.configure({ codec, optimizeForLatency: true });
        }
        if (decoder.decodeQueueSize > 30) throw new Error("Decoder overloaded");
        decoder.decode(new EncodedVideoChunk({
            type: key ? "key" : "delta", timestamp: Math.round(performance.now() * 1000), data: bytes
        }));
        return drawn;
    }

    function mediaOperation(session, target, success, failures, action) {
        return new Promise((resolve, reject) => {
            const listeners = new AbortController();
            const signal = session.lifetime.signal;
            function complete(error) {
                listeners.abort();
                signal.removeEventListener("abort", aborted);
                if (error) reject(error);
                else resolve();
            }
            const aborted = () => complete(signal.reason);
            if (signal.aborted) return aborted();
            signal.addEventListener("abort", aborted, { once: true });
            target.addEventListener(success, () => complete(), { signal: listeners.signal });
            for (const event of failures)
                target.addEventListener(event, () => complete(new Error(`Video operation failed: ${event}`)),
                    { signal: listeners.signal });
            try { action(); }
            catch (reason) { complete(reason); }
        });
    }

    async function pushMp4(canvas, codec, bytes) {
        const session = sessions.get(canvas);
        const { video } = session;
        if (session.error || video.error) throw session.error ?? new Error(video.error.message);
        if (video.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA && video.currentTime > 0 &&
            video.currentTime !== session.lastTime) {
            session.lastTime = video.currentTime;
            session.drawn = Date.now();
        }
        if (session.drawn ? Date.now() - session.drawn > 12000 : performance.now() - session.started > 20000)
            return -1;
        if (!session.buffer) {
            const mime = `video/mp4; codecs="${codec}"`;
            const Source = [window.MediaSource, window.ManagedMediaSource]
                .find(type => type?.isTypeSupported(mime));
            if (!Source) return -2;
            const source = new Source();
            video.disableRemotePlayback = true;
            session.url = URL.createObjectURL(source);
            await mediaOperation(session, source, "sourceopen", ["sourceclose"], () => { video.src = session.url; });
            source.duration = Infinity;
            session.buffer = source.addSourceBuffer(mime);
        }

        const buffer = session.buffer;
        await mediaOperation(session, buffer, "updateend", ["error", "abort"], () => buffer.appendBuffer(bytes));
        if (buffer.buffered.length) {
            const start = buffer.buffered.start(0);
            const end = buffer.buffered.end(buffer.buffered.length - 1);
            if (video.currentTime < start) video.currentTime = start;
            if (end - video.currentTime > 12) video.currentTime = end - 3;
            if (video.currentTime - start > 30)
                await mediaOperation(session, buffer, "updateend", ["error", "abort"],
                    () => buffer.remove(start, video.currentTime - 15));
        }
        if (!session.playRequested) {
            session.playRequested = true;
            video.play().catch(reason => { session.error = reason; });
        }
        return session.drawn;
    }

    function capture(button) {
        const tile = button.closest("section");
        const active = sessions.get(tile.querySelector("canvas"));
        const alert = tile.querySelector("[data-capture-error]");
        alert.hidden = true;
        try {
            if (!active?.drawn) throw new Error("No frame available");
            let { canvas } = active;
            if (!active.decoder) {
                const { video } = active;
                if (video.readyState < HTMLMediaElement.HAVE_CURRENT_DATA) throw new Error("No frame available");
                canvas = document.createElement("canvas");
                canvas.width = video.videoWidth;
                canvas.height = video.videoHeight;
                canvas.getContext("2d").drawImage(video, 0, 0);
            }
            const link = document.createElement("a");
            link.download = `snapshot-${new Date().toISOString().replace(/:/g, "-")}.jpg`;
            link.href = canvas.toDataURL("image/jpeg", 0.95);
            if (!link.href.startsWith("data:image/jpeg;")) throw new Error("JPEG encoding failed");
            document.body.append(link);
            link.click();
            link.remove();
        } catch (reason) {
            alert.hidden = false;
            console.error(reason);
        }
    }
    const popoutFocus = new WeakMap();

    function keepPopoutFocus(event) {
        if (event.key === "Tab") event.preventDefault();
    }

    function setPopoutFocus(tile, open) {
        if (!tile?.isConnected) return;
        if (open) {
            tile.addEventListener("keydown", keepPopoutFocus);
            if (document.activeElement === tile) return;
            tile.focus({ preventScroll: true });
            if (document.activeElement !== tile) return;
            const release = () => popoutFocus.delete(tile);
            popoutFocus.set(tile, release);
            tile.addEventListener("blur", release, { once: true });
        } else {
            tile.removeEventListener("keydown", keepPopoutFocus);
            const release = popoutFocus.get(tile);
            if (!release) return;
            tile.removeEventListener("blur", release);
            release();
            if (document.activeElement === tile) tile.blur();
        }
    }

    function rotationAnimation(ring) {
        const [animation] = ring.querySelector(".rotation-timer-progress").getAnimations();
        if (!animation) throw new Error("Camera rotation animation is unavailable.");
        return animation;
    }

    const nextPaint = () => new Promise(resolve => requestAnimationFrame(resolve));

    async function watchRotation(ring, receiver, id) {
        if (!ring?.isConnected) return;
        const animation = rotationAnimation(ring);
        const endTime = animation.effect.getComputedTiming().endTime;
        const grace = 5000;
        const tile = ring.closest("section");
        while (ring.isConnected &&
            (animation.currentTime < endTime - grace || tile.matches(":focus-within"))) {
            await nextPaint();
        }
        if (!ring.isConnected) return;

        const tiles = tile.parentElement;
        let readyPlayback, readyAt, rejectedPlayback;
        const readPlayback = () => {
            const marker = tiles.querySelector("[data-rotation-ready]")?.dataset.rotationReady;
            const playback = marker === undefined ? null : Number(marker);
            if (playback !== readyPlayback) {
                readyPlayback = playback;
                readyAt = performance.now();
            }
        };
        const observer = new MutationObserver(readPlayback);
        observer.observe(tiles, { subtree: true, childList: true, attributes: true, attributeFilter: ["data-rotation-ready"] });
        readPlayback();

        let start = animation.startTime;
        let deadline;
        try {
            if (!await receiver.invokeMethodAsync("WarmRotation", id)) return;
            while (ring.isConnected) {
                start = animation.startTime ?? start;
                // Use the animation timeline, not when a throttled frame first notices it ended.
                if (animation.currentTime >= endTime && start !== null) deadline ??= start + endTime + grace;
                if (deadline !== undefined && !tile.matches(":focus-within")) {
                    if (readyPlayback !== null && readyPlayback !== rejectedPlayback && readyAt <= deadline) {
                        const candidate = readyPlayback;
                        if (await receiver.invokeMethodAsync("TryAdvanceRotation", id, candidate)) return;
                        rejectedPlayback = candidate;
                    } else if (performance.now() >= deadline) {
                        await receiver.invokeMethodAsync("TryAdvanceRotation", id, null);
                        return;
                    }
                }
                await nextPaint();
            }
        } finally {
            observer.disconnect();
        }
    }

    return { reset, push, pushMp4, capture, setPopoutFocus, watchRotation };
})();
