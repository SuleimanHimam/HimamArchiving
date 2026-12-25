import { useTranslation } from 'react-i18next'
import { useQueryClient } from '@tanstack/react-query'
import { useToast } from '../components/toast'
import { documentNumber, parking, type BookingDto, type CarDetails, type DocumentKind, type Door, type IntakeDeskDto, type ParkingRequestDto } from './parking'
import { blobError, printPdf } from './printPdf'

/** A car's form as it is typed: every value a text. */
export interface CarDraft {
  documentKind: DocumentKind; documentNumber: string; driverName: string; mobile: string; plateNumber: string; vehicleTypeId: string; color: string; lotId: string
  parkedByEmployeeId: string; odometer: string; paperTicketNumber: string; otherReceiverName: string; otherReceiverDocument: string; expectedReturnDate: string; note: string
}

export const blankCar = (lotId = ''): CarDraft => ({
  documentKind: 'NationalId', documentNumber: '', driverName: '', mobile: '', plateNumber: '', vehicleTypeId: '', color: '', lotId,
  parkedByEmployeeId: '', odometer: '', paperTicketNumber: '', otherReceiverName: '', otherReceiverDocument: '', expectedReturnDate: '', note: '',
})

/** A recorded request as a form. The personal numbers stay empty, which keeps them. */
export const draftOf = (p: ParkingRequestDto): CarDraft => ({
  documentKind: p.documentKind, documentNumber: '', driverName: p.driverName, mobile: '', plateNumber: p.plateNumber, vehicleTypeId: `${p.vehicleTypeId}`, color: p.color ?? '',
  lotId: `${p.lotId}`, parkedByEmployeeId: `${p.parkedByEmployeeId}`, odometer: p.odometer == null ? '' : `${p.odometer}`, paperTicketNumber: p.paperTicketNumber ?? '',
  otherReceiverName: p.otherReceiverName ?? '', otherReceiverDocument: '', expectedReturnDate: p.expectedReturnDate ?? '', note: p.note ?? '',
})

/** A booking as a form. What went out of use since is picked again; the personal numbers stay empty, which keeps the booked ones. */
export const draftOfBooking = (b: BookingDto, desk: IntakeDeskDto): CarDraft => ({
  ...blankCar(desk.lots.some((l) => l.id === b.lotId) ? `${b.lotId}` : ''), documentKind: b.documentKind, driverName: b.driverName, plateNumber: b.plateNumber,
  vehicleTypeId: desk.vehicleTypes.some((x) => x.id === b.vehicleTypeId) ? `${b.vehicleTypeId}` : '', otherReceiverName: b.otherReceiverName ?? '', expectedReturnDate: b.returnDate,
})

export function carOf(f: CarDraft): CarDetails {
  const text = (s: string) => s.trim() || null
  return {
    documentKind: f.documentKind, documentNumber: text(f.documentNumber), driverName: f.driverName, mobile: text(f.mobile), plateNumber: f.plateNumber,
    vehicleTypeId: Number(f.vehicleTypeId), color: text(f.color), lotId: Number(f.lotId), parkedByEmployeeId: Number(f.parkedByEmployeeId),
    odometer: f.odometer.trim() ? Number(f.odometer) : null, paperTicketNumber: text(f.paperTicketNumber), otherReceiverName: text(f.otherReceiverName),
    otherReceiverDocument: text(f.otherReceiverDocument), expectedReturnDate: text(f.expectedReturnDate), note: text(f.note),
  }
}

/** The labels of what is still to be filled in. */
export function missingOf(f: CarDraft, keepsDocument: boolean, keepsMobile: boolean): string[] {
  return [
    !(documentNumber(f.documentKind, f.documentNumber) || keepsDocument && !f.documentNumber.trim()) && `park.document.${f.documentKind}`,
    !f.driverName.trim() && 'park.driver', !f.mobile.trim() && !keepsMobile && 'park.mobile', !f.plateNumber.trim() && 'park.plate',
    !f.vehicleTypeId && 'park.vehicleType', !f.lotId && 'park.lot', !f.parkedByEmployeeId && 'park.parkedBy',
  ].filter((x): x is string => !!x)
}

/** One after the other: they share a crossing's connection, and the server holds the request for each. */
export async function sendPhotos(door: Door, id: number, photos: Blob[]) {
  for (const photo of photos) await parking.addPhoto(door, id, photo)
}

export function usePrintSlip(door: Door) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  return async (id: number) => {
    try {
      printPdf(await parking.slip(door, id))
      await qc.invalidateQueries({ queryKey: ['parking', 'detail'] })
    }
    catch (err) { toast.error(await blobError(err, t('hrt.print.failed'))) }
  }
}
