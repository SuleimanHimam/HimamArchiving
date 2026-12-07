import { api } from './api'
import type { ApprovalProgress } from './hr'

/** One open approval task (صندوق الموافقات). Decisions post to the workflow task endpoint by taskId. */
export interface ApprovalInboxItem {
  taskId: number
  requestId: number
  number: string
  requestType: string
  sourceModule: string
  sourceId: number
  title: string
  requesterName: string | null
  submittedAt: string
  stageName: string
  dueAt: string
  isOverdue: boolean
  allowedActions: string
  /** The caller submitted it: shown read-only, decided by the other members. */
  isOwnRequest: boolean
}

/** What a request asks for. Keys are worded by the client (approvals.fields / approvals.columns); values are ready to show. */
export interface ApprovalDetails {
  fields: { key: string; value: string }[]
  columns: string[]
  lines: string[][]
  progress: ApprovalProgress | null
}

export const approvalsApi = {
  details: (requestId: number) => api.get<ApprovalDetails>(`/core/approvals/${requestId}/details`).then((r) => r.data),
  inbox: () => api.get<ApprovalInboxItem[]>('/core/approvals/inbox').then((r) => r.data),
}
