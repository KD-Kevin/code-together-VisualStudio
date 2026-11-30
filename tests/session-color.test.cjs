const assert = require("node:assert/strict");
const { test } = require("node:test");
const { canUseFavoriteColor } = require("../src/session-color.cjs");

test("a favorite can become the session color when it is free", () => {
    const roster = [{ userId: 1, color: "#123456" }, { userId: 2, color: "#ABCDEF" }];
    assert.equal(canUseFavoriteColor(roster, 1, "#FF8800"), true);
    assert.equal(canUseFavoriteColor(roster, 1, "#abcdef"), false);
    assert.equal(canUseFavoriteColor(roster, 1, "#123456"), false);
    assert.equal(canUseFavoriteColor(roster, 3, "#FF8800"), false);
});
