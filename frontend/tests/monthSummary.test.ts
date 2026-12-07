import { test } from "node:test";
import assert from "node:assert/strict";
import { monthSummary } from "../src/lib/monthSummary.ts";

const ex = (kind: "Late" | "Absent", minutes: number) => ({ kind, minutes }) as never;
const departure = (fromDate: string, quantity: number, status = "Approved") =>
  ({ kind: "Departure", unit: "Hours", status, fromDate, quantity }) as never;

test("a month of attendance adds up", () => {
  const days = [
    { state: "Present", firstIn: "08:00", exceptions: [] },
    { state: "Exception", firstIn: "08:40", exceptions: [ex("Late", 30)] },
    { state: "Exception", firstIn: null, exceptions: [ex("Absent", 420)] },
    { state: "Leave", firstIn: null, exceptions: [] },
    { state: "Planned", firstIn: null, exceptions: [] },
  ];
  const leaves = [departure("2026-12-03", 2), departure("2026-12-20", 1.5), departure("2026-12-21", 3, "Submitted"), departure("2026-11-30", 4)];
  assert.deepEqual(monthSummary(days, leaves, { year: 2026, month: 12 }),
    { worked: 2, leave: 1, absent: 1, lateMinutes: 30, departureHours: 3.5 });
});
