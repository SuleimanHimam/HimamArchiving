import { AxiosError } from 'axios'
import { api } from './api'

// Mirrors the HR / core contracts in Archiving.Application (Features/Core, Features/Hr).
// rowVersion is base64: required on every update, ignored on create.

export interface Paged<T> { items: T[]; page: number; pageSize: number; totalCount: number; totalPages: number }

export const EMPLOYEE_CATEGORIES = ['Civil', 'Contract', 'DailyWage', 'Military'] as const
export type EmployeeCategory = (typeof EMPLOYEE_CATEGORIES)[number]
export type Gender = 'Male' | 'Female'
export type EmployeeStatus = 'Active' | 'Suspended' | 'Terminated'

export interface EmployeeDto {
  id: number; employeeNumber: string; fullName: string; fullNameEn: string | null
  category: EmployeeCategory; status: EmployeeStatus
  orgUnitId: number; orgUnitName: string | null; positionId: number | null; jobTitle: string
  siteId: number | null; siteName: string | null; hireDate: string | null; userId: number | null; rowVersion: string
  /** Where they are seconded today, and until when. */
  secondedSiteName: string | null; secondedUntil: string | null
  /** Name of the linked login account. */
  userName?: string | null
}

export interface SaveEmployee {
  employeeNumber: string; fullName: string; fullNameEn: string | null; category: EmployeeCategory
  orgUnitId: number; positionId: number | null; jobTitle: string; siteId: number | null
  hireDate: string | null; userId: number | null; rowVersion?: string | null
}

export interface SiteDto {
  id: number; name: string; nameEn: string | null; code: string; isActive: boolean; rowVersion: string
  /** Where the site is, for punching in from a device; unset = no location punch there. */
  latitude: number | null; longitude: number | null
  /** How near a punch must be; null = the general setting. */
  punchRadiusMeters: number | null
}

export const LOOKUP_CATEGORIES = [
  'marital_status', 'appointment_type', 'grade', 'qualification_type', 'relationship', 'clearance_party',
] as const
export type LookupCategory = (typeof LOOKUP_CATEGORIES)[number]

export interface LookupDto {
  id: number; category: LookupCategory; code: string; name: string; nameEn: string | null
  sortOrder: number; isActive: boolean; rowVersion: string
}
export type SaveLookup = Omit<LookupDto, 'id' | 'rowVersion'> & { rowVersion?: string | null }

export const ACTION_EFFECTS = [
  'Hire', 'Confirm', 'Promote', 'Transfer', 'Second', 'Act', 'Allowance', 'Penalty', 'Suspend', 'EndService',
] as const
export type ActionEffect = (typeof ACTION_EFFECTS)[number]

export interface ActionTypeDto {
  id: number; code: string; name: string; effect: ActionEffect; workflowDefinitionId: number | null
  workflowDefinitionName: string | null; isActive: boolean; rowVersion: string
}
export interface SaveActionType {
  code: string; name: string; effect: ActionEffect; workflowDefinitionId: number | null; isActive: boolean
  rowVersion?: string | null
}

export interface ProfileDto {
  birthDate: string | null; maritalStatusId: number | null; address: string | null
  appointmentTypeId: number | null; gradeId: number | null
  nationalIdMasked: string | null; mobileMasked: string | null; rowVersion: string | null
  gender: Gender | null
}
/** nationalId / mobile: null keeps the stored value, '' clears it. */
export interface SaveProfile {
  birthDate: string | null; maritalStatusId: number | null; address: string | null
  appointmentTypeId: number | null; gradeId: number | null
  nationalId: string | null; mobile: string | null; rowVersion: string | null
  gender: Gender | null
}

/** row = the line in the sheet. An error leaves the row out, a warning does not. */
export interface EmployeeImportIssue { row: number; employeeNumber: string | null; isError: boolean; message: string }
export interface EmployeeImportResult {
  dryRun: boolean; rows: number; added: number; completed: number; unchanged: number; failed: number
  issues: EmployeeImportIssue[]; notStored: string[]
  /** Accounts made, or that the check would make. */
  accounts: number
  /** The one-time passwords as printable slips (PDF, base64). Only in the answer of the upload that made them. */
  credentialsPdf: string | null
}

export interface FamilyMemberDto { id: number; fullName: string; relationshipId: number; birthDate: string | null; notes: string | null; rowVersion: string }
export type SaveFamilyMember = Omit<FamilyMemberDto, 'id' | 'rowVersion'> & { rowVersion?: string | null }

export interface QualificationDto { id: number; qualificationTypeId: number; title: string; institution: string | null; year: number | null; rowVersion: string }
export type SaveQualification = Omit<QualificationDto, 'id' | 'rowVersion'> & { rowVersion?: string | null }

export interface BankAccountDto { id: number; bankName: string; accountMasked: string; isPrimary: boolean; rowVersion: string }
/** account: required on create; null keeps the stored value on update. */
export interface SaveBankAccount { bankName: string; account: string | null; isPrimary: boolean; rowVersion?: string | null }

export type SensitiveField = 'nationalId' | 'mobile' | 'bankAccount'

export interface ActionPayload {
  employeeNumber?: string | null; fullName?: string | null; fullNameEn?: string | null; category?: EmployeeCategory | null
  orgUnitId?: number | null; positionId?: number | null; jobTitle?: string | null; siteId?: number | null
  gradeId?: number | null; appointmentTypeId?: number | null; toDate?: string | null; notes?: string | null
}

export type ActionStatus = 'Draft' | 'Submitted' | 'Executed' | 'Rejected' | 'Returned' | 'Cancelled' | 'Approved'

/** Where an approval request stands (core approvals engine): who holds it, and each level's decision. */
export interface ApprovalProgress {
  status: string
  waitingStage: string | null
  waitingWith: string | null
  /** Who the one it is waiting with stands in for, being on leave. */
  waitingInPlaceOf: string | null
  waitingSince: string | null
  /** Nobody can decide it as the structure stands; the administrators have been told. */
  noApprover?: boolean
  /** That is because the approver sent it or took part in it, with nobody above them. */
  onlyBarredLeft?: boolean
  steps: { stageName: string; actorName: string | null; action: 'Approved' | 'Rejected' | 'ChangesRequested' | 'Returned' | string; at: string; note: string | null; inPlaceOf: string | null }[]
}

export interface PersonnelActionDto {
  id: number; number: string | null; actionTypeId: number; actionTypeName: string; effect: ActionEffect
  employeeId: number | null; employeeName: string | null; status: ActionStatus; effectiveDate: string
  reason: string; payload: ActionPayload; details: { field: string; before: string | null; after: string | null }[]
  approvalRequestId: number | null; executedAt: string | null; decisionNote: string | null
  createdAt: string; rowVersion: string
  /** Approved and due, but could not take effect: why. */
  executionError: string | null
}
export interface SavePersonnelAction {
  actionTypeId: number; employeeId: number | null; effectiveDate: string; reason: string
  payload: ActionPayload; rowVersion?: string | null
}

export interface EmployeeFileDto {
  employee: EmployeeDto; profile: ProfileDto; family: FamilyMemberDto[]
  qualifications: QualificationDto[]; bankAccounts: BankAccountDto[]; actions: PersonnelActionDto[]
}

/** A standing element of one's own pay today; percent is set for one counted on the basic. */
export interface MyPayLineDto { name: string; kind: 'Earning' | 'Deduction'; amount: number; percent: number | null }
/** The signed-in employee's own file, everything named (self-service «بياناتي»). */
export interface MyFileDto {
  file: EmployeeFileDto; seatTitle: string | null; actingSeats: string[]; directManagerName: string | null
  lookupNames: Record<string, string>; pay: MyPayLineDto[]; payGross: number | null; payDeductions: number | null
}

export interface ClearanceItemDto { id: number; partyId: number; partyName: string; isCleared: boolean; clearedAt: string | null; note: string | null }
export interface ClearanceDto {
  id: number; number: string; employeeId: number; employeeName: string | null
  status: 'Open' | 'Issued'; issuedAt: string | null; items: ClearanceItemDto[]
}

export interface ApprovalRequestDto {
  id: number; number: string; requestType: string; sourceModule: string; sourceId: number; title: string
  status: string; workflowInstanceId: number | null; createdAt: string; decidedAt: string | null; decisionNote: string | null
}

const d = <T,>(p: Promise<{ data: T }>) => p.then((r) => r.data)

export const hrApi = {
  // core register
  employees: (q: { search?: string; orgUnitId?: number; status?: string; category?: string; page?: number; pageSize?: number; withoutSite?: boolean }) =>
    d(api.get<Paged<EmployeeDto>>('/core/employees', { params: q })),
  createEmployee: (b: SaveEmployee) => d(api.post<EmployeeDto>('/core/employees', b)),
  employeeTemplate: () => api.get('/hr/employees/import/template', { responseType: 'blob' }).then((r) => r.data as Blob),
  /** With dryRun the file is checked and nothing is written. Thousands of rows take minutes, so there is no time limit. */
  importEmployees: (file: File, o: { annualLeaveTypeId: string; casualLeaveTypeId: string; dryRun: boolean; createAccounts: boolean }) => {
    const form = new FormData()
    form.append('file', file)
    return api.post<EmployeeImportResult>('/hr/employees/import', form, {
      timeout: 0,
      params: { dryRun: o.dryRun, annualLeaveTypeId: o.annualLeaveTypeId || undefined, casualLeaveTypeId: o.casualLeaveTypeId || undefined,
        createAccounts: o.createAccounts || undefined },
    }).then((r) => r.data)
  },
  /** Fills in the work site of somebody registered without one (Employees.Edit); changing it is a transfer. */
  setSite: (id: number, siteId: number, rowVersion: string) => d(api.put<EmployeeDto>(`/core/employees/${id}/site`, { siteId, rowVersion })),
  /** HR correcting a category filed wrongly; the reason goes to the audit trail. */
  setCategory: (id: number, category: EmployeeCategory, reason: string, rowVersion: string) =>
    d(api.put<EmployeeDto>(`/core/employees/${id}/category`, { category, reason, rowVersion })),
  /** The same for several at once; those who already have a place of work keep it. */
  fillSites: (siteId: number, employeeIds: number[]) => d(api.put<{ filled: number; skipped: number }>('/core/employees/sites', { siteId, employeeIds })),
  /** Links (or with null unlinks) the login account the employee signs in with (Employees.Edit; audited). */
  linkAccount: (id: number, userId: number | null, rowVersion: string) =>
    d(api.put<EmployeeDto>(`/core/employees/${id}/account`, { userId, rowVersion })),
  /** Accounts already held by an employee; employeeName is null when that employee is outside the caller's scope. */
  linkedAccounts: () => d(api.get<{ userId: number; employeeId: number; employeeName: string | null }[]>('/core/employees/linked-accounts')),
  sites: () => d(api.get<SiteDto[]>('/core/sites')),

  // reference lists
  lookups: (category?: LookupCategory, activeOnly = false) =>
    d(api.get<LookupDto[]>('/core/lookups', { params: { category, activeOnly } })),
  createLookup: (b: SaveLookup) => d(api.post<LookupDto>('/core/lookups', b)),
  updateLookup: (id: number, b: SaveLookup) => d(api.put<LookupDto>(`/core/lookups/${id}`, b)),
  deleteLookup: (id: number) => api.delete(`/core/lookups/${id}`),

  // action types
  actionTypes: (activeOnly = false) => d(api.get<ActionTypeDto[]>('/hr/settings/action-types', { params: { activeOnly } })),
  createActionType: (b: SaveActionType) => d(api.post<ActionTypeDto>('/hr/settings/action-types', b)),
  updateActionType: (id: number, b: SaveActionType) => d(api.put<ActionTypeDto>(`/hr/settings/action-types/${id}`, b)),

  // personnel file
  file: (employeeId: number) => d(api.get<EmployeeFileDto>(`/hr/employees/${employeeId}/file`)),
  myFile: () => d(api.get<MyFileDto>('/hr/me/file')),
  /** The caller's own mobile and address. mobile: null keeps it, '' clears it. */
  saveMyContact: (b: { mobile: string | null; address: string | null; rowVersion: string | null }) =>
    d(api.put<ProfileDto>('/hr/me/contact', b)),
  saveProfile: (employeeId: number, b: SaveProfile) => d(api.put<ProfileDto>(`/hr/employees/${employeeId}/profile`, b)),
  reveal: (employeeId: number, field: SensitiveField, recordId?: number) =>
    d(api.post<{ value: string }>(`/hr/employees/${employeeId}/reveal`, { field, recordId })).then((r) => r.value),
  addFamily: (e: number, b: SaveFamilyMember) => d(api.post<FamilyMemberDto>(`/hr/employees/${e}/family`, b)),
  updateFamily: (e: number, id: number, b: SaveFamilyMember) => d(api.put<FamilyMemberDto>(`/hr/employees/${e}/family/${id}`, b)),
  deleteFamily: (e: number, id: number) => api.delete(`/hr/employees/${e}/family/${id}`),
  addQualification: (e: number, b: SaveQualification) => d(api.post<QualificationDto>(`/hr/employees/${e}/qualifications`, b)),
  updateQualification: (e: number, id: number, b: SaveQualification) =>
    d(api.put<QualificationDto>(`/hr/employees/${e}/qualifications/${id}`, b)),
  deleteQualification: (e: number, id: number) => api.delete(`/hr/employees/${e}/qualifications/${id}`),
  addBank: (e: number, b: SaveBankAccount) => d(api.post<BankAccountDto>(`/hr/employees/${e}/bank-accounts`, b)),
  updateBank: (e: number, id: number, b: SaveBankAccount) => d(api.put<BankAccountDto>(`/hr/employees/${e}/bank-accounts/${id}`, b)),
  deleteBank: (e: number, id: number) => api.delete(`/hr/employees/${e}/bank-accounts/${id}`),

  // personnel actions
  actions: (q: { employeeId?: number; status?: string; page?: number; pageSize?: number }) =>
    d(api.get<Paged<PersonnelActionDto>>('/hr/actions', { params: q })),
  createAction: (b: SavePersonnelAction) => d(api.post<PersonnelActionDto>('/hr/actions', b)),
  updateAction: (id: number, b: SavePersonnelAction) => d(api.put<PersonnelActionDto>(`/hr/actions/${id}`, b)),
  submitAction: (id: number) => d(api.post<PersonnelActionDto>(`/hr/actions/${id}/submit`)),
  cancelAction: (id: number, reason: string) => d(api.post<PersonnelActionDto>(`/hr/actions/${id}/cancel`, { reason })),
  actionProgress: (id: number) => d(api.get<ApprovalProgress>(`/hr/actions/${id}/progress`)),

  // clearance
  clearances: (status?: string) => d(api.get<ClearanceDto[]>('/hr/clearances', { params: { status } })),
  clearItem: (id: number, itemId: number, note: string | null) =>
    d(api.post<ClearanceDto>(`/hr/clearances/${id}/items/${itemId}/clear`, { note })),
  printClearance: (id: number) => d(api.post<Blob>(`/hr/clearances/${id}/print`, null, { responseType: 'blob' })),

  myRequests: () => d(api.get<ApprovalRequestDto[]>('/core/approvals/mine')),
}

/** The server's own message when it sent one; the caller's fallback otherwise. Never a stack trace. */
export const apiError = (e: unknown, fallback: string) =>
  (e as AxiosError<{ error?: string }>).response?.data?.error ?? fallback
