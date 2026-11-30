const test = require("node:test");
const assert = require("node:assert/strict");
const { DeveloperSceneRelay, event } = require("../src/DeveloperSceneRelay.cjs");

test("Unity camera poses only reach requesting Unity teammates in the same project", () => {
    const unity = (id, app = "unity") => ({ id, socket: id, user: { userId: id, participantKind: "human" }, presence: { ownerApp: app } });
    const lead = unity(1), follower = unity(2), otherProject = unity(3), ide = unity(4, "visual-studio");
    const messages = [];
    const relay = new DeveloperSceneRelay({ clients: new Map([[1, lead], [2, follower], [3, otherProject], [4, ide]]), send: (socket, frame) => messages.push({ socket, frame }) });
    const project = "a".repeat(32), different = "b".repeat(32), scene = "c".repeat(32);
    const pose = { project, scene, x: 1, y: 2, z: 3, qx: 0, qy: 0, qz: 0, qw: 1, viewSize: 7, orthographic: false };
    const send = (client, data) => relay.handle(client, { type: event, route: "server", data });
    send(lead, pose);
    assert.equal(messages.length, 0);
    send(otherProject, { project: different, followUser: 1 });
    send(ide, { project, followUser: 1 });
    assert.equal(messages.length, 0);
    send(follower, { project, followUser: 1 });
    assert.deepEqual(messages, [{ socket: 2, frame: { type: event, route: "target", targetClientId: 2, sourceClientId: 1, sourceUserId: 1, data: pose } }]);
    send(lead, { project, scene: "" });
    send(unity(5), { project, followUser: 1 });
    assert.equal(messages.length, 1);
});

test("Unreal map following and pings stay within the engine and project", () => {
    const { ping, pingScene } = require("../src/DeveloperSceneRelay.cjs");
    const client = (id, ownerApp) => ({ id, socket: id, user: { userId: id, participantKind: "human" }, presence: { ownerApp } });
    const lead = client(1, "unreal"), follower = client(2, "unreal"), unity = client(3, "unity");
    const messages = [];
    const relay = new DeveloperSceneRelay({ clients: new Map([[1, lead], [2, follower], [3, unity]]),
        send: (socket, frame) => messages.push({ socket, frame }) });
    const project = "a".repeat(32), scene = "/Game/Maps/TestMap";
    const pose = { project, scene, x: 90, y: 2, z: 3, qx: 0, qy: 0, qz: 0, qw: 1, viewSize: 90, orthographic: false };
    const follow = (peer, data) => relay.handle(peer, { type: event, route: "server", data });
    follow(lead, { ...pose, scene: "/Game/../Forbidden" });
    follow(unity, { project, followUser: 1 });
    assert.equal(messages.length, 0);
    follow(lead, pose);
    follow(follower, { project, followUser: 1 });
    assert.equal(messages.length, 1);
    assert.deepEqual(messages[0].frame.data, pose);
    const key = project + ":" + scene;
    for (const peer of [lead, follower, unity])
        relay.handlePing(peer, { type: pingScene, route: "server", data: { scene: key } });
    relay.handlePing(lead, { type: ping, route: "others", data: { scene: key, x: 1, y: 2, z: 3 } });
    assert.equal(messages.length, 2);
    assert.equal(messages[1].socket, 2);
    assert.equal(messages[1].frame.sourceUserId, 1);
});
