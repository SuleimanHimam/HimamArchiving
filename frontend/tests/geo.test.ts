import { test } from "node:test";
import assert from "node:assert/strict";
import { failureOf, FixError, locationBlocked } from "../src/lib/geo.ts";

test("each browser refusal has its own reason", () => {
  assert.equal(failureOf(1), "denied");
  assert.equal(failureOf(2), "unavailable");
  assert.equal(failureOf(3), "timeout");
  assert.equal(new FixError("insecure").reason, "insecure");
});

test("outside a browser there is no position to give", () => {
  assert.equal(locationBlocked(), "unsupported");
});
