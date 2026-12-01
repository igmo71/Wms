const scannerPrefix = "F8";
const scanSuffix = "Enter";
const framedKeyGapMs = 1000;
const unframedKeyGapMs = 80;
const maxPayloadLength = 64;
const orderCode = /^\d+$/;
const employeeBadge = /^[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}$/i;
const russianHexKeys = { ф: "a", и: "b", с: "c", в: "d", у: "e", а: "f" };
const editableSelector = "input, textarea, select, [contenteditable], [role='textbox'], [role='combobox']";
const actionSelector = "button, a[href], [role='button']";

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

        if (!framed && (hasModifier || event.isComposing || matchesPath(event, editableSelector))) {
            reset();
            return;
        }

        if (event.key === scanSuffix) {
            const payload = buffer;
            const complete = framed || employeeBadge.test(payload)
                || orderCode.test(payload) && !matchesPath(event, actionSelector);
            reset();
            if (complete && !event.repeat) {
                consumeKeyDown(event);
                receiver.invokeMethodAsync("ReceiveScanAsync", payload).catch(error => {
                    if (!controller.signal.aborted)
                        console.warn("Не удалось передать скан в WMS.", error);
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
        const key = event.key.length === 1 ? russianHexKeys[event.key.toLowerCase()] ?? event.key : event.key;
        if (event.repeat || key.length !== 1 || (!framed && !/^[\da-f-]$/i.test(key))) {
            if (!framed)
                reset();
            return;
        }

        if (buffer.length <= maxPayloadLength)
            buffer += key;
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

function matchesPath(event, selector) {
    return event.composedPath().some(node => node instanceof Element && node.matches(selector));
}

export function unregister(id) {
    if (activeRegistration?.id === id) {
        activeRegistration.controller.abort();
        activeRegistration = undefined;
    }
}
