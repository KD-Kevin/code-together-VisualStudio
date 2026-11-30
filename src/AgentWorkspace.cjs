const { randomBytes, randomUUID } = require("node:crypto");
const { mkdir, readFile, rename, rm, writeFile } = require("node:fs/promises");
const { basename, dirname, join, resolve } = require("node:path");
const { pathToFileURL } = require("node:url");

const providers = {
    ChatGPT: { apiKeyEnv: "OPENAI_API_KEY" },
    Claude: { apiKeyEnv: "ANTHROPIC_API_KEY", endpoint: "https://api.anthropic.com/v1/chat/completions" },
    Gemini: { apiKeyEnv: "GEMINI_API_KEY", endpoint: "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions" },
    Grok: { apiKeyEnv: "XAI_API_KEY", endpoint: "https://api.x.ai/v1/chat/completions" },
    Ollama: { endpoint: "http://127.0.0.1:11434/v1/chat/completions" },
    Codex: {}, "Claude Code": {}, "Compatible API": {}
};

function normalizeAgent(value, project) {
    const { id = randomUUID(), provider, nickname, model, mode, allowEdits } = value ?? {};
    const validName = item => typeof item === "string" && !!item.trim() && item.length <= 64 && !/["\x00-\x1f\x7f]/.test(item);
    if (!Object.hasOwn(providers, provider) || !validName(nickname) || nickname.trim().toLowerCase() === "ai" || !validName(model) ||
        !/^[a-zA-Z0-9_-]{1,64}$/.test(id) || !["off", "on-request"].includes(mode))
        throw new Error("Choose a provider and enter a unique nickname, model, and mode.");
    const budgets = [value.dailyRequests ?? 0, value.dailyOutputTokens ?? 0];
    if (budgets.some(limit => !Number.isInteger(limit) || limit < 0 || limit > 100000000) ||
        (budgets[1] && !["ChatGPT", "Claude"].includes(provider)))
        throw new Error("Enter valid daily limits. Output token limits are available for ChatGPT and Claude API.");
    const native = provider === "Codex" || provider === "Claude Code";
    let transport = providers[provider];
    if (provider === "Compatible API") {
        let address;
        try { address = new URL(value.endpoint); }
        catch { throw new Error("Enter a valid chat completions endpoint."); }
        const local = ["127.0.0.1", "[::1]", "localhost"].includes(address.hostname);
        const key = value.keyEnvironment ?? value.apiKeyEnv ?? "";
        if (address.username || address.password || address.hash || address.search ||
            !(address.protocol === "https:" || (local && address.protocol === "http:")) ||
            (key && !/^CODE_TOGETHER_AGENT_KEY_[A-Z0-9_]+$/.test(key)))
            throw new Error("Use HTTPS or loopback HTTP and an optional CODE_TOGETHER_AGENT_KEY_ variable.");
        transport = { endpoint: address.href, apiKeyEnv: key || undefined };
    }
    return { id, provider, nickname: nickname.trim(), model: model.trim(), mode,
        dailyRequests: budgets[0], dailyOutputTokens: budgets[1], ...transport,
        projectDirectory: native ? project : undefined, allowEdits: provider === "Codex" && allowEdits === true };
}

class AgentWorkspace {
    constructor(directory, project) {
        this.directory = join(directory, "AI");
        this.project = project;
        this.configPath = join(this.directory, "workspace.json");
        this.profiles = [];
        this.attachmentPath = join(this.directory, "attachment.json");
        this.state = "Disconnected";
    }

    async request(operation, options) {
        switch (operation) {
            case "aiStart":
                if (!this.connector) await this.start(options?.script, this.lastPort ?? 0, options?.profiles);
                break;
            case "aiAutoAttach": {
                if (this.connector) break;
                if (basename(options?.script ?? "") !== "agent-connector.mjs") break;
                const module = await import(pathToFileURL(resolve(options.script)).href);
                const attachment = await module.discoverLocalWorkspace?.("visual-studio");
                if (attachment) await this.attach(attachment);
                break;
            }
            case "aiSyncProfiles": {
                if (!this.connector || basename(options?.script ?? "") !== "agent-connector.mjs")
                    throw new Error("Join a local workspace to sync its agents.");
                const module = await import(pathToFileURL(resolve(options.script)).href);
                if (this.server && this.sharedProfiles) await this.syncOwnedProfiles(options.profiles);
                else await module.syncLocalUnityProfiles("visual-studio", this.connector, options.profiles);
                break;
            }
            case "aiAttach":
                await this.attach(options);
                break;
            case "aiStop":
                await rm(this.attachmentPath, { force: true });
                this.close();
                break;
            case "aiStopConnector":
                if (!this.server) {
                    if (!this.connector?.canStop || basename(options?.script ?? "") !== "agent-connector.mjs")
                        throw new Error("Select a workspace owned by your local user.");
                    const module = await import(pathToFileURL(resolve(options.script)).href);
                    await module.stopLocalWorkspace("visual-studio", this.connector.url, this.connector.id);
                }
                await rm(this.attachmentPath, { force: true });
                this.close();
                this.state = "Stopped";
                break;
            case "aiResync":
                this.nextRestore = 0;
                if (!this.connector) await this.restore(options?.profiles);
                break;
            case "aiSave":
                if (!this.server) throw new Error("Start a local workspace to manage its agents.");
                await this.save(options);
                break;
            case "aiRemove":
                if (!this.server) throw new Error("Start a local workspace to manage its agents.");
                await this.writeProfiles(this.profiles.filter(agent => agent.id !== options?.id));
                break;
            case "aiKey": {
                if (!this.server) throw new Error("Provider keys are managed by the editor that started this workspace.");
                const keyName = Object.hasOwn(providers, options?.provider) && providers[options.provider].apiKeyEnv;
                if (!keyName || typeof options.key !== "string" || (options.key !== "" && !/^[!-~]{8,512}$/.test(options.key)))
                    throw new Error("Enter a valid API key for this provider.");
                if (options.key) process.env[keyName] = options.key;
                else if (this.originalKeys?.has(keyName)) {
                    const previous = this.originalKeys.get(keyName);
                    if (previous === undefined) delete process.env[keyName];
                    else process.env[keyName] = previous;
                }
                break;
            }
            case "aiModels": {
                if (!this.server) throw new Error("Start a local workspace to load models.");
                const key = process.env.OPENAI_API_KEY;
                if (!key) throw new Error("Set the ChatGPT API key first.");
                const res = await fetch("https://api.openai.com/v1/models", { headers: { Authorization: "Bearer " + key },
                    redirect: "error", signal: AbortSignal.timeout(5000) });
                if (!res.ok) throw new Error("OpenAI did not return the model list.");
                const result = await res.json();
                return { models: (result.data ?? []).map(model => model.id) };
            }
            case "aiStatus":
                await this.restore(options?.profiles);
                if (this.server && this.sharedProfiles && Array.isArray(options?.profiles))
                    await this.syncOwnedProfiles(options.profiles);
                if (this.connector && !this.server && this.connector.owner === undefined &&
                    basename(options?.script ?? "") === "agent-connector.mjs") {
                    const module = await import(pathToFileURL(resolve(options.script)).href);
                    const local = await module.findLocalWorkspaceAttachment?.("visual-studio", this.connector);
                    this.connector.owner = local?.owner ?? null;
                    this.connector.canStop = Boolean(local?.stopToken);
                }
                break;
            default:
                throw new Error("Unknown AI workspace operation.");
        }
        return this.snapshot();
    }

    async start(script, port = 0, profiles) {
        if (typeof script !== "string" || basename(script) !== "agent-connector.mjs")
            throw new Error("Locate cli/agent-connector.mjs in the Code Together repository.");
        const { startAgentConnector, prepareConnector, localWorkspaceApplications, projectAgents } = await import(pathToFileURL(resolve(script)).href);
        this.prepare = prepareConnector;
        this.buildProjectAgents = projectAgents;
        this.originalKeys = new Map(Object.values(providers).filter(item => item.apiKeyEnv).map(item => [item.apiKeyEnv, process.env[item.apiKeyEnv]]));
        const saved = await readFile(this.configPath, "utf8").then(JSON.parse).catch(error => {
            if (error.code === "ENOENT") return null;
            throw error;
        });
        const workspace = saved?.workspaces?.find(item => item.id === "visual-studio-project");
        this.sharedProfiles = saved?.sharedProfiles === true || !workspace?.agents?.length && Array.isArray(profiles) && profiles.length > 0;
        this.profiles = this.sharedProfiles
            ? Array.isArray(profiles) ? projectAgents(profiles, this.project) : workspace?.agents ?? []
            : (workspace?.agents ?? []).map(agent => normalizeAgent(agent, this.project));
        this.profileJson = this.sharedProfiles && Array.isArray(profiles) ? JSON.stringify(profiles) : undefined;
        this.applications = localWorkspaceApplications?.(workspace?.applications ?? [], "visual-studio") ?? workspace?.applications ?? [];
        this.token = this.applications.find(app => app.id === "visual-studio")?.token ?? randomBytes(32).toString("hex");
        this.lastPort = port || saved?.connectorPort || 0;
        await this.writeProfiles(this.profiles);
        this.server = await startAgentConnector(this.configPath, this.lastPort);
        this.lastPort = this.server.address().port;
        this.connector = { url: "http://127.0.0.1:" + this.server.address().port, token: this.token, id: "visual-studio-project" };
        try {
            await this.writeProfiles(this.profiles);
            await this.remember({ script, port: this.lastPort });
        } catch (error) {
            this.close();
            throw error;
        }
    }

    async writeProfiles(profiles) {
        const config = { managedByUnity: true, localWorkspaceOwner: "visual-studio", sharedProfiles: this.sharedProfiles,
            connectorPort: this.lastPort, workspaces: [{ id: "visual-studio-project", name: basename(this.project),
            applications: [{ id: "visual-studio", label: "Visual Studio", token: this.token },
                ...this.applications.filter(app => app.id !== "visual-studio")], agents: profiles }] };
        this.prepare(config, dirname(this.configPath));
        await mkdir(this.directory, { recursive: true, mode: 0o700 });
        const path = this.configPath + "." + randomUUID() + ".tmp";
        try {
            await writeFile(path, JSON.stringify(config), { flag: "wx", mode: 0o600 });
            await rename(path, this.configPath);
        } finally { await rm(path, { force: true }); }
        this.profiles = profiles;
    }

    async save(options) {
        const agent = normalizeAgent(options, this.project);
        const profiles = this.profiles.filter(entry => entry.id !== agent.id);
        if (profiles.length >= 16) throw new Error("This workspace supports up to 16 agents.");
        await this.writeProfiles([...profiles, agent]);
    }

    async syncOwnedProfiles(profiles) {
        const json = JSON.stringify(profiles);
        if (json === this.profileJson) return;
        await this.writeProfiles(this.buildProjectAgents(profiles, this.project));
        this.profileJson = json;
    }

    async attach({ url, token, id, owner, canStop }, remember = true) {
        if (this.connector) throw new Error("Disconnect this workspace before attaching another.");
        const address = new URL(url);
        const local = ["127.0.0.1", "[::1]", "localhost"].includes(address.hostname);
        if (address.username || address.password || address.search || address.hash || address.pathname !== "/" ||
            !(address.protocol === "https:" || (local && address.protocol === "http:")) || !/^[a-f0-9]{64}$/i.test(token))
            throw new Error("Enter a workspace HTTPS or local address and a valid attachment token.");
        const candidate = { url: address.origin, token };
        const workspace = await this.call("/v1/workspace", undefined, candidate);
        if (!workspace.id || !Array.isArray(workspace.agents)) throw new Error("This address did not return a Code Together workspace.");
        if (id && id !== workspace.id) throw new Error("The connector returned a different workspace.");
        this.connector = { ...candidate, id: workspace.id, owner, canStop };
        if (remember) {
            try { await this.remember(this.connector); }
            catch (error) { this.connector = undefined; throw error; }
        }
    }

    async remember(settings) {
        await mkdir(this.directory, { recursive: true, mode: 0o700 });
        const staged = this.attachmentPath + "." + randomUUID() + ".tmp";
        try {
            await writeFile(staged, JSON.stringify(settings), { flag: "wx", mode: 0o600 });
            await rename(staged, this.attachmentPath);
        } finally { await rm(staged, { force: true }); }
    }

    async restore(profiles) {
        if (this.connector || this.restoring || Date.now() < (this.nextRestore ?? 0)) return;
        this.restoring = true;
        this.nextRestore = Date.now() + 5000;
        try {
            const saved = await readFile(this.attachmentPath, "utf8").then(JSON.parse).catch(error => {
                if (error.code === "ENOENT") return null;
                throw error;
            });
            if (!saved || this.connector) return;
            this.state = "Reconnecting";
            if (saved.script) await this.start(saved.script, saved.port ?? 0, profiles);
            else await this.attach(saved, false);
        } catch {
            if (!this.connector) this.state = "Offline";
        } finally { this.restoring = false; }
    }

    async call(path, body, connector = this.connector) {
        if (!connector) throw new Error("Start or join an AI workspace first.");
        const response = await fetch(connector.url + path, { method: body ? "POST" : "GET", redirect: "error",
            headers: { Authorization: "Bearer " + connector.token, "Content-Type": "application/json" },
            body: body ? JSON.stringify(body) : undefined, signal: AbortSignal.timeout(body ? 250000 : 3000) });
        const result = await response.json();
        if (!response.ok) throw new Error(result.error ?? "The workspace rejected the request.");
        return result;
    }

    async snapshot(shared = false) {
        if (this.server && !this.server.listening) {
            await rm(this.attachmentPath, { force: true });
            this.close();
            this.state = "Stopped";
        }
        if (!this.connector) return { connected: false, editable: false, connectorState: this.state, agents: [] };
        let workspace;
        try { workspace = await this.call("/v1/workspace"); }
        catch (error) {
            if (shared) throw error;
            if (!this.server) {
                this.connector = undefined;
                this.state = "Offline";
            }
            return { connected: false, editable: false, connectorState: "Offline", agents: [] };
        }
        if (shared && workspace.sessionReadOnly !== true) throw new Error("Update the Code Together connector to share this workspace.");
        const agents = workspace.agents.map(agent => {
            const { id, nickname, model, provider, mode, ready, allowEdits } = agent;
            const config = shared ? undefined : this.profiles.find(item => item.id === id);
            const compatible = config?.provider === "Compatible API";
            return { id, nickname, model, provider, mode, ready, allowEdits, dailyRequests: config?.dailyRequests, dailyOutputTokens: config?.dailyOutputTokens,
                endpoint: compatible ? config.endpoint : undefined, keyEnvironment: compatible ? config.apiKeyEnv : undefined };
        });
        return { connected: true, connectorState: this.server ? "Running locally" : "Attached", canStop: !shared && (!!this.server || this.connector.canStop === true), id: workspace.id, name: workspace.name,
            applications: workspace.applications, editable: !shared && !!this.server,
            unityProfiles: !shared && (this.server ? this.sharedProfiles : this.connector.owner === "unity"), agents };
    }

    async ask(options) {
        const connector = this.connector;
        const result = await this.call("/v1/ask", { workspace: connector?.id, agent: options?.agent, prompt: options?.prompt, sessionId: options?.sessionId }, connector);
        if (connector !== this.connector) throw new Error("The AI workspace changed while the request was running.");
        return { nickname: result.nickname, reply: result.reply };
    }

    close() {
        if (this.server) this.lastPort = this.server.address()?.port;
        if (this.server?.stop) this.server.stop();
        else {
            this.server?.close();
            this.server?.closeAllConnections();
        }
        this.state = "Disconnected";
        this.server = undefined;
        this.connector = undefined;
        this.profiles = [];
        for (const [key, value] of this.originalKeys ?? []) {
            if (value === undefined) delete process.env[key];
            else process.env[key] = value;
        }
        this.originalKeys = undefined;
    }
}

module.exports = { AgentWorkspace, normalizeAgent };
