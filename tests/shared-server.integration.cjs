const assert = require("node:assert/strict");
const { createHash } = require("node:crypto");
const { EventEmitter } = require("node:events");
const { mkdtempSync, rmSync } = require("node:fs");
const { tmpdir } = require("node:os");
const { join } = require("node:path");
const { test } = require("node:test");
const { withCodePermissions } = require("../src/code-permissions.cjs");

const source = process.env.SHARED_PERSPECTIVE_TEST_SOURCE;
const prefix = "code.collaboration.";

class TestSocket extends EventEmitter {
    readyState = 1;
    frames = [];
    send(frame) { this.frames.push(JSON.parse(frame)); }
    receive(message) { this.emit("message", Buffer.from(JSON.stringify(message)), false); }
    close() { this.readyState = 3; this.emit("close"); }
    terminate() { this.close(); }
    last(type) { return this.frames.findLast(frame => frame.type === type); }
}

test("shared server enforces file grants and session moderation across adapter identities", { skip: !source }, async () => {
    const { SharedServer } = require(join(source, "SharedServer.ts"));
    const { openModerationStore } = require(join(source, "ModerationStore.ts"));
    const { LocalUserProfile } = require(join(source, "LocalUserProfile.ts"));
    const { SessionIdentity, identityJoinPayload } = require(join(source, "SessionIdentity.ts"));
    const home = mkdtempSync(join(tmpdir(), "code-together-vs-server-"));
    const ownerProfile = new LocalUserProfile(join(home, "owner"));
    const moderation = await openModerationStore(join(home, "moderation.json"), "hosted", {}, ownerProfile);
    const grant = { scopeId: 72, token: "test_only_project_token_for_shared_server" };
    const otherProject = { scopeId: 83, token: "test_only_token_for_the_other_workspace" };
    const Server = withCodePermissions(SharedServer);
    const server = new Server({
        name: "Adapter Protocol Smoke", port: 0, password: "", mode: "standalone", moderation, codeMaxUsers: 2,
        workspaceScopes: [{ ...grant, capabilities: ["code"] }, { ...otherProject, capabilities: ["code"] }]
    });

    async function connect(ownerApp, username, profile, scopes, accepted = true) {
        const socket = new TestSocket();
        server.onConnection(socket);
        const session = socket.last("session.info").data;
        const identity = await SessionIdentity.load(profile, session.identityScope);
        const data = { ownerApp, username, capabilities: ["code", "chat"], scopeGrants: scopes };
        data.identityProof = { publicKey: identity.publicKey, signature: identity.sign(session.identityChallenge, "join", identityJoinPayload(data)) };
        socket.receive({ type: "session.join", route: "server", data });
        const joined = socket.last("session.joinResult").data;
        assert.equal(joined.accepted, accepted, joined.reason);
        return { socket, identity, session, joined };
    }

    try {
        await server.ready;
        const visualStudio = await connect("visual-studio", "Visual Studio", ownerProfile, [grant, otherProject]);
        const guestProfile = new LocalUserProfile(join(home, "guest"));
        const unity = await connect("unity", "Remote teammate", guestProfile, [grant, otherProject]);
        const unreal = await connect("unreal", "Remote teammate", guestProfile, [grant]);
        assert.deepEqual(visualStudio.joined.scopeIds, [grant.scopeId, otherProject.scopeId]);
        const unrelatedProfile = new LocalUserProfile(join(home, "unscoped"));
        const full = await connect("godot", "Unscoped participant", unrelatedProfile, [], false);
        assert.match(full.joined.reason, /maximum number of users/);
        assert.equal(full.session.maxUsers, 2);
        assert.equal(full.session.clientCount, 3);
        assert.equal(full.session.userCount, 2);
        server.updateHost("Updated Adapter Protocol Smoke", 3);
        const unrelated = await connect("godot", "Unscoped participant", unrelatedProfile, []);
        assert.equal(unrelated.session.maxUsers, 3);
        assert.equal(unrelated.session.name, "Updated Adapter Protocol Smoke");
        assert.equal(visualStudio.socket.last("session.moderation.state").data.role, "owner");
        assert.equal(unity.joined.userId, unreal.joined.userId);
        assert.notEqual(unity.joined.clientId, unreal.joined.clientId);

        const aiType = "code-together.ai";
        assert.ok(unreal.joined.sessionData.some(([key, value]) => key === aiType && value === "1"));
        let asked;
        await server.sessionAgents.setWorkspace({
            snapshot: async () => ({ name: "Project", token: "local-only",
                agents: [{ id: "reviewer", nickname: "Reviewer", ready: true, mode: "on-request", allowEdits: true }] }),
            ask: async options => { asked = options; return { nickname: "Reviewer", reply: "Review complete" }; }
        });
        const workspace = unity.socket.last(aiType).data.workspace;
        assert.equal(workspace.editable, false);
        assert.equal(workspace.token, undefined);
        assert.equal(workspace.agents[0].allowEdits, false);
        assert.equal(asked, undefined);
        const requestId = "12345678901234567890123456789012";
        unreal.socket.receive({ type: aiType, route: "server", data: { state: "ask", agent: "reviewer", prompt: "Review the scene", request: requestId } });
        await new Promise(setImmediate);
        assert.equal(unreal.socket.last(aiType).data.request, requestId);
        assert.equal(unreal.socket.last(aiType).data.reply, "Review complete");
        assert.match(asked.prompt, /"adapter":"unreal"/);
        assert.equal(asked.sessionId, server.sessionId);
        assert.equal(unity.socket.last(aiType).data.state, "workspace");
        await server.sessionAgents.setWorkspace(null);
        assert.equal(unity.socket.last(aiType).data.workspace.connected, false);

        visualStudio.socket.receive({ type: "chat.message", route: "all", data: { text: "Across the session" } });
        assert.equal(unity.socket.last("chat.message").data.text, "Across the session");
        assert.equal(unrelated.socket.last("chat.message").data.text, "Across the session");
        unity.socket.receive({ type: "chat.message", route: "all", data: { text: "From Unity" } });
        assert.equal(visualStudio.socket.last("chat.message").data.text, "From Unity");

        const path = "src/changed.cs";
        const text = "unsaved version";
        const revision = createHash("sha256").update(text).digest("hex");
        const request = { type: prefix + "request", targetClientId: visualStudio.joined.clientId, scopeId: grant.scopeId,
            route: "target", data: { path, revision } };
        unrelated.socket.receive(request);
        assert.equal(visualStudio.socket.last(prefix + "request"), undefined);
        assert.match(unrelated.socket.last("session.error").data.reason, /grant/i);
        unity.socket.receive(request);
        assert.equal(visualStudio.socket.last(prefix + "request").sourceClientId, unity.joined.clientId);
        visualStudio.socket.receive({ type: prefix + "version", targetClientId: unity.joined.clientId, scopeId: grant.scopeId,
            route: "target", data: { path, revision, text } });
        assert.equal(unity.socket.last(prefix + "version").data.text, text);
        assert.equal(unrelated.socket.last(prefix + "version"), undefined);

        const context = { owner: visualStudio.joined.clientId, path, revision, caret: 9, top: 0, left: 0, following: false };
        visualStudio.socket.receive({ type: prefix + "context", route: "others", scopeId: otherProject.scopeId, data: context });
        const followed = unity.socket.last(prefix + "context");
        assert.deepEqual(followed.data, context);
        assert.equal(followed.sourceUserId, visualStudio.joined.userId);
        assert.equal(followed.sourceClientId, visualStudio.joined.clientId);
        assert.equal(unreal.socket.last(prefix + "context"), undefined);
        assert.equal(unrelated.socket.last(prefix + "context"), undefined);

        const personalRules = { write: true, draw: true, highlight: false, ping: true, suggest: true };
        visualStudio.socket.receive({ type: prefix + "script-policy", route: "others", scopeId: otherProject.scopeId, data: personalRules });
        const announced = unity.socket.last(prefix + "script-policy");
        assert.deepEqual(announced.data, personalRules);
        assert.equal(announced.sourceClientId, visualStudio.joined.clientId);
        assert.equal(unrelated.socket.last(prefix + "script-policy"), undefined);
        visualStudio.socket.receive({ type: prefix + "script-lock", route: "others", scopeId: otherProject.scopeId, data: { path, locked: true } });
        assert.deepEqual(unity.socket.last(prefix + "script-lock").data, { path, locked: true });
        assert.equal(unrelated.socket.last(prefix + "script-lock"), undefined);

        const draft = { type: prefix + "edit", targetClientId: visualStudio.joined.clientId, route: "target",
            scopeId: otherProject.scopeId, data: { nonce: "2".repeat(32), path, revision, start: 0, before: "unsaved", after: "reviewed" } };
        unity.socket.receive(draft);
        assert.match(unity.socket.last("session.error").data.reason, /denied/i);
        assert.equal(visualStudio.socket.last(prefix + "edit"), undefined);
        visualStudio.socket.receive({ type: prefix + "session-permissions", route: "server", data: { key: "write", enabled: true } });
        assert.equal(JSON.parse(unrelated.socket.last("session.data.changed").data.value).write, true);
        unreal.socket.receive(draft);
        assert.match(unreal.socket.last("session.error").data.reason, /grant/i);
        unity.socket.receive(draft);
        assert.equal(visualStudio.socket.last(prefix + "edit").sourceClientId, unity.joined.clientId);
        visualStudio.socket.receive({ type: prefix + "edit-result", route: "target", scopeId: otherProject.scopeId,
            targetClientId: unity.joined.clientId, data: { nonce: draft.data.nonce, error: null } });
        assert.equal(unity.socket.last(prefix + "edit-result").data.nonce, draft.data.nonce);
        assert.equal(unreal.socket.last(prefix + "edit-result"), undefined);

        const inspection = { type: prefix + "inspect-request", route: "target", scopeId: grant.scopeId, targetClientId: visualStudio.joined.clientId,
            data: { nonce: "3".repeat(32), path } };
        unrelated.socket.receive(inspection);
        assert.equal(visualStudio.socket.last(prefix + "inspect-request"), undefined);
        unity.socket.receive(inspection);
        assert.equal(visualStudio.socket.last(prefix + "inspect-request").sourceClientId, unity.joined.clientId);

        visualStudio.socket.receive({ type: prefix + "permissions", route: "server", scopeId: grant.scopeId, data: { key: "read", enabled: false } });
        unity.socket.receive(inspection);
        assert.match(unity.socket.last("session.error").data.reason, /denied/i);
        assert.equal(visualStudio.socket.frames.filter(frame => frame.type === prefix + "inspect-request").length, 1);
        unity.socket.receive(request);
        assert.match(unity.socket.last("session.error").data.reason, /denied/i);
        assert.equal(visualStudio.socket.frames.filter(frame => frame.type === prefix + "request").length, 1);

        const payload = JSON.stringify({ sequence: 1, command: { operation: "ban", memberId: unity.identity.memberId, duration: "hour" } });
        visualStudio.socket.receive({ type: "session.moderation", route: "server",
            data: { payload, signature: visualStudio.identity.sign(visualStudio.session.identityChallenge, "moderate", payload) } });
        assert.equal(unity.socket.readyState, 3);
        assert.equal(unreal.socket.readyState, 3);
        assert.equal(unrelated.socket.readyState, 1);
        assert.ok(visualStudio.socket.last("session.moderation.state").data.bans[0].expiresAt > Date.now());
    } finally {
        await server.close();
        rmSync(home, { recursive: true, force: true });
    }
});
