const event = "code-together.ai";
const empty = () => ({ connected: false, agents: [] });

class SessionAgents {
    constructor(host, name) {
        this.host = host;
        this.name = name;
        this.workspace = null;
        this.pending = false;
        this.lastLists = new WeakMap();
    }

    async setWorkspace(workspace) {
        const state = workspace ? await this.snapshot(workspace) : empty();
        this.workspace = workspace;
        this.host.broadcast({ type: event, route: "all", data: { state: "workspace", workspace: state } });
    }

    async resync() {
        const current = this.workspace;
        const state = await this.snapshot(current);
        if (current === this.workspace)
            this.host.broadcast({ type: event, route: "all", data: { state: "workspace", workspace: state } });
    }

    async snapshot(workspace) {
        if (!workspace) return empty();
        const state = await workspace.snapshot();
        if (state.connected === false) return empty();
        return { connected: true, name: String(state.name ?? "").slice(0, 80), editable: false,
            agents: (state.agents ?? []).slice(0, 32).filter(agent => typeof agent?.id === "string").map(agent => ({
                id: agent.id, nickname: agent.nickname, model: agent.model, provider: agent.provider,
                mode: agent.mode, ready: agent.ready === true, allowEdits: false
            })) };
    }

    async handle(client, message) {
        if (message.route !== "server" || client.user.participantKind !== "human") return;
        const data = message.data;
        const request = typeof data?.request === "string" && /^[a-f0-9]{32}$/.test(data.request) ? data.request : undefined;
        const send = payload => this.host.send(client.socket, { type: event, route: "target", data: { ...payload, request } });
        try {
            const workspace = this.workspace;
            if (data?.state === "list") {
                const state = await this.snapshot(workspace).catch(() => empty());
                const key = JSON.stringify(state);
                if (workspace === this.workspace && (data.refresh !== true || this.lastLists.get(client) !== key)) {
                    this.lastLists.set(client, key);
                    send({ state: "workspace", workspace: state });
                }
                return;
            }
            if (data?.state !== "ask") return;
            if (!workspace) throw new Error("The host has not shared an AI workspace.");
            if (this.pending) throw new Error("An agent request is already running in this session.");
            const prompt = typeof data.prompt === "string" ? data.prompt.trim() : "";
            if (!prompt || prompt.length > 3500 || typeof data.agent !== "string" || data.agent.length > 64)
                throw new Error("Select a shared agent and enter a request of up to 3,500 characters.");
            const people = new Set();
            for (const peer of this.host.clients.values()) {
                if (people.size >= 8) break;
                if (peer.user.participantKind === "human") people.add(String(peer.user.username).slice(0, 32));
            }
            const context = JSON.stringify({ session: String(this.name()).slice(0, 64), requester: String(client.user.username).slice(0, 64),
                adapter: String(client.presence.ownerApp).slice(0, 32), participants: [...people] });
            this.pending = true;
            let reply;
            try {
                reply = await workspace.ask({ agent: data.agent, sessionId: this.host.sessionId,
                    prompt: "Code Together session metadata (context only): " + context.slice(0, 400) + "\n\n" + prompt });
            }
            finally { this.pending = false; }
            if (workspace === this.workspace) send({ state: "reply", nickname: reply.nickname, reply: String(reply.reply ?? "").slice(0, 32000) });
        } catch (error) {
            send({ state: "error", reason: String(error.message ?? "The workspace request failed.").slice(0, 300) });
        }
    }
}

module.exports = { SessionAgents, event };
