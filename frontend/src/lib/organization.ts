import { api } from './api'

// Org-unit kinds mirror the backend OrgUnitType enum.
export const ORG_UNIT_TYPES = [
  { v: 0, ar: 'مؤسسة' },
  { v: 1, ar: 'إدارة / مديرية' },
  { v: 2, ar: 'قسم' },
  { v: 3, ar: 'وحدة' },
  { v: 4, ar: 'لجنة' },
  { v: 5, ar: 'فريق عمل' },
  // The levels of the authority's approved structure (appended; the numbers are stored).
  { v: 6, ar: 'رئاسة' },
  { v: 7, ar: 'مكتب' },
  { v: 8, ar: 'مستشار / مساعد' },
  { v: 9, ar: 'وكيل مساعد' },
  { v: 10, ar: 'إدارة عامة' },
  { v: 11, ar: 'دائرة' },
  { v: 12, ar: 'شعبة' },
] as const

export const ORG_UNIT_TYPE_LABEL: Record<string, string> = {
  Institution: 'مؤسسة', Directorate: 'إدارة / مديرية', Department: 'قسم',
  Unit: 'وحدة', Committee: 'لجنة', Team: 'فريق عمل',
  Presidency: 'رئاسة', Office: 'مكتب', Advisor: 'مستشار / مساعد', AssistantUndersecretary: 'وكيل مساعد',
  GeneralDirectorate: 'إدارة عامة', Division: 'دائرة', Branch: 'شعبة',
}

/** One unit of a structure file (docs: the authority's structure, kept out of the repository). */
export interface OrgImportNode {
  name: string
  level: string
  hasDeputyDirector?: boolean
  children?: OrgImportNode[]
}

export interface OrgImportResult {
  dryRun: boolean
  unitsCreated: number
  unitsExisting: number
  seatsCreated: number
  warnings: string[]
}

/** One unit as the tree table and chart draw it (flat; nested on the client). */
export interface OrgTreeNodeDto {
  id: number
  parentId: number | null
  name: string
  nameEn: string | null
  code: string | null
  type: string
  sortOrder: number
  isActive: boolean
  managerPositionId: number | null
  managerSeatTitle: string | null
  managerName: string | null
  seats: number
  vacantSeats: number
  employees: number
  siteId: number | null
  siteName: string | null
}

export interface InstitutionDto {
  id: number
  name: string
  nameEn: string | null
  code: string | null
  isActive: boolean
}

export interface OrgUnitDto {
  id: number
  institutionId: number
  parentId: number | null
  name: string
  nameEn: string | null
  code: string | null
  type: string
  sortOrder: number
  isActive: boolean
  /** The seat that manages the unit; the direct manager of its employees is resolved from it. */
  managerPositionId?: number | null
  /** The crossing / headquarters the unit sits at. */
  siteId?: number | null
}

export interface PositionDto {
  id: number
  title: string
  code: string | null
  orgUnitId: number
  orgUnitName: string
  rank: number
  currentOccupantUserId: number | null
  currentOccupantName: string | null
  isActive: boolean
}

export interface UserLookupDto {
  id: number
  fullName: string
  email: string
}

export interface OrgUnitInput {
  institutionId: number
  parentId: number | null
  name: string
  nameEn: string | null
  code: string | null
  type: number
  sortOrder: number
  managerPositionId?: number | null
  siteId?: number | null
}

export interface PositionInput {
  title: string
  code: string | null
  orgUnitId: number
  rank: number
}

export const organization = {
  institutions: () => api.get<InstitutionDto[]>('/organization/institutions').then((r) => r.data),
  createInstitution: (b: { name: string; nameEn?: string | null; code?: string | null }) =>
    api.post<InstitutionDto>('/organization/institutions', b).then((r) => r.data),

  orgUnits: (institutionId?: number) =>
    api.get<OrgUnitDto[]>('/organization/org-units', { params: { institutionId } }).then((r) => r.data),
  createOrgUnit: (b: OrgUnitInput) =>
    api.post<OrgUnitDto>('/organization/org-units', b).then((r) => r.data),
  updateOrgUnit: (id: number, b: Omit<OrgUnitInput, 'institutionId'> & { isActive: boolean }) =>
    api.put<OrgUnitDto>(`/organization/org-units/${id}`, b).then((r) => r.data),
  deleteOrgUnit: (id: number) => api.delete(`/organization/org-units/${id}`),

  /** Builds the structure from a file. dryRun reports what would change without writing. */
  importStructure: (root: OrgImportNode, dryRun: boolean) =>
    api.post<OrgImportResult>('/organization/import', { root }, { params: { dryRun } }).then((r) => r.data),
  /** The whole structure with head seats, occupants and counts (Organization.View). */
  tree: (institutionId?: number) =>
    api.get<OrgTreeNodeDto[]>('/organization/tree', { params: { institutionId } }).then((r) => r.data),
  /** The structure as an import file (Organization.Edit; audited). */
  exportStructure: (institutionId?: number) =>
    api.get<{ root: OrgImportNode }>('/organization/export', { params: { institutionId } }).then((r) => r.data),
  positions: (orgUnitId?: number) =>
    api.get<PositionDto[]>('/organization/positions', { params: { orgUnitId } }).then((r) => r.data),
  createPosition: (b: PositionInput) =>
    api.post<PositionDto>('/organization/positions', b).then((r) => r.data),
  updatePosition: (id: number, b: PositionInput & { isActive: boolean }) =>
    api.put<PositionDto>(`/organization/positions/${id}`, b).then((r) => r.data),
  deletePosition: (id: number) => api.delete(`/organization/positions/${id}`),
  assignOccupant: (id: number, userId: number) =>
    api.post<PositionDto>(`/organization/positions/${id}/occupant`, { userId }).then((r) => r.data),

  users: () => api.get<UserLookupDto[]>('/organization/users').then((r) => r.data),
}
