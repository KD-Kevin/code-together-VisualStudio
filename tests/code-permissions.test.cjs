const assert = require("node:assert/strict");
const test = require("node:test");
const { withCodePermissions } = require("../src/code-permissions.cjs");

class SharedServer {
    data = new Map();
    clients = new Map();
    delivered = [];
    replies = [];
    errors = [];
    memberRole(client) { return client.role; }
    send(socket, message) { this.replies.push({ socket, message: structuredClone(message) }); }
    error(socket, reason) { this.errors.push({ socket, reason }); }
    broadcast(message) { for (const client of this.clients.values()) this.send(client.socket, message); }
    handleJSON(client, message) { this.delivered.push({ client, message }); }
}

const prefix = "code.collaboration.";
function client(role, scopeId) {
    return { role, socket: role, scopeAccess: new Map([[scopeId, new Set(["code"])]]) };
}
function call(server, sender, type, scopeId, data, route = "server") {
    server.handleJSON(sender, { type: prefix + type, route, scopeId, data });
}
const createServer = () => new (withCodePermissions(SharedServer))();

test("chat and session moderation use the original Shared Perspective server", () => {
    const server = createServer();
    const unity = client("admin", 1);
    for (const type of ["chat.message", "session.moderation"]) server.handleJSON(unity, { type });
    assert.deepEqual(server.delivered.map(entry => entry.message.type), ["chat.message", "session.moderation"]);
});

test("remote file requests and versions require a project grant and a target", () => {
    const server = createServer();
    const member = client("member", 1);
    call(server, member, "request", 2, {}, "target");
    call(server, member, "version", 1, {}, "all");
    assert.equal(server.errors.length, 2);
    call(server, member, "request", 1, {}, "target");
    call(server, member, "version", 1, {}, "target");
    assert.deepEqual(server.delivered.map(entry => entry.message.type), [prefix + "request", prefix + "version"]);
});

test("only Owner or Admin can change project permissions and revocation affects delivery", () => {
    const server = createServer();
    const member = client("member", 1);
    const admin = client("admin", 1);
    const outside = client("other", 2);
    server.clients = new Map([[1, member], [2, admin], [3, outside]]);
    call(server, member, "permissions", 1, { key: "read", enabled: false });
    call(server, admin, "permissions", 1, { key: "read", enabled: false });
    assert.deepEqual(server.replies.map(entry => entry.socket), ["member", "admin"]);
    call(server, member, "cursor", 1, {}, "others");
    call(server, member, "version", 1, {}, "target");
    assert.equal(server.errors.length, 3);
    assert.equal(server.delivered.length, 0);
});

test("suggestions and sync have separate permissions", () => {
    const server = createServer();
    const member = client("member", 1);
    const owner = client("owner", 1);
    call(server, member, "suggestion", 1, {}, "target");
    call(server, member, "sync", 1, {}, "target");
    call(server, owner, "session-permissions", undefined, { key: "write", enabled: true });
    call(server, member, "sync", 1, {}, "target");
    call(server, owner, "permissions", 1, { key: "sync", enabled: true });
    call(server, owner, "permissions", 1, { key: "suggest", enabled: false });
    call(server, member, "suggestion", 1, {}, "target");
    call(server, member, "sync", 1, {}, "target");
    assert.deepEqual(server.delivered.map(entry => entry.message.type), [prefix + "suggestion", prefix + "sync"]);
    assert.equal(server.errors.length, 3);
});

test("applying a change rechecks current rights and the sender's membership", () => {
    const server = createServer();
    const owner = client("owner", 1);
    const member = client("member", 1);
    const deniedProject = client("member", 2);
    server.clients = new Map([[2, member], [3, deniedProject]]);
    const nonce = "1".repeat(32);
    call(server, owner, "authorize", 1, { nonce, source: 2, kind: "suggestion" });
    assert.equal(server.replies.at(-1).message.data.permitted, true);
    call(server, owner, "session-permissions", undefined, { key: "write", enabled: true });
    call(server, owner, "authorize", 1, { nonce, source: 2, kind: "suggestion" });
    assert.equal(server.replies.at(-1).message.data.permitted, true);
    call(server, owner, "authorize", 1, { nonce, source: 3, kind: "suggestion" });
    assert.equal(server.replies.at(-1).message.data.permitted, false);
    call(server, owner, "permissions", 1, { key: "suggest", enabled: false });
    call(server, owner, "authorize", 1, { nonce, source: 2, kind: "suggestion" });
    assert.equal(server.replies.at(-1).message.data.permitted, false);
});

test("session annotation rules apply across project scopes and only privileged users can edit them", () => {
    const server = createServer();
    const member = client("member", 1);
    const teammate = client("teammate", 2);
    const admin = client("admin", 1);
    const observer = client("observer", 3);
    observer.scopeAccess.clear();
    server.clients = new Map([[1, member], [2, teammate], [3, admin], [4, observer]]);
    call(server, member, "session-permissions", undefined, { key: "draw", enabled: false });
    assert.equal(server.scriptRules.draw, true);
    for (const [key, kind] of [["draw", "Draw"], ["highlight", "Highlight"], ["ping", "Ping"]]) {
        call(server, admin, "session-permissions", undefined, { key, enabled: false });
        const published = server.replies.findLast(entry => entry.socket === observer.socket);
        assert.equal(JSON.parse(published.message.data.value)[key], false);
        call(server, member, "mark", 1, { kind }, "others");
        call(server, teammate, "mark", 2, { kind }, "others");
        assert.equal(server.delivered.length, 0);
        call(server, admin, "session-permissions", undefined, { key, enabled: true });
    }
    assert.equal(server.errors.length, 7);
    call(server, teammate, "mark", 2, { kind: "Ping" }, "others");
    assert.equal(server.delivered.length, 1);
});
