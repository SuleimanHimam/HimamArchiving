import { test } from "node:test";
import assert from "node:assert/strict";
import { activityRoute, focusParam, notificationRoute } from "../src/lib/notificationRoutes.ts";

const employee = () => false;
const hrClerk = (p: string) => p === "HrLeave.View" || p === "HrShifts.View";

test("a leave result sends an employee to self-service with the request picked out", () => {
  assert.equal(notificationRoute({ entityType: "approval:hr.leave", entityId: 42 }, employee), "/app/me?leave=42");
  assert.equal(notificationRoute({ entityType: "LeaveRequest", entityId: 42 }, employee), "/app/me?leave=42");
});

test("HR staff open a leave result on the leave screen", () => {
  assert.equal(notificationRoute({ entityType: "LeaveRequestNotice", entityId: 42 }, hrClerk), "/app/hr-leave?leave=42");
  assert.equal(notificationRoute({ entityType: "approval:hr.leave", entityId: 42 }, hrClerk), "/app/hr-leave?leave=42");
});

test("a request with no approver opens the structure, where it is corrected", () => {
  assert.equal(notificationRoute({ entityType: "StrandedRequest", entityId: 7 }, employee), "/app/departments");
});

test("an acting appointment opens the inbox its requests come to", () => {
  assert.equal(notificationRoute({ entityType: "ActingAppointment", entityId: 7 }, employee), "/app/approvals");
});

test("a cash shift opens the review for the accountant and the desk for its cashier", () => {
  const accountant = (p: string) => p === "FinShifts.View";
  assert.equal(notificationRoute({ entityType: "CashShift", entityId: 9 }, accountant), "/app/cash-shifts?open=9");
  assert.equal(notificationRoute({ entityType: "CashShift", entityId: 9 }, employee), "/app/cash-desk");
  assert.equal(notificationRoute({ entityType: "BankDeposit", entityId: 3 }, accountant), "/app/bank-deposits?open=3");
});

test("an approval task opens the inbox on that request", () => {
  assert.equal(notificationRoute({ entityType: "ApprovalRequest", entityId: 7 }, employee), "/app/approvals?request=7");
});

test("mail notifications open the mail itself, on routes that exist", () => {
  assert.equal(notificationRoute({ entityType: "DiwanMail", entityId: 3 }, employee), "/app/diwan/3");
  assert.equal(notificationRoute({ entityType: "InternalMail", entityId: 4 }, employee), "/app/internal/4");
  assert.equal(notificationRoute({ entityType: "IncomingMail", entityId: 5 }, employee), "/app/diwan");
});

test("a shift roster goes to self-service for an employee without the shifts screen", () => {
  assert.equal(notificationRoute({ entityType: "ShiftRoster", entityId: 1 }, employee), "/app/me");
  assert.equal(notificationRoute({ entityType: "ShiftRoster", entityId: 1 }, hrClerk), "/app/hr-shifts");
});

test("supply notifications open the item they are about", () => {
  assert.equal(notificationRoute({ entityType: "SupplyDocument", entityId: 9 }, employee), "/app/supply-documents?open=9");
  assert.equal(notificationRoute({ entityType: "approval:supply.document", entityId: 9 }, employee), "/app/supply-documents?open=9");
  assert.equal(notificationRoute({ entityType: "IssueRequest", entityId: 5 }, employee), "/app/supply-requests?open=5");
  assert.equal(notificationRoute({ entityType: "CountCycle", entityId: 2 }, employee), "/app/supply-counts/2");
  assert.equal(notificationRoute({ entityType: "Custody", entityId: 1 }, employee), "/app/me");
});

test("no type, no record, or an unknown type points nowhere", () => {
  assert.equal(notificationRoute({ entityType: null, entityId: 1 }, employee), null);
  assert.equal(notificationRoute({ entityType: "Correspondence", entityId: 0 }, employee), null);
  assert.equal(notificationRoute({ entityType: "Unknown", entityId: 1 }, employee), null);
});

test("focusParam reads only a positive whole number", () => {
  assert.equal(focusParam(new URLSearchParams("leave=12"), "leave"), 12);
  assert.equal(focusParam(new URLSearchParams("leave=abc"), "leave"), null);
  assert.equal(focusParam(new URLSearchParams("leave=-3"), "leave"), null);
  assert.equal(focusParam(new URLSearchParams(""), "leave"), null);
});

test("an activity entry opens its record, unless it was deleted or has no screen", () => {
  assert.equal(activityRoute({ action: "Create", entityType: "SupplyDocument", entityId: 3 }, employee), "/app/supply-documents?open=3");
  assert.equal(activityRoute({ action: "Delete", entityType: "Document", entityId: 3 }, employee), null);
  // Says which module, not which of its two kinds of letter.
  assert.equal(activityRoute({ action: "Create", entityType: "Correspondence", entityId: 3 }, employee), null);
  assert.equal(activityRoute({ action: "Create", entityType: "IssueRequest", entityId: 0 }, employee), null);
});
