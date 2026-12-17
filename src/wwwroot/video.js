window.doorVideo = (() => {
    let decoder, canvas, drawn, error, started;
    function reset(target) {
        if (decoder && decoder.state !== "closed") decoder.close();
        canvas = target;
        drawn = 0;
        error = null;
        started = performance.now();
        const context = canvas.getContext("2d");
        decoder = new VideoDecoder({
            output(frame) {
                if (canvas.width !== frame.displayWidth || canvas.height !== frame.displayHeight) {
                    canvas.width = frame.displayWidth;
                    canvas.height = frame.displayHeight;
                }
                context.drawImage(frame, 0, 0);
                frame.close();
                drawn = Date.now();
            },
            error(reason) { error = reason; }
        });
    }

    function push(key, bytes) {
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

    function capture() {
        const alert = document.getElementById("capture-error");
        alert.hidden = true;
        try {
            if (!drawn) throw new Error("No frame available");
            const link = document.createElement("a");
            link.download = `front-door-${new Date().toISOString().replace(/:/g, "-")}.jpg`;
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
    return { reset, push, capture, supported: () => typeof VideoDecoder === "function" };
})();
