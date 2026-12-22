const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");
const { test } = require("node:test");
const { runInNewContext } = require("node:vm");

const source = readFileSync(join(__dirname, "../src/wwwroot/video.js"), "utf8");
const flush = () => new Promise(resolve => setImmediate(resolve));

async function watch({ events, answers = [], expected }) {
    let now = 5000, focused = false, marker, notify, frame, disconnected = false;
    const calls = [];
    const animation = {
        startTime: 0,
        currentTime: now,
        effect: { getComputedTiming: () => ({ endTime: 10000 }) }
    };
    const tiles = {
        querySelector: () => marker === undefined ? null : { dataset: { rotationReady: String(marker) } }
    };
    const tile = { parentElement: tiles, matches: () => focused };
    const ring = {
        isConnected: true,
        closest: () => tile,
        querySelector: () => ({ getAnimations: () => [animation] })
    };
    const window = {};
    runInNewContext(source, {
        window,
        document: { body: {} },
        performance: { now: () => now },
        requestAnimationFrame: callback => { frame = callback; },
        MutationObserver: class {
            constructor(callback) { this.callback = callback; }
            observe(target) { if (target === tiles) notify = this.callback; }
            disconnect() { disconnected = true; }
        }
    });
    const receiver = {
        async invokeMethodAsync(method, id, playback) {
            assert.equal(id, 7);
            if (method === "WarmRotation") {
                calls.push("warm");
                return true;
            }
            assert.equal(method, "TryAdvanceRotation");
            calls.push(playback);
            return answers.shift() ?? true;
        }
    };

    const done = window.doorVideo.watchRotation(ring, receiver, 7);
    await flush();
    for (const event of events) {
        now = event.at;
        if ("marker" in event) {
            marker = event.marker;
            notify();
        }
        if ("focus" in event) focused = event.focus;
        if ("start" in event) animation.startTime = event.start;
        animation.currentTime = event.time ?? Math.min(now - animation.startTime, 10000);
        if (event.paint) {
            assert.ok(frame, "expected a pending animation frame");
            const callback = frame;
            frame = undefined;
            callback();
        }
        await flush();
    }
    assert.deepEqual(calls, ["warm", ...expected]);
    assert.ok(disconnected, "completed rotations disconnect the readiness observer");
    await done;
}

test("delayed animation frames preserve the readiness cutoff", async () => {
    await watch({ events: [{ at: 14999, marker: 1 }, { at: 20000, paint: true }], expected: [1] });
    await watch({ events: [{ at: 15001, marker: 1 }, { at: 20000, paint: true }], expected: [null] });
});

test("focus pauses the countdown, but not the grace period after it ends", async () => {
    await watch({
        events: [
            { at: 9000, focus: true, start: null, time: 9000, paint: true },
            { at: 15000, focus: false, start: 6000, paint: true },
            { at: 20000, marker: 1, paint: true }
        ],
        expected: [1]
    });
    await watch({
        events: [
            { at: 10000, focus: true, paint: true },
            { at: 16000, marker: 1, paint: true },
            { at: 17000, focus: false, paint: true }
        ],
        expected: [null]
    });
});

test("rejecting stale readiness allows recovery only within the original grace period", async () => {
    await watch({
        events: [{ at: 10000, marker: 1, paint: true }, { at: 13000, marker: 2, paint: true }],
        answers: [false, true],
        expected: [1, 2]
    });

    await watch({
        events: [{ at: 10000, marker: 1, paint: true }, { at: 15000, paint: true }],
        answers: [false, true],
        expected: [1, null]
    });
});

test("the read-only popout traps Tab until closed and releases only focus it acquired", () => {
    const window = {};
    const document = { body: {} };
    const tile = new EventTarget();
    tile.isConnected = true;
    tile.focus = () => { document.activeElement = tile; };
    tile.blur = () => {
        document.activeElement = document.body;
        tile.dispatchEvent(new Event("blur"));
    };
    runInNewContext(source, { window, document, MutationObserver: class { observe() {} } });
    const { setPopoutFocus } = window.doorVideo;
    const keyAllowed = (key, shiftKey = false) => {
        const event = Object.assign(new Event("keydown", { cancelable: true }), { key, shiftKey });
        return tile.dispatchEvent(event);
    };

    document.activeElement = document.body;
    setPopoutFocus(tile, true);
    assert.equal(document.activeElement, tile);
    assert.equal(keyAllowed("Tab"), false);
    assert.equal(keyAllowed("Tab", true), false);
    assert.equal(keyAllowed("Escape"), true);
    setPopoutFocus(tile, false);
    assert.equal(document.activeElement, document.body);
    assert.equal(keyAllowed("Tab"), true);

    tile.focus();
    setPopoutFocus(tile, true);
    assert.equal(keyAllowed("Tab"), false);
    setPopoutFocus(tile, false);
    assert.equal(document.activeElement, tile);
    assert.equal(keyAllowed("Tab", true), true);

    tile.blur();
    setPopoutFocus(tile, true);
    tile.blur();
    tile.focus();
    setPopoutFocus(tile, false);
    assert.equal(document.activeElement, tile);
});
