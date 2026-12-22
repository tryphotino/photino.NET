let channel;
const queued = [];
const listeners = new Set();

function send(packet) {
    const data = JSON.stringify(packet);
    if (channel) channel.postMessage(data);
    else queued.push(data);
}

window.external.sendMessage = message => send({ message });
window.external.receiveMessage = listener => listeners.add(listener);
window.external.photinoObjectRelay = true;

window.addEventListener("photino-object-call", event => {
    const { id, body } = JSON.parse(event.detail);
    send({ id, body });
});

window.addEventListener("message", event => {
    if (event.source !== null || event.data !== "photino.connect.v1" || event.ports.length !== 1) return;
    channel?.close();
    channel = event.ports[0];
    channel.onmessage = ({ data }) => {
        const packet = JSON.parse(data);
        if (typeof packet.message === "string") {
            for (const listener of listeners) listener(packet.message);
        } else {
            window.dispatchEvent(new CustomEvent("photino-object-reply", { detail: data }));
        }
    };
    for (const data of queued.splice(0)) channel.postMessage(data);
});
