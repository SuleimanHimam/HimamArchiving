import { test } from "node:test";
import assert from "node:assert/strict";
import { unitPathLabels, withUnitPaths } from "../src/lib/unitPath.ts";

const units = [
  { id: 1, parentId: null, name: "الهيئة" },
  { id: 2, parentId: 1, name: "معبر أ" },
  { id: 3, parentId: 1, name: "معبر ب" },
  { id: 4, parentId: 2, name: "قسم الموارد البشرية" },
  { id: 5, parentId: 3, name: "قسم الموارد البشرية" },
];

test("sections with the same name are told apart by their parents", () => {
  const labels = unitPathLabels(units);
  assert.equal(labels.get(4), "قسم الموارد البشرية ← معبر أ ← الهيئة");
  assert.equal(labels.get(5), "قسم الموارد البشرية ← معبر ب ← الهيئة");
  assert.equal(labels.get(1), "الهيئة");
});

test("the path is capped, and a cycle or a missing parent does not loop", () => {
  assert.equal(unitPathLabels(units, 2).get(4), "قسم الموارد البشرية ← معبر أ");
  const looped = unitPathLabels([{ id: 1, parentId: 2, name: "أ" }, { id: 2, parentId: 1, name: "ب" }]);
  assert.equal(looped.get(1), "أ ← ب");
  assert.equal(unitPathLabels([{ id: 9, parentId: 77, name: "يتيم" }]).get(9), "يتيم");
});

test("options keep their own fields and come sorted by path", () => {
  const options = withUnitPaths(units.map((u) => ({ ...u, isActive: true })));
  assert.deepEqual(options.map((o) => o.id), [1, 4, 5, 2, 3]);
  assert.ok(options.every((o) => o.isActive));
});
