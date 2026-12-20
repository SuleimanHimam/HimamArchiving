import { api } from './api'
import type { PaymentMethod } from './finance'
import type { Paged } from './hr'

/* The taxi system client (التكاسي والعمومي). Enum values travel as names. */

const d = <T,>(p: Promise<{ data: T }>) => p.then((r) => r.data)

/** The four departure tickets of the Authority's fee statement; their names are the cash desk's (`fin.fee`). */
export const PERMIT_KINDS = ['TaxiSevenSeat', 'TaxiFourSeatOutside', 'TaxiFourSeatInside', 'Bus'] as const
export type PermitKind = (typeof PERMIT_KINDS)[number]
export const MOVEMENTS = ['Internal', 'Remaining', 'Private', 'FullLoad'] as const
export type Movement = (typeof MOVEMENTS)[number]
export type PermitStatus = 'Issued' | 'Departed' | 'Cancelled'

/** Passengers a vehicle is named for; more is warned of, not refused. A bus has no figure. */
export const SEATS: Record<PermitKind, number | null> = { TaxiSevenSeat: 7, TaxiFourSeatOutside: 4, TaxiFourSeatInside: 4, Bus: null }
export const MAX_TAXI_PASSENGERS = 10
export const MAX_PASSENGERS = 99

export interface PermitDeskDto {
  /** The reader's open taxi shift; null = nothing can be issued yet. */
  shiftNumber: string | null; siteName: string | null; prices: { kind: PermitKind; amount: number | null }[]
}
export interface KnownVehicleDto { driverName: string; driverPermitNumber: string; kind: PermitKind; waitingNumber: string | null }
export interface IssuePermit {
  requestKey: string; driverPermitNumber: string; driverName: string; plateNumber: string; mobile: string | null; kind: PermitKind
  passengerCount: number; movement: Movement; method: PaymentMethod; cardReference: string | null
}
/** As whoever issued it sees it: without its amount. */
export interface MyPermitDto {
  id: number; number: string; driverName: string; plateNumber: string; kind: PermitKind; passengerCount: number; status: PermitStatus; issuedAt: string
}

export interface GatePermitDto {
  id: number; number: string; driverName: string; driverPermitNumber: string; plateNumber: string; kind: PermitKind; passengerCount: number
  movement: Movement; status: PermitStatus; issuedAt: string; departedAt: string | null; gatePassengerCount: number | null; isLate: boolean
  /** Why this reader cannot let it out. */
  refusal: string | null
}

export interface PermitDto {
  id: number; number: string; siteName: string; driverName: string; driverPermitNumber: string; plateNumber: string; mobileMasked: string | null
  kind: PermitKind; passengerCount: number; movement: Movement; amount: number; method: PaymentMethod; status: PermitStatus; issuedByName: string
  issuedAt: string; gateEmployeeName: string | null; departedAt: string | null; gatePassengerCount: number | null; cancelledByName: string | null
  cancelledAt: string | null; cancelReason: string | null; isLate: boolean; canCancel: boolean
}
export interface PermitListDto { page: Paged<PermitDto>; counts: { issued: number; late: number; departed: number; cancelled: number } }
export interface PermitQuery { folder?: string; search?: string; kind?: string; siteId?: number; page: number; pageSize: number }

export interface ReportPeriod { from: string; to: string; siteId?: number }
export interface PermitTotal { key: string; count: number; amount: number }
export interface PermitSummaryDto {
  count: number; amount: number; byStatus: PermitTotal[]; byKind: PermitTotal[]; byMovement: PermitTotal[]; byDay: PermitTotal[]
  /** The reader issued permits in this period; they are not in the figures. */
  ownLeftOut: boolean
}
export interface GateIssueDto { issue: 'Passengers' | 'NotLeft' | 'Cancelled'; permit: PermitDto }
export type TaxiReport = 'tickets' | 'summary' | 'gate'

/** One per form, so a permit sent twice over a bad connection is charged once. Not randomUUID: browsers hide it where the
 *  page is not served over https. */
export function requestKey(): string {
  const hex = Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, '0')).join('')
  return hex.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5')
}

export const taxi = {
  desk: () => d(api.get<PermitDeskDto>('/taxi/desk')),
  vehicle: (plate: string) => d(api.get<KnownVehicleDto | null>('/taxi/desk/vehicle', { params: { plate } })),
  myPermits: () => d(api.get<MyPermitDto[]>('/taxi/desk/permits')),
  issue: (b: IssuePermit) => d(api.post<MyPermitDto>('/taxi/desk/permits', b)),
  ticket: (id: number) => d(api.post<Blob>(`/taxi/desk/permits/${id}/ticket`, null, { responseType: 'blob' })),

  gate: (search: string) => d(api.get<GatePermitDto[]>('/taxi/gate', { params: { search: search || undefined } })),
  confirm: (id: number, passengerCount: number) => d(api.post<GatePermitDto>(`/taxi/gate/${id}/confirm`, { passengerCount })),

  permits: (params: PermitQuery) => d(api.get<PermitListDto>('/taxi/permits', { params })),
  cancel: (id: number, reason: string) => d(api.post<PermitDto>(`/taxi/permits/${id}/cancel`, { reason })),
  revealMobile: (id: number) => d(api.post<{ value: string }>(`/taxi/permits/${id}/reveal-mobile`)).then((r) => r.value),

  tickets: (p: ReportPeriod, page: number) => d(api.get<Paged<PermitDto>>('/taxi/reports/tickets', { params: { ...p, page, pageSize: 50 } })),
  summary: (p: ReportPeriod) => d(api.get<PermitSummaryDto>('/taxi/reports/summary', { params: p })),
  gateIssues: (p: ReportPeriod) => d(api.get<GateIssueDto[]>('/taxi/reports/gate', { params: p })),
  reportFile: (report: TaxiReport, format: 'pdf' | 'xlsx', p: ReportPeriod) =>
    d(api.get<Blob>(`/taxi/reports/${report}/file`, { params: { ...p, format }, responseType: 'blob' })),
}
