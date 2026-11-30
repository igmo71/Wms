const scannerPrefix = "F8";
const scanSuffix = "Enter";
const framedKeyGapMs = 1000;
const unframedKeyGapMs = 80;
const maxPayloadLength = 64;
const orderCode = /^\d+$/;
const employeeBadge = /^[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}$/i;
const interactiveSelector = "input, textarea, select, button, a[href], [contenteditable], [tabindex], "
    + "[role='button'], [role='textbox'], [role='combobox']";

let sequence = 0;
let activeRegistration;

export function register(receiver) {
    activeRegistration?.controller.abort();
    const controller = new AbortController();
    const id = ++sequence;
    activeRegistration = { id, controller };

    const consumedKeys = new Set();
    let framed = false;
    let buffer = "";
    let lastKeyAt = 0;

    function reset() {
        framed = false;
        buffer = "";
        lastKeyAt = 0;
    }

    function consumeKeyDown(event) {
        event.preventDefault();
        event.stopImmediatePropagation();
        consumedKeys.add(event.code || event.key);
    }

    function onKeyDown(event) {
        if (event.repeat && consumedKeys.has(event.code || event.key)) {
            consumeKeyDown(event);
            return;
        }

        const now = performance.now();
        const hasModifier = event.altKey || event.ctrlKey || event.metaKey;
        if (event.key === scannerPrefix && !hasModifier && !event.shiftKey) {
            consumeKeyDown(event);
            if (!event.repeat) {
                reset();
                framed = true;
                lastKeyAt = now;
            }
            return;
        }

        if (now - lastKeyAt > (framed ? framedKeyGapMs : unframedKeyGapMs))
            reset();

        if (!framed && (hasModifier || event.isComposing || event.composedPath().some(node =>
            node instanceof Element && node.matches(interactiveSelector)))) {
            reset();
            return;
        }

        if (event.key === scanSuffix) {
            const payload = buffer;
            const complete = framed || orderCode.test(payload) || employeeBadge.test(payload);
            reset();
            if (complete && !event.repeat) {
                consumeKeyDown(event);
                receiver.invokeMethodAsync("ReceiveScanAsync", payload).catch(() => {
                    // The circuit can disconnect or navigate while a scan is being delivered.
                });
            }
            return;
        }

        if (framed) {
            consumeKeyDown(event);
            lastKeyAt = now;
            if (event.key === "Escape")
                reset();
        }

        if (event.key === "Shift")
            return;
        if (event.repeat || event.key.length !== 1 || (!framed && !/^[\da-f-]$/i.test(event.key))) {
            if (!framed)
                reset();
            return;
        }

        if (buffer.length <= maxPayloadLength)
            buffer += event.key;
        lastKeyAt = now;
    }

    function onKeyUp(event) {
        if (consumedKeys.delete(event.code || event.key)) {
            event.preventDefault();
            event.stopImmediatePropagation();
        }
    }

    const options = { capture: true, signal: controller.signal };
    window.addEventListener("keydown", onKeyDown, options);
    window.addEventListener("keyup", onKeyUp, options);
    window.addEventListener("blur", () => {
        reset();
        consumedKeys.clear();
    }, { signal: controller.signal });
    return id;
}

export function unregister(id) {
    if (activeRegistration?.id === id) {
        activeRegistration.controller.abort();
        activeRegistration = undefined;
    }
}
