import { test } from "node:test";
import assert from "node:assert/strict";
import { duration, minutesBetween, minutesLeft, spanText } from "../src/lib/departures.ts";
import { monthSummary } from "../src/lib/monthSummary.ts";

const t = (key: string, o: Record<string, unknown> = {}) => `${key.split(".").pop()}${Object.values(o).length ? `[${Object.values(o).join(",")}]` : ""}`;
const span = (o: object) => ({ from: "10:00", to: "11:40", minutes: 100, approved: 60, over: 40, requestNumber: "HR-LV-1", typeName: "x", inferred: false, open: false, ...o });

test("time between two hours of a day, and in words", () => {
  assert.equal(minutesBetween("10:05", "11:40"), 95);
  assert.equal(minutesBetween("11:40", "10:05"), 0);
  assert.equal(minutesLeft("13:00", "08:00", "15:00"), 120);
  assert.equal(minutesLeft("23:30", "23:00", "07:00"), 450);
  assert.equal(minutesLeft("06:00", "23:00", "07:00"), 60);
  assert.equal(duration(t, 95), "hours[1] minutes[35]");
  assert.equal(duration(t, 120), "hours[2]");
  assert.equal(duration(t, 0), "minutes[0]");
});

test("a departure says how long, and what no request covers", () => {
  assert.equal(spanText(t, span({})), "10:00–11:40 · hours[1] minutes[40] · overRequest[minutes[40]] · HR-LV-1");
  assert.equal(spanText(t, span({ approved: 0, over: 100, requestNumber: null, inferred: true })), "10:00–11:40 · hours[1] minutes[40] · noRequest[hours[1] minutes[40]] · inferred");
  assert.equal(spanText(t, span({ to: null, open: true, over: 100, requestNumber: null })), "10:00–… · hours[1] minutes[40]");
});

test("the month counts the time really out, and a request the punches do not show as it was asked", () => {
  const leave = (number: string, quantity: number) => ({ kind: "Departure", unit: "Hours", status: "Approved", fromDate: "2026-12-03", quantity, number }) as never;
  const day = { state: "Present", firstIn: "08:00", exceptions: [], departures: [span({}), span({ minutes: 20, requestNumber: null })] };
  assert.equal(monthSummary([day], [leave("HR-LV-1", 1), leave("HR-LV-2", 1.5)], { year: 2026, month: 12 }).departureHours, 3.5);
});
