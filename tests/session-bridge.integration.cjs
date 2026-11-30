const assert = require("node:assert/strict");
const { spawn } = require("node:child_process");
const { createServer } = require("node:http");
const { once } = require("node:events");
const { mkdtempSync, readFileSync, rmSync, mkdirSync, writeFileSync } = require("node:fs");
const { join, resolve } = require("node:path");
const { tmpdir } = require("node:os");
const { createInterface } = require("node:readline");
const { test } = require("node:test");

const source = process.env.SHARED_PERSPECTIVE_TEST_SOURCE;
const prefix = "code.collaboration.";

function child(sourcePath, home) {
    const processChild = spawn(process.execPath, [...process.execArgv, resolve(__dirname, "../src/session-bridge.cjs"), sourcePath], {
        stdio: ["pipe", "pipe", "inherit"], windowsHide: true,
        env: { ...process.env, LOCALAPPDATA: home, SHARED_PERSPECTIVE_PROFILE_DIR: join(home, "profile"),
            SHARED_PERSPECTIVE_DISCOVERY_DIR: join(home, "sessions") }
    });
    createInterface({ input: processChild.stdout }).on("line", line => {
        const frame = JSON.parse(line);
        inbox.push(frame);
        for (const update of waiting) update();
    });
    let id = 0;
    const inbox = [];
    const waiting = new Set();
    async function wait(match) {
        const existing = inbox.findIndex(match);
        if (existing >= 0) return inbox.splice(existing, 1)[0];
        return new Promise((accept, reject) => {
            const cleanup = () => { clearTimeout(timeout); waiting.delete(update); };
            const update = () => {
                const index = inbox.findIndex(match);
                if (index < 0) return;
                cleanup();
                accept(inbox.splice(index, 1)[0]);
            };
            const timeout = setTimeout(() => { cleanup(); reject(new Error("Timed out. Frames: " + JSON.stringify(inbox))); }, 7000);
            waiting.add(update);
        });
    }
    async function request(op, fields) {
        const sequence = ++id;
        processChild.stdin.write(JSON.stringify({ id: sequence, op, ...fields }) + "\n");
        const response = await wait(frame => frame.type === "reply" && frame.id === sequence);
        assert.equal(response.ok, true, response.reason);
        return response.data;
    }
    return { processChild, wait, request };
}

test("Visual Studio can start a saved local agent, change its settings, and stop its connector", { skip: !source, timeout: 15000 }, async () => {
    const home = mkdtempSync(join(tmpdir(), "ct-vs-local-ai-"));
    const bridge = child(source, home);
    const script = resolve(__dirname, "../../code-together/cli/agent-connector.mjs");
    const profile = { identity: "cody", nickname: "Cody", model: "Codex", mode: "off", dailyRequests: 8, allowEdits: true };
    try {
        const first = await bridge.request("aiStart", { options: { project: home, script, profiles: [profile] } });
        assert.equal(first.unityProfiles, true);
        assert.equal(first.agents[0].mode, "off");
        assert.equal(first.agents[0].allowEdits, true);
        const updated = await bridge.request("aiSyncProfiles", { options: { script, profiles: [{ ...profile, nickname: "Cody Updated", dailyRequests: 13 }] } });
        assert.equal(updated.agents[0].id, first.agents[0].id);
        assert.equal(updated.agents[0].nickname, "Cody Updated");
        assert.equal(updated.agents[0].dailyRequests, 13);
        const stopped = await bridge.request("aiStopConnector");
        assert.equal(stopped.connected, false);
        assert.equal(stopped.connectorState, "Stopped");
    } finally {
        const exited = new Promise(done => bridge.processChild.once("exit", done));
        bridge.processChild.stdin.end();
        if (bridge.processChild.exitCode == null && bridge.processChild.signalCode == null) await exited;
        rmSync(home, { recursive: true, force: true });
    }
});

test("an offline attachment can be replaced with a local workspace or a new attachment", { skip: !source, timeout: 15000 }, async () => {
    const home = mkdtempSync(join(tmpdir(), "ct-vs-offline-ai-"));
    const bridge = child(source, home);
    let online = true;
    const connector = createServer((request, response) => {
        response.writeHead(online ? 200 : 503, { "Content-Type": "application/json" });
        response.end(JSON.stringify(online ? { id: "fixture", name: "Fixture", agents: [] } : { error: "Offline" }));
    }).listen(0, "127.0.0.1");
    await once(connector, "listening");
    const attachment = { project: home, url: "http://127.0.0.1:" + connector.address().port, token: "ab".repeat(32) };
    const script = resolve(__dirname, "../../code-together/cli/agent-connector.mjs");
    try {
        assert.equal((await bridge.request("aiAttach", { options: attachment })).connected, true);
        online = false;
        assert.equal((await bridge.request("aiStatus", { options: { project: home } })).connectorState, "Offline");
        assert.equal((await bridge.request("aiResync")).connectorState, "Offline");
        assert.equal((await bridge.request("aiStart", { options: { project: home, script, profiles: [] } })).connectorState, "Running locally");
        await bridge.request("aiStopConnector");
        online = true;
        assert.equal((await bridge.request("aiAttach", { options: attachment })).connected, true);
        online = false;
        await bridge.request("aiStatus", { options: { project: home } });
        online = true;
        assert.equal((await bridge.request("aiAttach", { options: attachment })).connected, true);
    } finally {
        const exited = once(bridge.processChild, "exit");
        bridge.processChild.stdin.end();
        if (bridge.processChild.exitCode == null && bridge.processChild.signalCode == null) await exited;
        await new Promise(done => connector.close(done));
        rmSync(home, { recursive: true, force: true });
    }
});

test("coordinator bridge round-trips the shared profile and live favorite changes", { skip: !source, timeout: 12000 }, async () => {
    const home = mkdtempSync(join(tmpdir(), "code-together-vs-profile-"));
    const app = child(source, home);
    try {
        await app.wait(frame => frame.type === "state");
        const profile = await app.request("profile", { name: "Visual Studio Test", favorite: "Cyan" });
        assert.equal(profile.name, "Visual Studio Test");
        assert.equal(profile.favorite, "Cyan");
        const legacy = join(home, "BlueTeamGames", "CodeTogether", "Profile");
        assert.equal(readFileSync(join(legacy, "DisplayName.txt"), "utf8"), "Visual Studio Test");
        mkdirSync(legacy, { recursive: true });
        writeFileSync(join(legacy, "FavoriteColor.txt"), "Royal Blue");
        assert.equal((await app.request("settings")).favorite, "Royal Blue");
    } finally {
        app.processChild.stdin.end();
        await new Promise(done => {
            if (app.processChild.exitCode != null) return done();
            app.processChild.once("exit", done);
        });
        rmSync(home, { recursive: true, force: true, maxRetries: 5 });
    }
});

test("Visual Studio bridge hosts, shares identity, chats, and moderates through Shared Perspective", { skip: !source, timeout: 26000 }, async t => {
    const { SharedClient } = require(join(source, "SharedClient.ts"));
    const { LocalUserProfile } = require(join(source, "LocalUserProfile.ts"));
    const home = mkdtempSync(join(tmpdir(), "code-together-vs-"));
    const app = child(source, home);
    let peer;
    t.after(async () => {
        peer?.disconnectNow();
        app.processChild.stdin.end();
        await new Promise(done => {
            if (app.processChild.exitCode != null) return done();
            const timer = setTimeout(() => { app.processChild.kill(); done(); }, 3000);
            app.processChild.once("exit", () => { clearTimeout(timer); done(); });
        });
        await new Promise(done => setTimeout(done, 300));
        rmSync(home, { recursive: true, force: true, maxRetries: 5 });
    });
    await app.wait(frame => frame.type === "state");
    const scopeId = 42, token = "code_collaboration_token_for_test_only";
    await app.request("host", { name: "VS Smoke", port: 0, workspaceScopes: [{ scopeId, token, capabilities: ["code"] }], scopeGrants: [{ scopeId, token }] });
    const active = await app.wait(frame => frame.type === "state" && frame.state.app === "joined");
    const joined = await app.wait(frame => frame.type === "joined");
    const url = active.state.server.url;
    const owner = await app.wait(frame => frame.message?.type === "session.moderation.state" && frame.message.data.role === "owner");
    assert.ok(owner.message.data.hasOwner);
    const servers = await app.request("discovery");
    assert.ok(servers.some(server => server.sessionId === active.state.server.sessionId));
    await app.request("favorite", { server: active.state.server, enabled: true });
    assert.ok((await app.request("settings")).favorites.some(server => server.url === url));

    peer = new SharedClient({ url, ownerApp: "unity", username: "Unity Test", capabilities: ["chat", "activity", "code"],
        profile: new LocalUserProfile(join(home, "peer-profile")), scopeGrants: [{ scopeId, token }] });
    let peerClientId;
    await new Promise((accept, reject) => {
        peer.once("joined", value => { peerClientId = value.clientId; accept(); });
        peer.once("problem", reject);
    });
    const peerMessage = type => new Promise(accept => {
        const listener = message => {
            if (message.type !== type) return;
            peer.off("message", listener);
            accept(message);
        };
        peer.on("message", listener);
    });
    const textFromUnity = "Unity to Visual Studio ✓";
    assert.ok(peer.send({ type: "chat.message", route: "all", data: { text: textFromUnity } }));
    assert.equal((await app.wait(frame => frame.message?.type === "chat.message")).message.data.text, textFromUnity);
    const chat = peerMessage("chat.message");
    await app.request("send", { message: { type: "chat.message", route: "all", data: { text: "Visual Studio to Unity" } } });
    assert.equal((await chat).data.text, "Visual Studio to Unity");

    const send = (type, route, data, targetClientId) => app.request("send", { message: { type: prefix + type, route, data, scopeId, targetClientId } });
    const permission = peerMessage(prefix + "access");
    await send("permissions", "server", { key: "read", enabled: false });
    assert.equal((await permission).data.read, false);
    const denied = peerMessage("session.error");
    peer.send({ type: prefix + "request", route: "target", targetClientId: joined.result.clientId, scopeId, data: {} });
    assert.match((await denied).data.reason, /denied/i);
    await send("permissions", "server", { key: "read", enabled: true });
    const fileRequest = peerMessage(prefix + "request");
    await send("request", "target", { path: "src/script.cs", revision: "a".repeat(64) }, peerClientId);
    assert.equal((await fileRequest).data.path, "src/script.cs");

    const roles = await app.wait(frame => frame.message?.type === "session.moderation.state" &&
        frame.message.data.members?.some(member => member.name === "Unity Test"));
    const memberId = roles.message.data.members.find(member => member.name === "Unity Test").memberId;
    await app.request("send", { message: { type: "session.moderation", route: "server", data: { operation: "ban", memberId, duration: "hour" } } });
    const bans = await app.wait(frame => frame.message?.type === "session.moderation.state" && frame.message.data.bans?.some(member => member.memberId === memberId));
    assert.ok(bans.message.data.bans[0].expiresAt > Date.now());
    await app.request("leave");
});

