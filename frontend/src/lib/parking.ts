import { api } from './api'
import type { Paged } from './hr'

/* The parking system client (المبيت). Enum values travel as names. */

const d = <T,>(p: Promise<{ data: T }>) => p.then((r) => r.data)

export const DOCUMENT_KINDS = ['NationalId', 'Passport'] as const
export type DocumentKind = (typeof DOCUMENT_KINDS)[number]
export type ParkingStatus = 'New' | 'Waiting' | 'Cancelled'
export const MAX_PHOTOS = 10

export interface NamedDto { id: number; name: string }
export interface LotDto extends NamedDto { capacity: number; present: number; isVip: boolean }
/** What a car's form picks from. `refusal`: why this reader cannot take a car in now. */
export interface IntakeDeskDto { siteName: string | null; refusal: string | null; lots: LotDto[]; vehicleTypes: NamedDto[]; staff: NamedDto[] }
export interface KnownDriverDto { driverName: string; mobileMasked: string; plateNumber: string; vehicleTypeId: number; color: string | null }

export interface CarDetails {
  documentKind: DocumentKind; documentNumber: string | null; driverName: string; mobile: string | null; plateNumber: string; vehicleTypeId: number
  color: string | null; lotId: number; parkedByEmployeeId: number; odometer: number | null; paperTicketNumber: string | null
  otherReceiverName: string | null; otherReceiverDocument: string | null; expectedReturnDate: string | null; note: string | null
}

export interface ParkingRequestDto {
  id: number; number: string; keyTag: string; siteName: string; status: ParkingStatus; documentKind: DocumentKind; documentMasked: string
  driverName: string; mobileMasked: string; plateNumber: string; vehicleTypeId: number; vehicleType: string; color: string | null; lotId: number; lotName: string
  parkedByEmployeeId: number; parkedByName: string; odometer: number | null; paperTicketNumber: string | null; otherReceiverName: string | null
  otherReceiverDocumentMasked: string | null; expectedReturnDate: string | null; note: string | null; receivedByName: string; receivedAt: string
  editableUntil: string; photoCount: number; cancelledByName: string | null; cancelledAt: string | null; cancelReason: string | null
  /** Other cars parked at the crossing under the same plate. */
  samePlateNumbers: string[]
  canCorrect: boolean; canCancel: boolean; rowVersion: string
}
export interface PhotoDto { id: number; addedByName: string; addedAt: string }
export interface RequestEventDto {
  kind: 'Received' | 'Edited' | 'PhotoAdded' | 'PhotoRemoved' | 'Cancelled' | 'Printed'; byName: string; at: string
  changes: { field: string; before: string | null; after: string | null }[]; reason: string | null
}
export interface ParkingDetailDto { request: ParkingRequestDto; photos: PhotoDto[]; events: RequestEventDto[] }
export interface ParkingListDto { page: Paged<ParkingRequestDto>; counts: { new: number; waiting: number; cancelled: number } }
export interface ParkingQuery { folder?: string; search?: string; lotId?: number; siteId?: number; page: number; pageSize: number }

export interface LotSettingDto { locationId: number; name: string; siteId: number; siteName: string; capacity: number | null; present: number; isVip: boolean }
export interface VehicleTypeDto { id: number; name: string; isActive: boolean }

export type BookingStatus = 'Waiting' | 'Received' | 'Cancelled'
/** What a traveller booked on the authority's website. */
export interface BookingDto {
  id: number; number: string; reference: string; siteName: string; status: BookingStatus; documentKind: DocumentKind; documentMasked: string; driverName: string
  mobileMasked: string; plateNumber: string; vehicleTypeId: number; vehicleType: string; lotId: number; lotName: string; otherReceiverName: string | null
  departureDate: string; returnDate: string; bookedAt: string; requestNumber: string | null; closedByName: string | null; closedAt: string | null
  cancelReason: string | null; canCancel: boolean
}
export interface BookingListDto { page: Paged<BookingDto>; counts: { waiting: number; received: number; cancelled: number } }

export type ParkingReport = 'requests' | 'summary' | 'movements' | 'present'
export interface ParkingReportQuery { from?: string; to?: string; siteId?: number; status?: string }
export interface ParkingTotal { key: string; count: number }
export interface ParkingSummaryDto { count: number; byStatus: ParkingTotal[]; byLot: ParkingTotal[]; byParkedBy: ParkingTotal[]; byVehicleType: ParkingTotal[]; byDay: ParkingTotal[] }
export interface ParkingMovementDto {
  id: number; at: string; requestNumber: string; siteName: string; plateNumber: string; driverName: string; kind: RequestEventDto['kind']; byName: string; reason: string | null
}

/** Whose door a request is opened through: whoever took the car in, or whoever follows up. Each has its own permission. */
export type Door = 'intake' | 'requests'

export const parking = {
  desk: () => d(api.get<IntakeDeskDto>('/parking/intake')),
  driver: (documentKind: DocumentKind, documentNumber: string) => d(api.post<KnownDriverDto | null>('/parking/intake/driver', { documentKind, documentNumber })),
  present: (plate: string) => d(api.get<{ number: string | null }>('/parking/intake/present', { params: { plate } })).then((r) => r.number),
  receive: (requestKey: string, car: CarDetails, bookingId?: number) => d(api.post<ParkingRequestDto>('/parking/intake', { requestKey, car, bookingId })),
  mine: () => d(api.get<ParkingRequestDto[]>('/parking/intake/mine')),

  /** A POST: the search may be a document number, which must not be in an address. */
  list: (q: ParkingQuery) => d(api.post<ParkingListDto>('/parking/requests/search', q)),
  options: (id: number) => d(api.get<IntakeDeskDto>(`/parking/requests/${id}/options`)),
  cancel: (id: number, reason: string) => d(api.post<ParkingRequestDto>(`/parking/requests/${id}/cancel`, { reason })),
  removePhoto: (id: number, photoId: number, reason: string) => d(api.post<void>(`/parking/requests/${id}/photos/${photoId}/remove`, { reason })),
  reveal: (id: number, field: 'document' | 'mobile' | 'receiver') => d(api.post<{ value: string }>(`/parking/requests/${id}/reveal/${field}`)).then((r) => r.value),

  get: (door: Door, id: number) => d(api.get<ParkingDetailDto>(`/parking/${door}/${id}`)),
  correct: (door: Door, id: number, b: { car: CarDetails; rowVersion: string; reason: string | null }) => d(api.put<ParkingRequestDto>(`/parking/${door}/${id}`, b)),
  photo: (door: Door, id: number, photoId: number) => d(api.get<Blob>(`/parking/${door}/${id}/photos/${photoId}`, { responseType: 'blob' })),
  addPhoto: (door: Door, id: number, photo: Blob) => {
    const form = new FormData()
    form.append('file', photo, 'car.jpg')
    return d(api.post<PhotoDto>(`/parking/${door}/${id}/photos`, form))
  },
  slip: (door: Door, id: number) => d(api.post<Blob>(`/parking/${door}/${id}/slip`, null, { responseType: 'blob' })),

  bookings: (q: Omit<ParkingQuery, 'lotId'>) => d(api.post<BookingListDto>('/parking/bookings/search', q)),
  booking: (id: number) => d(api.get<BookingDto>(`/parking/bookings/${id}`)),
  cancelBooking: (id: number, reason: string) => d(api.post<BookingDto>(`/parking/bookings/${id}/cancel`, { reason })),

  reportCars: (report: 'requests' | 'present', q: ParkingReportQuery, page: number) => d(api.get<Paged<ParkingRequestDto>>(`/parking/reports/${report}`, { params: { ...q, page } })),
  reportSummary: (q: ParkingReportQuery) => d(api.get<ParkingSummaryDto>('/parking/reports/summary', { params: q })),
  reportMovements: (q: ParkingReportQuery, page: number) => d(api.get<Paged<ParkingMovementDto>>('/parking/reports/movements', { params: { ...q, page } })),
  reportFile: (report: ParkingReport, format: 'pdf' | 'xlsx', q: ParkingReportQuery) =>
    d(api.get<Blob>(`/parking/reports/${report}/file`, { params: { ...q, format }, responseType: 'blob' })),

  lots: () => d(api.get<LotSettingDto[]>('/parking/lots')),
  saveLot: (locationId: number, b: { capacity: number; isVip: boolean }) => d(api.put<void>(`/parking/lots/${locationId}`, b)),
  vehicleTypes: () => d(api.get<VehicleTypeDto[]>('/parking/vehicle-types')),
  saveVehicleType: (id: number | null, b: { name: string; isActive: boolean }) =>
    d(id ? api.put<VehicleTypeDto>(`/parking/vehicle-types/${id}`, b) : api.post<VehicleTypeDto>('/parking/vehicle-types', b)),
}

/** The number a document kind takes, or null: the same rule as the server's, which has the last word. */
export function documentNumber(kind: DocumentKind, typed: string): string | null {
  const text = typed.replace(/[٠-٩]/g, (c) => String(c.charCodeAt(0) - 0x660)).replace(/[\s-]/g, '').toUpperCase()
  if (kind === 'NationalId') return /^\d{8,9}$/.test(text) ? text : null
  return /^[A-Z0-9]{5,20}$/.test(text) && /\d/.test(text) ? text : null
}

const LONGEST_SIDE = 1600

/** A camera's picture made small enough for the crossing's connection. Null when the file is not a picture the browser reads. */
export async function smallPhoto(file: Blob): Promise<Blob | null> {
  try {
    const picture = await createImageBitmap(file, { imageOrientation: 'from-image' })
    const scale = Math.min(1, LONGEST_SIDE / Math.max(picture.width, picture.height))
    const canvas = document.createElement('canvas')
    canvas.width = Math.max(1, Math.round(picture.width * scale))
    canvas.height = Math.max(1, Math.round(picture.height * scale))
    canvas.getContext('2d')!.drawImage(picture, 0, 0, canvas.width, canvas.height)
    picture.close()
    return await new Promise((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.82))
  } catch { return null }
}
