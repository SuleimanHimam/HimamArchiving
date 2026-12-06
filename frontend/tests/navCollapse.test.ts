import { test } from "node:test";
import assert from "node:assert/strict";
import { isNavActive, navCollapseKey, readCollapsed, toggleCollapsed } from "../src/lib/navCollapse.ts";

const store = (value: string | null) => ({ getItem: () => value });

test("folded groups are kept per user", () => {
  assert.equal(navCollapseKey(7), "sanad.navCollapsed.7");
  assert.notEqual(navCollapseKey(7), navCollapseKey(8));
});

test("a missing or corrupt stored value reads as nothing folded", () => {
  assert.deepEqual(readCollapsed(store(null), "k"), []);
  assert.deepEqual(readCollapsed(store("{oops"), "k"), []);
  assert.deepEqual(readCollapsed(store('{"a":1}'), "k"), []);
  assert.deepEqual(readCollapsed(store('["supply", 3, "hr"]'), "k"), ["supply", "hr"]);
});

test("toggling folds and unfolds one group without touching the others", () => {
  assert.deepEqual(toggleCollapsed(["hr"], "supply"), ["hr", "supply"]);
  assert.deepEqual(toggleCollapsed(["hr", "supply"], "hr"), ["supply"]);
});

test("a link is active on its page and the pages under it, home only on itself", () => {
  assert.ok(isNavActive("/app/hr-employees/12", "/app/hr-employees"));
  assert.ok(!isNavActive("/app/hr-employees-x", "/app/hr-employees"));
  assert.ok(isNavActive("/app", "/app", true));
  assert.ok(!isNavActive("/app/diwan", "/app", true));
});
