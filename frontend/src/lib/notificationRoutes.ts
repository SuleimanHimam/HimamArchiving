/**
 * Where a notification takes its reader. Every target is a screen that reader can open: a result sent
 * to an employee lands in self-service, not on an HR screen that would refuse them. `?leave=` and
 * `?request=` make the target screen pick out the item the notification is about.
 *
 * Kept free of React and of the auth store so it can be tested on its own; `can` is the permission check.
 */
export interface NotificationTarget { entityType: string | null; entityId: number | null }

type Route = (id: number, can: (perm: string) => boolean) => string

/** An approval's result is sent as "approval:<request type>" with the source record's id. */
export const APPROVAL_RESULT_PREFIX = 'approval:'
/** One stage approved and it moved on: the same screens. */
const PROGRESS_PREFIX = 'progress:'

/** A leave request: HR staff see it on the leave screen (they may have filed it for someone); everyone else in self-service. */
const leave: Route = (id, can) => (can('HrLeave.View') ? `/app/hr-leave?leave=${id}` : `/app/me?leave=${id}`)

const issueRequest: Route = (id) => `/app/supply-requests?open=${id}`
const supplyDocument: Route = (id) => `/app/supply-documents?open=${id}`

const ROUTES: Record<string, Route> = {
  Document: (id) => `/app/documents/${id}`,
  DiwanMail: (id) => `/app/diwan/${id}`,
  InternalMail: (id) => `/app/internal/${id}`,
  // Kinds from before the diwan/internal split: no detail route survives, so their list.
  IncomingMail: () => '/app/diwan',
  OutgoingMail: () => '/app/diwan',
  Correspondence: () => '/app/internal',
  Destruction: () => '/app/disposition',
  Disposition: () => '/app/disposition',
  Letterhead: () => '/app/print-design',
  ReportTemplate: () => '/app/print-design',
  // An approval task waiting on the reader: the inbox, with that request picked out.
  ApprovalRequest: (id) => `/app/approvals?request=${id}`,
  // Nobody can decide the request: where an administrator corrects the structure.
  StrandedRequest: () => '/app/departments',
  // The reader now acts on a vacant seat, or no longer does: its requests are in the inbox.
  ActingAppointment: () => '/app/approvals',
  LeaveRequest: leave,
  // HR staff, told of somebody else's approved leave.
  LeaveRequestNotice: leave,
  ShiftRoster: (_id, can) => (can('HrShifts.View') ? '/app/hr-shifts' : '/app/me'),
  IssueRequest: issueRequest,
  SupplyDocument: supplyDocument,
  CountCycle: (id) => `/app/supply-counts/${id}`,
  // A piece that entered or left the reader's custody.
  Custody: () => '/app/me',
  WorkOrder: (id) => `/app/supply-maintenance?open=${id}`,
  // A shift to review for the accountant; for its cashier, one to count again.
  CashShift: (id, can) => (can('FinShifts.View') ? `/app/cash-shifts?open=${id}` : '/app/cash-desk'),
  BankDeposit: (id) => `/app/bank-deposits?open=${id}`,
  [`${APPROVAL_RESULT_PREFIX}hr.leave`]: leave,
  // One's own punch was not accepted, or a forgotten one was decided.
  AttendancePunch: () => '/app/me',
  [`${APPROVAL_RESULT_PREFIX}hr.punch`]: () => '/app/me',
  // A decided exception: writing is where it is used.
  [`${APPROVAL_RESULT_PREFIX}archive.mail-exception`]: () => '/app/internal/compose',
  [`${APPROVAL_RESULT_PREFIX}hr.action`]: () => '/app/hr-actions',
  [`${APPROVAL_RESULT_PREFIX}supply.issue`]: issueRequest,
  [`${APPROVAL_RESULT_PREFIX}supply.document`]: supplyDocument,
}

/** The screen for a notification, or null when it points nowhere (it is then only marked read). */
export function notificationRoute(n: NotificationTarget, can: (perm: string) => boolean): string | null {
  // A zero id is "no record" (e.g. a mail filed without a document).
  if (!n.entityType || !n.entityId) return null
  const type = n.entityType.startsWith(PROGRESS_PREFIX) ? APPROVAL_RESULT_PREFIX + n.entityType.slice(PROGRESS_PREFIX.length) : n.entityType
  return ROUTES[type]?.(n.entityId, can) ?? null
}

/** The records an entry of «نشاطي الأخير» opens. The rest have no screen of their own, or are named only by their module. */
const ACTIVITY = ['Document', 'LeaveRequest', 'IssueRequest', 'SupplyDocument', 'CountCycle', 'WorkOrder']

export function activityRoute(a: NotificationTarget & { action: string }, can: (perm: string) => boolean): string | null {
  return a.action === 'Delete' || !ACTIVITY.includes(a.entityType ?? '') ? null : notificationRoute(a, can)
}

/** The positive integer in `?<name>=`, or null. */
export function focusParam(search: URLSearchParams, name: string): number | null {
  const v = Number(search.get(name))
  return Number.isInteger(v) && v > 0 ? v : null
}
