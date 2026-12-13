import { api } from './api'

/* The workflow engine's client. There is no workflow inbox: a run reaches people through المراسلات,
   so what lives here is the route configuration, the caller's task list, and the strip a piece of
   correspondence shows about the run it belongs to. */

// WorkflowActionType is a [Flags] enum on the server; a stage's AllowedActions is a comma-joined
// string of the names, which is what `stageAllows` below parses.
export const WF_ACTION = {
  Approve: 1, Reject: 2, Forward: 4, Hold: 8, Return: 16, Comment: 32, Close: 64, RequestChanges: 128,
} as const

export type WfActionName = keyof typeof WF_ACTION

export const WF_ACTIONS: { name: WfActionName; value: number; label: string; cls: string; needsNote: boolean }[] = [
  { name: 'Approve', value: 1, label: 'اعتماد', cls: 'btn-primary', needsNote: false },
  { name: 'RequestChanges', value: 128, label: 'إعادة للتعديل', cls: 'btn-ghost', needsNote: true },
  { name: 'Return', value: 16, label: 'إرجاع للمرحلة السابقة', cls: 'btn-ghost', needsNote: false },
  { name: 'Reject', value: 2, label: 'رفض', cls: 'btn-seal', needsNote: true },
  { name: 'Close', value: 64, label: 'إغلاق', cls: 'btn-ghost', needsNote: false },
]

/** True when a stage's AllowedActions includes this action. Accepts the flag names ("Approve, Reject")
 *  and the numeric form ("131") that SQL Server returns when the worklist projects the enum in SQL. */
export function stageAllows(allowedActions: string | null | undefined, name: WfActionName): boolean {
  if (!allowedActions) return false
  const trimmed = allowedActions.trim()
  if (/^\d+$/.test(trimmed)) return (Number(trimmed) & WF_ACTION[name]) !== 0
  return trimmed.split(',').map((s) => s.trim()).includes(name)
}

export interface WorklistItem {
  taskId: number
  workflowInstanceId: number
  entityType: string
  entityId: number
  definitionName: string
  stageName: string
  status: string
  dueAt: string
  isOverdue: boolean
  allowedActions: string
}

export interface WorkflowTimelineEntry {
  at: string
  kind: 'Submitted' | 'Sent' | 'Approved' | 'Rejected' | 'ChangesRequested' | 'Returned' | 'Closed' | 'Completed' | 'Withdrawn' | 'ResultSent' | string
  stageName: string
  actorName: string | null
  note: string | null
  internalMailId: number | null
}

/** The strip a correspondence view shows: where the run is, and whether it waits on this reader. */
export interface WorkflowMailContext {
  instanceId: number
  workflowDefinitionId: number
  definitionName: string
  status: 'Running' | 'Completed' | 'Rejected' | 'Cancelled' | 'ChangesRequested' | string
  rootInternalMailId: number
  currentStageName: string | null
  stepNumber: number
  totalSteps: number
  mailRole: 'Origin' | 'Step' | 'Result' | null
  actionRequired: boolean
  myTaskId: number | null
  myTaskAllowedActions: string | null
  myTaskDueAt: string | null
  canResubmit: boolean
  timeline: WorkflowTimelineEntry[]
}

/** Workflow columns on an inbox row. */
export interface WorkflowMailBadge {
  instanceId: number
  definitionName: string
  status: string
  currentStageName: string | null
  stepNumber: number
  totalSteps: number
  actionRequired: boolean
  myTaskId: number | null
  mailRole: string | null
}

// ---- Definitions (admin designer) ----

export interface WorkflowDefinitionListItem {
  id: number
  name: string
  triggerModule: string
  version: number
  isActive: boolean
  stageCount: number
  mailCategoryId: number | null
  mailCategoryName: string | null
  /** Requests that have run on this route; above zero its stages are frozen. */
  runCount: number
}

export interface WorkflowStageDto {
  id: number
  name: string
  order: number
  assigneeType: string
  assigneePositionId: number | null
  assigneeOrgUnitId: number | null
  assigneeUserId: number | null
  responseHours: number
  escalateAfterHours: number | null
  escalateToPositionId: number | null
  allowedActions: string
  isFinal: boolean
  type: string
  conditionExpression: string | null
  parallelGroupId: number | null
  requiresAllParallelComplete: boolean
  assignmentType: string
  assignmentExpression: string | null
  requiresCorrespondence: boolean
  rejectBehavior: string
  returnResume: string
  minimumApprovals: number | null
  /** Palette key the administrator painted the stage with; null = the default tile. */
  color: string | null
  /** The personnel unit's check: printed in its own section of the paper form. */
  isHrAudit: boolean
}

export interface WorkflowDefinitionDto {
  id: number
  name: string
  description: string | null
  triggerModule: string
  documentTypeId: number | null
  mailCategoryId: number | null
  version: number
  isActive: boolean
  stages: WorkflowStageDto[]
  runCount: number
}

/** Numeric enum values as the API expects them on create. */
export const ASSIGNEE_TYPE = { Position: 0, OrgUnit: 1, Role: 2, User: 3, DirectManager: 4 } as const
export const STAGE_TYPE = { Sequential: 0, Parallel: 1, Conditional: 2 } as const
export const ASSIGNMENT_TYPE = {
  Static: 0, OrgHierarchy: 1, DocumentOwnerDepartment: 2, DepartmentHead: 3, GeneralDirector: 4,
} as const
export const REJECT_BEHAVIOR = { StopAndReturnToRequester: 0, ReturnToPreviousStage: 1 } as const
export const RETURN_RESUME = { ResumeAtSameStage: 0, RestartFromStart: 1 } as const

/** Operators the server's condition evaluator understands (WorkflowConditionEvaluator). */
export const CONDITION_OPERATORS = ['equals', 'notEquals', 'greaterThan', 'lessThan', 'contains', 'isEmpty'] as const
export type ConditionOperator = (typeof CONDITION_OPERATORS)[number]

/** Values a condition can test, as the engine builds them for a run. Document fields exist only on
 *  runs started from a document; `action` (the last action taken) exists on every run. */
export const CONDITION_FIELDS = ['action', 'Title', 'Status', 'Confidentiality', 'DocumentTypeId'] as const

/** Values an approval-request path can test: the request type, and what the request's module exposes
 *  (PersonnelActionEffectHandler.ConditionFields for personnel actions). For an action on an existing
 *  employee, unit/grade/etc. are the new value where the action sets one, else the current one. */
export const APPROVAL_CONDITION_FIELDS = [
  'action', 'requestType', 'hr.actionType', 'hr.effect', 'hr.orgUnitId', 'hr.category', 'hr.gradeId',
  'hr.appointmentTypeId', 'hr.siteId',
] as const

/** Approval request types a module registers (IApprovalEffect.RequestType). */
export const APPROVAL_REQUEST_TYPES = ['hr.action', 'hr.leave', 'supply.issue', 'supply.document'] as const

export interface StageCondition { field: string; operator: ConditionOperator | ''; value: string }

export function parseCondition(expression: string | null | undefined): StageCondition {
  if (!expression) return { field: '', operator: '', value: '' }
  try {
    const o = JSON.parse(expression) as { field?: unknown; operator?: unknown; value?: unknown }
    const op = CONDITION_OPERATORS.find((x) => x.toLowerCase() === String(o.operator ?? '').toLowerCase()) ?? ''
    return { field: String(o.field ?? ''), operator: op, value: o.value == null ? '' : String(o.value) }
  } catch {
    return { field: '', operator: '', value: '' }
  }
}

/** Numbers stay numbers so greaterThan/lessThan compare numerically on the server. */
export function serializeCondition(c: StageCondition): string | null {
  if (!c.field && !c.operator && !c.value) return null
  const value = c.operator === 'isEmpty' ? undefined
    : c.value.trim() !== '' && !Number.isNaN(Number(c.value)) ? Number(c.value) : c.value
  return JSON.stringify(value === undefined
    ? { field: c.field, operator: c.operator }
    : { field: c.field, operator: c.operator, value })
}

export interface CreateStageRequest {
  name: string
  order: number
  assigneeType: number
  assigneePositionId?: number | null
  assigneeOrgUnitId?: number | null
  assigneeUserId?: number | null
  responseHours: number
  escalateAfterHours?: number | null
  escalateToPositionId?: number | null
  allowedActions: number
  isFinal: boolean
  type?: number
  conditionExpression?: string | null
  parallelGroupId?: number | null
  requiresAllParallelComplete?: boolean
  assignmentType?: number
  assignmentExpression?: string | null
  rejectBehavior?: number
  returnResume?: number
  minimumApprovals?: number | null
  color?: string | null
  isHrAudit?: boolean
}

export interface CreateDefinitionRequest {
  name: string
  description?: string | null
  triggerModule: string
  documentTypeId?: number | null
  mailCategoryId?: number | null
  isActive?: boolean
  stages: CreateStageRequest[]
}

export const workflow = {
  // Definitions
  definitions: () => api.get<WorkflowDefinitionListItem[]>('/workflow/definitions').then((r) => r.data),
  definition: (id: number) => api.get<WorkflowDefinitionDto>(`/workflow/definitions/${id}`).then((r) => r.data),
  createDefinition: (body: CreateDefinitionRequest) =>
    api.post<WorkflowDefinitionDto>('/workflow/definitions', body).then((r) => r.data),
  updateDefinition: (id: number, body: CreateDefinitionRequest) =>
    api.put<WorkflowDefinitionDto>(`/workflow/definitions/${id}`, body).then((r) => r.data),
  setDefinitionActive: (id: number, isActive: boolean) =>
    api.put<WorkflowDefinitionDto>(`/workflow/definitions/${id}/active`, { isActive }).then((r) => r.data),
  deleteDefinition: (id: number) => api.delete(`/workflow/definitions/${id}`).then(() => undefined),

  // Runs
  instance: (id: number) => api.get(`/workflow/instances/${id}`).then((r) => r.data),
  resubmit: (instanceId: number, note?: string) =>
    api.post(`/workflow/instances/${instanceId}/resubmit`, { note: note ?? null }).then((r) => r.data),

  // Tasks
  myTasks: () => api.get<WorklistItem[]>('/workflow/my-tasks').then((r) => r.data),
  act: (taskId: number, action: number, note?: string | null, forwardToPositionId?: number | null) =>
    api.post(`/workflow/tasks/${taskId}/actions`,
      { action, note: note ?? null, forwardToPositionId: forwardToPositionId ?? null }).then((r) => r.data),

  /** The run a piece of correspondence belongs to. Resolves null for ordinary mail (204). */
  forMail: (internalMailId: number) =>
    api.get<WorkflowMailContext | ''>(`/workflow/for-mail/${internalMailId}`)
      .then((r) => (r.status === 204 || !r.data ? null : (r.data as WorkflowMailContext))),
}
