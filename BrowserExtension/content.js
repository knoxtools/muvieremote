"use strict";

const extensionApi = globalThis.browser ?? globalThis.chrome;

if (!globalThis.__muvieRemoteContentScriptInstalled) {
    globalThis.__muvieRemoteContentScriptInstalled = true;
    extensionApi.runtime.onMessage.addListener(handleRemoteMessage);
}

function handleRemoteMessage(message) {
    if (message?.source !== "muvie-remote") {
        return;
    }

    const input = message.input;
    if (!input || !Number.isFinite(input.x) || !Number.isFinite(input.y)) {
        return;
    }

    const x = input.x / Math.max(window.devicePixelRatio || 1, 1);
    const y = input.y / Math.max(window.devicePixelRatio || 1, 1);
    const target = document.elementFromPoint(x, y) ?? document.body;
    if (input.type === "mousemove" ||
        input.type === "mousedown" ||
        input.type === "mouseup" ||
        input.type === "click") {
        const button = input.button === "right" ? 2 :
            input.button === "middle" ? 1 : 0;
        target.dispatchEvent(new MouseEvent(input.type, {
            bubbles: true,
            cancelable: true,
            clientX: x,
            clientY: y,
            button,
            buttons: input.type === "mouseup" ? 0 : (button === 0 ? 1 : 2)
        }));
        return;
    }

    if (input.type === "keydown" || input.type === "keyup") {
        const keyboardTarget = document.activeElement ?? document.body;
        keyboardTarget.dispatchEvent(new KeyboardEvent(input.type, {
            bubbles: true,
            cancelable: true,
            key: input.key ?? "",
            code: input.code ?? ""
        }));
    }
}
