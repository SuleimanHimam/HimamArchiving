import { api } from './api'
import type { Paged } from './hr'

/* The shared cash desk client (الصندوق المشترك). Enum values travel as names. */

const d = <T,>(p: Promise<{ data: T }>) => p.then((r) => r.data)

export const STREAMS = ['Parking', 'Taxi'] as const
export type RevenueStream = (typeof STREAMS)[number]
/** What a shift can be opened for. Parking joins it with its collecting screen; until then its till could take nothing. */
export const OPEN_STREAMS: readonly RevenueStream[] = ['Taxi']
export const FEE_KINDS = [
  'ParkingDay', 'ParkingViolationDay', 'TaxiSevenSeat', 'TaxiFourSeatOutside', 'TaxiFourSeatInside', 'Bus', 'PassengerReception',
] as const
export type FeeKind = (typeof FEE_KINDS)[number]
export type PaymentMethod = 'Cash' | 'Card'
export type ShiftStatus = 'Open' | 'Closed' | 'Counted' | 'Reconciled'
export type DepositStatus = 'AwaitingSlip' | 'AwaitingMatch' | 'Matched' | 'Cancelled'

export interface TariffDto {
  id: number; kind: FeeKind; stream: RevenueStream; amount: number; fromDate: string; decisionNumber: string | null; decisionDate: string | null
  note: string | null; inForce: boolean
  /** A receipt was issued on it: frozen. */
  isUsed: boolean; rowVersion: string
}
export interface SaveTariff {
  kind: FeeKind; amount: number; fromDate: string; decisionNumber: string | null; decisionDate: string | null; note: string | null; rowVersion?: string | null
}

/** The cashier's own shift: the server sends no total, expected amount or difference with it, so none can be shown. */
export interface MyShiftDto {
  id: number; number: string; stream: RevenueStream; siteName: string; status: ShiftStatus; openedAt: string; closedAt: string | null
  countedAt: string | null; countedCash: number | null; returnReason: string | null
}
export interface MyReceiptDto { id: number; number: string; kind: FeeKind; reference: string; method: PaymentMethod; issuedAt: string; isVoided: boolean }
export interface MyCashDeskDto { isEmployee: boolean; siteId: number | null; shifts: MyShiftDto[] }

export interface ShiftListItemDto {
  id: number; number: string; stream: RevenueStream; siteName: string; cashierName: string; status: ShiftStatus; openedAt: string; closedAt: string | null
  countedCash: number | null; expectedCash: number | null; expectedCard: number | null; difference: number | null; depositNumber: string | null
  isMine: boolean
}
export interface ReceiptDto {
  id: number; number: string; shiftId: number; shiftNumber: string; siteName: string; cashierName: string; kind: FeeKind; reference: string
  quantity: number; unitAmount: number; amount: number; method: PaymentMethod; cardReference: string | null; issuedAt: string; isVoided: boolean
  reversesReceiptId: number | null; voidReason: string | null; canVoid: boolean
}
export interface ShiftReviewDto {
  shift: ShiftListItemDto; differenceReason: string | null; returnReason: string | null; reconciledByName: string | null; reconciledAt: string | null
  counts: { amount: number; note: string | null; at: string }[]
  totals: { kind: FeeKind; method: PaymentMethod; count: number; amount: number }[]
  receipts: ReceiptDto[]
}

export interface DepositShiftDto { id: number; number: string; cashierName: string; openedAt: string; countedCash: number }
export interface BankDepositDto {
  id: number; number: string; stream: RevenueStream; siteId: number; siteName: string; depositDate: string; amount: number; status: DepositStatus
  note: string | null; slipNumber: string | null; slipAmount: number | null; hasSlip: boolean; difference: number | null; differenceReason: string | null
  recordedByName: string | null; matchedByName: string | null; matchedAt: string | null; cancelReason: string | null; shifts: DepositShiftDto[]
  canMatch: boolean; canEdit: boolean
}

export interface ShiftQuery { stream?: string; siteId?: number; status?: string; onlyDifferences?: boolean; page: number; pageSize: number }

export const finance = {
  tariffs: () => d(api.get<TariffDto[]>('/finance/tariffs')),
  saveTariff: (id: number | null, b: SaveTariff) => d(id ? api.put<TariffDto>(`/finance/tariffs/${id}`, b) : api.post<TariffDto>('/finance/tariffs', b)),
  deleteTariff: (id: number) => d(api.delete<void>(`/finance/tariffs/${id}`)),

  myDesk: () => d(api.get<MyCashDeskDto>('/finance/my-shifts')),
  myReceipts: (id: number) => d(api.get<MyReceiptDto[]>(`/finance/my-shifts/${id}/receipts`)),
  openShift: (stream: string, siteId: number) => d(api.post<MyShiftDto>('/finance/my-shifts', { stream, siteId })),
  closeShift: (id: number) => d(api.post<MyShiftDto>(`/finance/my-shifts/${id}/close`)),
  countShift: (id: number, amount: number, note: string | null) => d(api.post<MyShiftDto>(`/finance/my-shifts/${id}/count`, { amount, note })),

  shifts: (params: ShiftQuery) => d(api.get<Paged<ShiftListItemDto>>('/finance/shifts', { params })),
  review: (id: number) => d(api.get<ShiftReviewDto>(`/finance/shifts/${id}`)),
  approveShift: (id: number, differenceReason: string | null) => d(api.post<ShiftReviewDto>(`/finance/shifts/${id}/approve`, { differenceReason })),
  returnShift: (id: number, reason: string) => d(api.post<ShiftReviewDto>(`/finance/shifts/${id}/return`, { reason })),

  receipts: (params: { search?: string; kind?: string; page: number; pageSize: number }) => d(api.get<Paged<ReceiptDto>>('/finance/receipts', { params })),
  voidReceipt: (id: number, reason: string) => d(api.post<ReceiptDto>(`/finance/receipts/${id}/void`, { reason })),

  deposits: (params: { stream?: string; status?: string; page: number; pageSize: number }) => d(api.get<Paged<BankDepositDto>>('/finance/deposits', { params })),
  pendingShifts: (stream: string, siteId: number) => d(api.get<DepositShiftDto[]>('/finance/deposits/pending-shifts', { params: { stream, siteId } })),
  createDeposit: (b: { stream: string; siteId: number; depositDate: string; shiftIds: number[]; note: string | null }) => d(api.post<BankDepositDto>('/finance/deposits', b)),
  attachSlip: (id: number, file: File, slipNumber: string, slipAmount: string) => {
    const form = new FormData()
    form.append('file', file)
    form.append('slipNumber', slipNumber)
    form.append('slipAmount', slipAmount)
    return d(api.post<BankDepositDto>(`/finance/deposits/${id}/slip`, form))
  },
  slip: (id: number) => d(api.get<Blob>(`/finance/deposits/${id}/slip`, { responseType: 'blob' })),
  matchDeposit: (id: number, reason: string | null) => d(api.post<BankDepositDto>(`/finance/deposits/${id}/match`, { reason })),
  cancelDeposit: (id: number, reason: string) => d(api.post<BankDepositDto>(`/finance/deposits/${id}/cancel`, { reason })),
}
