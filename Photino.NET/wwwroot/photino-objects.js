// Import { app } from "./photino-objects.js" in the top-level application page.
const pending = new Map();

function finish(id, body) {
    const call = pending.get(id);
    if (!call) return;
    pending.delete(id);
    clearTimeout(call.timer);
    call.resolve(body);
}

const webview = window.chrome?.webview;
webview?.addEventListener("message", event => {
    if (event.data && typeof event.data.photinoReply === "string")
        finish(event.data.photinoReply, event.data.body);
});

window.addEventListener("photino-object-reply", event => {
    if (typeof event.detail !== "string") return;
    const { id, body } = JSON.parse(event.detail);
    finish(id, body);
});

function send(body) {
    const appleHandler = window.webkit?.messageHandlers?.photinoObjectCall;
    if (appleHandler) return appleHandler.postMessage(body);
    if (!webview && !window.external?.photinoObjectRelay)
        throw new Error("This webview does not support Photino object calls.");

    const id = Array.from(crypto.getRandomValues(new Uint32Array(4)), x => x.toString(16).padStart(8, "0")).join("");
    return new Promise((resolve, reject) => {
        const timer = setTimeout(() => {
            pending.delete(id);
            reject(new Error("Photino object call timed out."));
        }, 60000);
        pending.set(id, { resolve, reject, timer });
        try {
            if (webview) webview.postMessage({ photinoRequest: id, body });
            else window.dispatchEvent(new CustomEvent("photino-object-call", { detail: JSON.stringify({ id, body }) }));
        } catch (error) {
            clearTimeout(timer);
            pending.delete(id);
            reject(error);
        }
    });
}

window.addEventListener("pagehide", () => {
    for (const call of pending.values()) {
        clearTimeout(call.timer);
        call.reject(new Error("The calling page closed."));
    }
    pending.clear();
});

function members(getMember) {
    return new Proxy(Object.create(null), {
        get: (_, name) => typeof name === "string" && name !== "then" ? getMember(name) : undefined
    });
}

export const app = members(object => members(method => async (...args) => {
    if (window !== window.top) throw new Error("Photino object calls require the top-level application page.");
    const reply = JSON.parse(await send(JSON.stringify({ object, method, args })));
    if (reply.error) throw new Error(reply.error);
    return reply.value;
}));
