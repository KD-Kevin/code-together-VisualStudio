const event = "code-together.developer-scene";
const ping = "code-together.context-ping";
const pingScene = "code-together.context-scene";
const guid = /^[0-9a-f]{32}$/;
const map = /^\/Game\/(?:[A-Za-z0-9_]+\/)*[A-Za-z0-9_]+$/;
const finite = (value, limit) => Number.isFinite(value) && Math.abs(value) <= limit;

class DeveloperSceneRelay {
    latest = new WeakMap();
    lastRequest = new WeakMap();
    pingScenes = new WeakMap();
    lastPing = new WeakMap();

    constructor(host) { this.host = host; }

    handlePing(client, message) {
        const { scene, x, y, z } = message.data ?? {};
        const engine = client.presence.ownerApp;
        if ((engine !== "unity" && engine !== "unreal") || typeof scene !== "string" || scene.length > 300) return;
        const valid = engine === "unity" ? guid.test(scene) : guid.test(scene.slice(0, 32)) && scene[32] === ":" && map.test(scene.slice(33));
        if (message.type === pingScene && message.route === "server") {
            if (valid) this.pingScenes.set(client, scene);
            else if (scene === "") this.pingScenes.delete(client);
            return;
        }
        if (message.type !== ping || message.route !== "others" || this.pingScenes.get(client) !== scene ||
            ![x, y, z].every(value => finite(value, engine === "unity" ? 1e7 : 1e9))) return;
        const now = Date.now();
        if (now - (this.lastPing.get(client) ?? 0) < 350) return;
        this.lastPing.set(client, now);
        const frame = { type: ping, route: "target", sourceClientId: client.id, sourceUserId: client.user.userId, data: { scene, x, y, z, color: client.user.color } };
        for (const target of this.host.clients.values())
            if (target.presence.ownerApp === engine && target.user.userId !== client.user.userId && this.pingScenes.get(target) === scene) this.host.send(target.socket, frame);
    }

    handle(client, message) {
        const data = message.data;
        const engine = client.presence.ownerApp;
        if (message.route !== "server" || (engine !== "unity" && engine !== "unreal") ||
            client.user.participantKind !== "human" || typeof data?.project !== "string" || !guid.test(data.project)) return;
        const now = Date.now();
        if (Number.isInteger(data.followUser)) {
            if (data.followUser <= 0 || data.followUser === client.user.userId || now - (this.lastRequest.get(client) ?? 0) < 120) return;
            this.lastRequest.set(client, now);
            let newest;
            for (const peer of this.host.clients.values()) {
                if (peer.user.userId !== data.followUser || peer.presence.ownerApp !== engine) continue;
                const pose = this.latest.get(peer);
                if (pose?.state.project === data.project && now - pose.time <= 1500 && (!newest || pose.time > newest.pose.time))
                    newest = { peer, pose };
            }
            if (newest) this.host.send(client.socket, { type: event, route: "target", targetClientId: client.id,
                sourceClientId: newest.peer.id, sourceUserId: newest.peer.user.userId, data: newest.pose.state });
            return;
        }

        if (data.scene === "") { this.latest.delete(client); return; }
        const { project, scene, x, y, z, qx, qy, qz, qw, viewSize, orthographic } = data;
        const validScene = engine === "unity" ? guid : map;
        const limit = engine === "unity" ? 1e7 : 1e9;
        if (typeof scene !== "string" || scene.length > 256 || !validScene.test(scene) || ![x, y, z].every(value => finite(value, limit)) ||
            ![qx, qy, qz, qw].every(value => finite(value, 1.01)) || !finite(viewSize, 1e7) || viewSize <= 0 ||
            typeof orthographic !== "boolean") return;
        const length = Math.hypot(qx, qy, qz, qw);
        if (length < 0.99 || length > 1.01 || now - (this.latest.get(client)?.time ?? 0) < 100) return;
        this.latest.set(client, { time: now, state: { project, scene, x, y, z, qx, qy, qz, qw, viewSize, orthographic } });
    }
}

module.exports = { DeveloperSceneRelay, event, ping, pingScene };
