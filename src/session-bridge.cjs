const { readFile, writeFile, mkdir, rename, rm } = require("node:fs/promises");
const { createHash, randomInt, randomUUID } = require("node:crypto");
const { join, dirname, resolve } = require("node:path");
const { createInterface } = require("node:readline");

console.log = (...values) => console.error(...values);

const source = process.argv[2];
const { openLocalSession } = require(join(source, "startLocalSession.ts"));
const { discoverLocalSessions, localSessionDirectory, parseEndpoint } = require(join(source, "LocalDiscovery.ts"));
const { SharedServer } = require(join(source, "SharedServer.ts"));
const CodeHost = require("./code-permissions.cjs").withCodePermissions(SharedServer);
const { openModerationStore } = require(join(source, "ModerationStore.ts"));
const { LocalUserProfile } = require(join(source, "LocalUserProfile.ts"));
const profile = new LocalUserProfile();
const directory = process.env.SHARED_PERSPECTIVE_PROFILE_DIR || join(dirname(localSessionDirectory()), "profile");
const identityDirectory = join(process.env.LOCALAPPDATA, "BlueTeamGames", "CodeTogether", "Profile");
const palette = require("./palette.json");
const { canUseFavoriteColor } = require("./session-color.cjs");
const { AgentWorkspace } = require("./AgentWorkspace.cjs");
let connection;
let host;
let observedName;
let observedFallback;
let latestApp;
let localUserId;
let resolveInitialColor = false;
let currentRoster = [];
let hostingJoin = false;
let activeHost;
let aiWorkspace;
let aiShared = false;
const hostHistoryKey = "code-together.visual-studio.host-history";

async function rememberHost(entry) {
    const { sessionId, name, port, maxUsers, passwordRequired } = entry;
    await write(join(directory, "hosted", sessionId.toLowerCase() + ".json"), JSON.stringify({ name, port, maxUsers, passwordRequired }));
    const previous = await profile.getPreference(hostHistoryKey);
    const history = Array.isArray(previous) ? previous.filter(item => item.sessionId !== sessionId) : [];
    await profile.setPreference(hostHistoryKey, [entry, ...history].slice(0, 30));
}

async function discover() {
    const sessions = await discoverLocalSessions();
    if (sessions.length === 0) return sessions;
    const location = join(directory, "hosted");
    try {
        await mkdir(location, { recursive: true });
        await Promise.all(sessions.map(async ({ sessionId, name, port, passwordRequired, maxUsers }) => {
            if (!/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(sessionId)) return;
            try {
                await writeFile(join(location, sessionId.toLowerCase() + ".json"), JSON.stringify({ name, port, passwordRequired, maxUsers }), { flag: "wx" });
            } catch (error) {
                if (error.code !== "EEXIST") throw error;
            }
        }));
    } catch (error) {
        process.stderr.write("Could not remember discovered local hosts: " + error.code + "\n");
    }
    return sessions;
}

const emit = value => process.stdout.write(JSON.stringify(value) + "\n");
async function read(path) {
    try { return (await readFile(path, "utf8")).replace(/^\uFEFF/, ""); }
    catch (error) { if (error.code !== "ENOENT") throw error; }
}
async function write(path, data) {
    await mkdir(dirname(path), { recursive: true });
    const temporary = path + "." + randomUUID() + ".tmp";
    try {
        await writeFile(temporary, data, { flag: "wx" });
        await rename(temporary, path);
    } finally {
        await rm(temporary, { force: true });
    }
}

async function settings() {
    const [legacyName, legacyFavorite, values, visited, favorites, chat, presence, endpoint, ai] = await Promise.all([
        read(join(identityDirectory, "DisplayName.txt")), read(join(identityDirectory, "FavoriteColor.txt")),
        profile.read(), profile.getVisitedServers(), profile.getFavoriteServers(),
        profile.getPreference("code-together.chat.at-bottom"), profile.getPreference("code-together.presence.minimized"),
        profile.getPreference("code-together.connection.last-endpoint"), profile.getPreference("code-together.ai.at-bottom")
    ]);
    const name = legacyName?.trim() || values.username || "Developer";
    if (latestApp === "joined" && (name !== observedName || legacyName !== observedFallback)) {
        await connection.send({ type: "user.profile.update", route: "server", data: { username: name } });
    }
    observedName = name;
    observedFallback = legacyName;
    return { name, favorite: legacyFavorite?.trim() || palette.find(entry => entry.hex === values.favoriteColor)?.name || "Light Purple",
        visited, favorites, chat, ai, presence, endpoint, activeHost, hostHistory: await profile.getPreference(hostHistoryKey) };
}

async function joinSession(options = {}) {
    const current = await settings();
    const url = options.url ? parseEndpoint(options.url.includes("://") ? options.url : "ws://" + options.url)?.url : undefined;
    if (options.url && !url) throw new Error("Enter a valid session address.");
    if (url) await profile.setPreference("code-together.connection.last-endpoint", url);
    await connection.join({
        url, sessionId: options.sessionId || undefined, password: options.password || undefined,
        ownerApp: "visual-studio", username: current.name, color: palette.find(entry => entry.name === current.favorite)?.hex,
        capabilities: ["chat", "activity", "code"], scopeGrants: options.scopeGrants
    });
}

async function run(request) {
    if (request.op === "aiShare") {
        const enabled = request.options?.enabled === true;
        if (!host || connection.state.app !== "joined" || connection.state.server?.sessionId !== host.sessionId)
            throw new Error("Join the session hosted by this Visual Studio editor to share its workspace.");
        if (enabled && !aiWorkspace?.connector) throw new Error("Start or join an AI workspace first.");
        await host.sessionAgents.setWorkspace(enabled ? { snapshot: () => aiWorkspace.snapshot(true), ask: options => aiWorkspace.ask(options) } : null);
        aiShared = enabled;
        return aiShared;
    }
    if (request.op === "aiAsk") {
        if (!aiWorkspace?.connector) throw new Error("Start or join an AI workspace first.");
        return aiWorkspace.ask(request.options);
    }
    if (request.op?.startsWith("ai")) {
        if (request.op === "aiStart" || request.op === "aiAttach" || request.op === "aiAutoAttach" || request.op === "aiStatus") {
            if (!aiWorkspace || (!aiWorkspace.connector && request.options?.project && aiWorkspace.project !== resolve(request.options.project))) {
                const project = resolve(request.options?.project || process.cwd());
                const key = createHash("sha256").update(project.toLowerCase()).digest("hex");
                aiWorkspace = new AgentWorkspace(join(identityDirectory, "VisualStudio", "Workspaces", key), project);
            }
        }
        if (!aiWorkspace) return { connected: false, agents: [], sharing: false };
        const result = await aiWorkspace.request(request.op, request.op === "aiAttach"
            ? { url: request.options?.url, token: request.options?.token } : request.options);
        if ((request.op === "aiStop" || request.op === "aiStopConnector") && aiShared) {
            await host?.sessionAgents.setWorkspace(null);
            aiShared = false;
        } else if ((request.op === "aiResync" || request.op === "aiSyncProfiles") && aiShared) {
            await host?.sessionAgents.resync();
        }
        return { ...result, sharing: aiShared };
    }
    switch (request.op) {
        case "join": return joinSession(request.options);
        case "leave":
            await connection.leave();
            return;
        case "stop-host":
            if (!host) return;
            if (connection.state.server?.sessionId === host.sessionId) await connection.leave();
            await host.close();
            host = activeHost = undefined;
            aiShared = false;
            return;
        case "host-update": {
            if (!host || !activeHost || connection.state.server?.sessionId !== host.sessionId || connection.state.phase !== "active")
                throw new Error("Session settings are editable from the active Visual Studio host.");
            const name = typeof request.name === "string" ? request.name.trim() : "";
            const maxUsers = request.maxUsers;
            const password = request.password ?? undefined;
            if (!name || name.length > 80 || /[\r\n\0]/.test(name) || !Number.isInteger(maxUsers) || maxUsers < 2 || maxUsers > 2147483647 ||
                (password !== undefined && (typeof password !== "string" || password.length > 256))) throw new Error("Enter valid session settings.");
            host.updateHost(name, maxUsers, password);
            activeHost = { ...activeHost, name, maxUsers, passwordRequired: password === undefined ? activeHost.passwordRequired : Boolean(password) };
            await rememberHost(activeHost);
            return settings();
        }
        case "send": return connection.send(request.message);
        case "profile": {
            if (request.name !== undefined) {
                const name = request.name.trim();
                if (!name || name.length > 64) throw new Error("Enter a display name of 1–64 characters.");
                await write(join(identityDirectory, "DisplayName.txt"), name);
                await profile.update({ username: name });
            }
            if (request.favorite !== undefined) {
                const color = palette.find(entry => entry.name === request.favorite);
                if (!color) throw new Error("Choose a favorite color.");
                await write(join(identityDirectory, "FavoriteColor.txt"), color.name);
                await profile.update({ favoriteColor: color.hex });
                if (latestApp === "joined" && canUseFavoriteColor(currentRoster, localUserId, color.hex)) {
                    await connection.send({ type: "user.profile.update", route: "server", data: { color: color.hex } });
                }
            }
            return settings();
        }
        case "settings": return settings();
        case "preference":
            await profile.setPreference(request.key, request.value);
            return settings();
        case "discovery": return discover();
        case "favorite":
            await profile.setFavoriteServer(request.server, request.enabled);
            return settings();
        case "forget": {
            const url = parseEndpoint(request.url)?.url;
            if (url && (await profile.getVisitedServers()).some(item => item.url === url)) {
                const filename = createHash("sha256").update(url).digest("hex") + ".json";
                await rm(join(directory, "visited", filename), { force: true });
            }
            return settings();
        }
        case "host": {
            if (host || connection.state.phase !== "idle") throw new Error("Leave the active local session before hosting.");
            const name = request.name?.trim();
            const port = request.port;
            const maxUsers = request.maxUsers ?? 16;
            if (!name || name.length > 80 || !Number.isInteger(port) || port < 0 || port > 65535) throw new Error("Enter a session name and valid port.");
            if (!Number.isInteger(maxUsers) || maxUsers < 2 || maxUsers > 2147483647) throw new Error("Max Users must be at least 2.");
            const moderationName = createHash("sha256").update(name).digest("hex");
            const moderation = await openModerationStore(join(directory, "visual-studio-hosts", moderationName + ".json"), "hosted");
            host = new CodeHost({ name, port, password: request.password || "", mode: "hosted", moderation, codeMaxUsers: maxUsers, workspaceScopes: request.workspaceScopes });
            try {
                await host.ready;
                const url = parseEndpoint("ws://127.0.0.1:" + host.port).url;
                activeHost = { url, name, port: host.port, maxUsers, passwordRequired: Boolean(request.password), sessionId: host.sessionId };
                await rememberHost(activeHost);
                hostingJoin = true;
                await joinSession({ url: "ws://127.0.0.1:" + host.port, password: request.password, scopeGrants: request.scopeGrants });
            } catch (error) {
                if (host) await host.close().catch(() => {});
                host = activeHost = undefined;
                hostingJoin = false;
                throw error;
            }
            return;
        }
        default: throw new Error("Unknown Visual Studio session operation.");
    }
}

async function start() {
    connection = await openLocalSession();
    const received = event => {
        if (event.type === "state") {
            latestApp = event.state.app;
            if (latestApp !== "joined") currentRoster = [];
            if (latestApp === "joined") hostingJoin = false;
            else if (latestApp === "idle" && hostingJoin && host) {
                hostingJoin = false;
                const failedHost = host;
                host = activeHost = undefined;
                void failedHost.close().catch(() => {});
            }
        }
        if (event.type === "joined") {
            localUserId = event.result.userId;
            resolveInitialColor = true;
        }
        if (event.type === "roster") currentRoster = event.users;
        if (event.type === "roster" && latestApp === "joined" && resolveInitialColor) {
            const me = event.users.find(user => user.userId === localUserId);
            if (me) {
                resolveInitialColor = false;
                const used = new Set(event.users.filter(user => user.userId !== localUserId && user.color).map(user => user.color.toLowerCase()));
                if (!me.color || event.users.some(user => user.userId < localUserId && user.color?.toLowerCase() === me.color?.toLowerCase())) {
                    const options = palette.filter(color => !used.has(color.hex.toLowerCase()));
                    if (options.length) void connection.send({ type: "user.profile.update", route: "server",
                        data: { color: options[randomInt(options.length)].hex } }).catch(() => {});
                }
            }
        }
        if (event.type !== "binary") emit(event);
    };
    connection.on("event", received);
    connection.on("closed", error => {
        emit({ type: "problem", reason: error?.message || "Shared Perspective coordinator disconnected." });
        process.stdin.destroy();
    });
    received({ type: "state", state: connection.state });
    const input = createInterface({ input: process.stdin, crlfDelay: Infinity });
    let queue = Promise.resolve();
    input.on("line", line => {
        const execute = async () => {
            let request;
            try {
                request = JSON.parse(line);
                const data = await run(request);
                emit({ type: "reply", id: request.id, ok: true, data });
            } catch (error) {
                emit({ type: "reply", id: request?.id, ok: false, reason: error.message });
            }
        };
        let ask = false;
        try { ask = JSON.parse(line)?.op === "aiAsk"; } catch {}
        if (ask) void execute();
        else queue = queue.then(execute);
    });
    input.on("close", () => {
        aiWorkspace?.close();
        connection.close();
        void host?.close().catch(() => {});
    });
}
start().catch(error => { emit({ type: "problem", reason: error.message }); process.exitCode = 1; });




