const { SessionAgents, event: aiEvent } = require("./SessionAgents.cjs");
const { DeveloperSceneRelay, event: developerScene, ping: scenePing, pingScene } = require("./DeveloperSceneRelay.cjs");
const prefix = "code.collaboration.";
const readTypes = new Set(["activity", "context", "request", "version", "cursor", "mark", "erase", "edit-result", "script-policy", "script-lock", "inspect-request", "inspect-result"]);
const targeted = new Set(["request", "version", "suggestion", "sync", "edit", "edit-result", "inspect-request", "inspect-result"]);
const fields = ["read", "suggest", "write", "sync", "draw", "highlight", "ping"];
const markRights = new Map([["Draw", "draw"], ["Highlight", "highlight"], ["Ping", "ping"]]);
const sessionRulesKey = "code-together.session.script-permissions";
const defaultSessionRules = { write: false, draw: true, highlight: true, ping: true, suggest: true };
const maxUsersKey = "code-together.session.max-users";

function requiredRights(type) {
    if (readTypes.has(type)) return ["read"];
    if (type === "suggestion") return ["read", "suggest"];
    if (type === "edit") return ["read", "write"];
    if (type === "sync") return ["read", "write", "sync"];
    return [];
}

function allowed(type, rights) {
    const required = requiredRights(type);
    return required.length > 0 && required.every(key => rights[key] === true);
}

// Shared Perspective owns verified identities, admission, and routing. This host adds the file operations policy.
function withCodePermissions(SharedServer, { coreOnly = false } = {}) {
    return class CodeHost extends SharedServer {
        codeRights = new Map();
        scriptRules = { ...defaultSessionRules };
        constructor(options) {
            super(options);
            this.data.set(sessionRulesKey, JSON.stringify(this.scriptRules));
            if (!coreOnly) {
                this.sessionAgents = new SessionAgents(this, () => this.options.name);
                this.developerScene = new DeveloperSceneRelay(this);
                this.data.set(aiEvent, "1");
                this.data.set(developerScene, "1");
                this.data.set(scenePing, "1");
                this.maxUsers = options?.codeMaxUsers;
            }
        }

        send(socket, message) {
            if (!coreOnly && message.type === "session.info") {
                message.data.userCount = new Set(Array.from(this.clients.values(), client => client.user)).size;
                if (this.maxUsers) message.data.maxUsers = this.maxUsers;
            }
            return super.send(socket, message);
        }

        handleJoin(socket, message) {
            if (message.route === "server" && this.pending.has(socket)) {
                this.data.set(sessionRulesKey, JSON.stringify(this.scriptRules));
                if (!coreOnly) {
                    this.data.set(aiEvent, "1");
                    this.data.set(developerScene, "1");
                    this.data.set(scenePing, "1");
                }
            }
            if (this.maxUsers && message.route === "server" && this.pending.has(socket)) {
                const active = new Set(Array.from(this.clients.values(), client => client.user));
                const existing = this.userKeys.get(this.joinMemberKey(socket, message.data));
                if (active.size >= this.maxUsers && !active.has(existing))
                    return this.rejectJoin(socket, "The session has reached its maximum number of users.", message.requestId);
                this.data.set(maxUsersKey, String(this.maxUsers));
            }
            return super.handleJoin(socket, message);
        }

        updateStringData(client, message) {
            if (message.type === "session.data.set" && message.data?.key === sessionRulesKey)
                return this.error(client.socket, "Use session script permissions to change these rules.", message.requestId);
            if (!coreOnly && message.type === "session.data.set" && (message.data?.key === aiEvent || message.data?.key === developerScene || message.data?.key === scenePing))
                return this.error(client.socket, "Only the host can advertise shared AI.", message.requestId);
            if (this.maxUsers && message.type === "session.data.set" && message.data?.key === maxUsersKey)
                return this.error(client.socket, "Only the host can change Max Users.", message.requestId);
            return super.updateStringData(client, message);
        }

        updateHost(name, maxUsers, password) {
            this.options.name = name;
            if (password !== undefined) this.options.password = password;
            this.maxUsers = maxUsers;
            const value = String(maxUsers);
            this.data.set(maxUsersKey, value);
            this.broadcast({ type: "session.data.changed", route: "all", data: { key: maxUsersKey, value } });
        }

        effectiveCodeRights(scope) {
            const rights = { read: true, sync: false, ...this.scriptRules };
            const project = this.codeRights.get(scope);
            if (project) for (const key of fields) {
                if (Object.hasOwn(project, key)) rights[key] = project[key] && (this.scriptRules[key] ?? true);
            }
            return rights;
        }

        notifyCodeRights(member, scope) {
            this.send(member.socket, { type: prefix + "access", route: "sender", scopeId: scope, data: this.effectiveCodeRights(scope) });
        }

        handleJSON(client, message) {
            if (!coreOnly && message.type === aiEvent) return void this.sessionAgents.handle(client, message);
            if (!coreOnly && message.type === developerScene) return void this.developerScene.handle(client, message);
            if (!coreOnly && (message.type === scenePing || message.type === pingScene)) return void this.developerScene.handlePing(client, message);
            if (!message.type.startsWith(prefix)) return super.handleJSON(client, message);
            const scope = message.scopeId;
            const type = message.type.slice(prefix.length);
            if (type === "session-permissions" && message.route === "server") {
                const role = this.memberRole(client);
                const { key, enabled } = message.data ?? {};
                if ((role !== "owner" && role !== "admin") || !Object.hasOwn(defaultSessionRules, key) || typeof enabled !== "boolean")
                    return this.error(client.socket, "Owner or Admin permission required.", message.requestId);
                this.scriptRules[key] = enabled;
                const value = JSON.stringify(this.scriptRules);
                this.data.set(sessionRulesKey, value);
                this.broadcast({ type: "session.data.changed", route: "all", data: { key: sessionRulesKey, value } });
                for (const member of this.clients.values()) {
                    for (const [id, capabilities] of member.scopeAccess) {
                        if (capabilities.has("code")) this.notifyCodeRights(member, id);
                    }
                }
                return;
            }
            if (!Number.isInteger(scope) || !client.scopeAccess.get(scope)?.has("code")) {
                return this.error(client.socket, "Project grant required.", message.requestId);
            }
            const rights = this.effectiveCodeRights(scope);
            const notify = member => this.notifyCodeRights(member, scope);
            if (type === "access" && message.route === "server") return notify(client);
            if (type === "authorize" && message.route === "server") {
                const source = this.clients.get(message.data?.source);
                const kind = message.data?.kind;
                const nonce = message.data?.nonce;
                if (typeof nonce !== "string" || !/^[0-9a-f]{32}$/.test(nonce)) return;
                const permitted = Boolean(source?.scopeAccess.get(scope)?.has("code") &&
                    (kind === "suggestion" || kind === "sync") && allowed(kind, rights));
                return this.send(client.socket, { type: prefix + "authorization", route: "sender", scopeId: scope, data: { nonce, permitted } });
            }
            if (type === "permissions" && message.route === "server") {
                const role = this.memberRole(client);
                const data = message.data;
                if ((role !== "owner" && role !== "admin") || !fields.includes(data?.key) || typeof data?.enabled !== "boolean") {
                    return this.error(client.socket, "Owner or Admin permission required.", message.requestId);
                }
                const project = this.codeRights.get(scope) ?? {};
                project[data.key] = data.enabled;
                this.codeRights.set(scope, project);
                for (const member of this.clients.values()) if (member.scopeAccess.get(scope)?.has("code")) notify(member);
                return;
            }
            if (!allowed(type, rights) || (type === "mark" && rights[markRights.get(message.data?.kind)] !== true) ||
                (targeted.has(type) ? message.route !== "target" : message.route !== "others")) {
                return this.error(client.socket, "File operation denied by project permissions.", message.requestId);
            }
            return super.handleJSON(client, message);
        }
    };
}

module.exports = { withCodePermissions, allowed };

