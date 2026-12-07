import { api } from './api'
import type { Paged } from './hr'

/* E-mail notifications (api/email): what is sent, each person's address, and the delivery log. */

/** Test: logged per person, nothing leaves the server. */
export type EmailMode = 'Off' | 'Test' | 'Smtp'
export const EMAIL_STATES = ['Pending', 'Sent', 'Test', 'Skipped', 'Failed'] as const
export type EmailState = (typeof EMAIL_STATES)[number]
export type EmailTopic = 'approvals' | 'requests' | 'hr' | 'services'

export interface EmailStatus {
  mode: EmailMode; ready: boolean; host: string | null; port: number; from: string | null
  /** False until App:PublicBaseUrl is set on the server: messages then carry no link. */
  hasLinks: boolean
  topics: { key: EmailTopic; enabled: boolean }[]
}

export interface EmailLogItem {
  id: number; createdAt: string; recipientName: string | null; address: string | null; subject: string
  state: EmailState; error: string | null; sentAt: string | null; attempts: number
}

export interface UserEmail { userId: number; fullName: string; loginEmail: string; notificationEmail: string | null; muted: boolean }

export interface MyEmails { mode: EmailMode; address: string | null; muted: boolean; recent: EmailLogItem[] }

const d = <T,>(p: Promise<{ data: T }>) => p.then((r) => r.data)

export const emailApi = {
  status: () => d(api.get<EmailStatus>('/email/status')),
  saveTopics: (enabled: EmailTopic[]) => d(api.put<EmailStatus>('/email/topics', { enabled })),
  test: () => d(api.post<{ to: string }>('/email/test')),
  log: (q: { state?: string; search?: string; page: number; pageSize: number }) => d(api.get<Paged<EmailLogItem>>('/email/log', { params: q })),
  retry: (id: number) => api.post(`/email/log/${id}/retry`),
  users: (q: { search?: string; page: number; pageSize: number }) => d(api.get<Paged<UserEmail>>('/email/users', { params: q })),
  saveUser: (userId: number, b: { email: string | null; muted: boolean }) => d(api.put<UserEmail>(`/email/users/${userId}`, b)),
  mine: () => d(api.get<MyEmails>('/email/mine')),
}

/** Why a message was skipped, as the server codes it. Anything else is a server error text. */
const SKIP_REASONS = ['topic-muted', 'user-muted', 'no-address']
export const isSkipReason = (error: string | null): error is string => error != null && SKIP_REASONS.includes(error)
