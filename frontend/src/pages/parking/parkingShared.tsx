import { useEffect, useRef, useState, type ChangeEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery } from '@tanstack/react-query'
import { Camera, Eye, EyeOff, Trash2 } from 'lucide-react'
import { auth } from '../../lib/auth'
import { useAct } from '../../lib/financeHooks'
import { apiError } from '../../lib/hr'
import {
  DOCUMENT_KINDS, documentNumber, MAX_PHOTOS, parking, smallPhoto,
  type DocumentKind, type Door, type IntakeDeskDto, type NamedDto, type ParkingRequestDto, type ParkingStatus, type PhotoDto,
} from '../../lib/parking'
import { carOf, draftOf, missingOf, sendPhotos, type CarDraft } from '../../lib/parkingForm'
import { LabeledInput, LabeledSelect, LabeledTextarea } from '../../components/ui/labeled-input'
import { Dialog, DialogContent, DialogTitle } from '../../components/ui/dialog'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { useToast } from '../../components/toast'
import { Choices } from '../taxi/taxiShared'
import './parking.css'

/* Pieces shared by the parking screens. */

const PILL: Record<ParkingStatus, string> = { New: 's-new', Waiting: 's-inprogress', Cancelled: 's-archived' }

export function ParkingStatusPill({ status }: { status: ParkingStatus }) {
  const { t } = useTranslation()
  return <span className={`status-pill ${PILL[status]}`}>{t(`park.status.${status}`)}</span>
}

/** The same plate on another parked car: the car recorded twice, or two cars with a plate typed in part. */
export function SamePlate({ request: p }: { request: ParkingRequestDto }) {
  const { t } = useTranslation()
  return p.samePlateNumbers.length === 0 ? null : <p role="status" className="taxi-warning">{t('park.samePlate', { list: p.samePlateNumbers.join(t('common.listSeparator')) })}</p>
}

// ---------------------------------------------------------------- the car's form

export function CarFields({ value: f, onChange: set, desk, mobileHint, kept: own, current, onDocument, onPlate }: {
  value: CarDraft; onChange: (change: Partial<CarDraft>) => void; desk: IntakeDeskDto
  /** The mobile kept when none is typed. */
  mobileHint?: string | null
  /** The document kept when none is typed: the corrected request's, or the booking's. */
  kept?: { kind: DocumentKind; masked: string }
  /** The request being corrected: its values stay on offer even when they went out of use. */
  current?: ParkingRequestDto
  onDocument?: () => void; onPlate?: () => void
}) {
  const { t } = useTranslation()
  const withCurrent = <T extends NamedDto>(items: T[], own: T | undefined) => (own && items.every((i) => i.id !== own.id) ? [own, ...items] : items)
  const types = withCurrent(desk.vehicleTypes, current && { id: current.vehicleTypeId, name: current.vehicleType })
  const staff = withCurrent(desk.staff, current && { id: current.parkedByEmployeeId, name: current.parkedByName })
  const lots = withCurrent(desk.lots, current && { id: current.lotId, name: current.lotName, capacity: 0, present: 0, isVip: false })
  const lot = lots.find((l) => `${l.id}` === f.lotId)
  const full = lot && lot.id !== current?.lotId && lot.present >= lot.capacity
  const kept = own?.kind === f.documentKind ? own.masked : null
  const document = documentNumber(f.documentKind, f.documentNumber)
  const badDocument = !!f.documentNumber.trim() && !document
  const shortId = f.documentKind === 'NationalId' && document?.length === 8
  return (
    <>
      <Choices required label={t('park.documentKind')} value={f.documentKind} onChange={(documentKind) => set({ documentKind })} options={DOCUMENT_KINDS.map((k) => ({ key: k, text: t(`park.document.${k}`) }))} />
      <div className="form-grid">
        <LabeledInput label={t(`park.document.${f.documentKind}`)} required={!kept} dir="ltr" maxLength={24} autoComplete="off" inputMode={f.documentKind === 'NationalId' ? 'numeric' : 'text'}
          value={f.documentNumber} hint={shortId ? t('park.documentShort') : kept ? t('park.keeps', { value: kept }) : undefined} error={badDocument ? t(`park.documentRule.${f.documentKind}`) : undefined}
          onChange={(e) => set({ documentNumber: e.target.value })} onBlur={onDocument} />
        <LabeledInput label={t('park.driver')} required maxLength={200} autoComplete="off" value={f.driverName} onChange={(e) => set({ driverName: e.target.value })} />
        <LabeledInput label={t('park.mobile')} required={!mobileHint} type="tel" inputMode="tel" dir="ltr" maxLength={20} autoComplete="off" value={f.mobile}
          hint={mobileHint ? t('park.keeps', { value: mobileHint }) : undefined} onChange={(e) => set({ mobile: e.target.value })} />
        <LabeledInput label={t('park.plate')} required dir="ltr" maxLength={20} autoComplete="off" value={f.plateNumber} onChange={(e) => set({ plateNumber: e.target.value })} onBlur={onPlate} />
        <LabeledSelect label={t('park.vehicleType')} required value={f.vehicleTypeId} onChange={(e) => set({ vehicleTypeId: e.target.value })}>
          <option value="">{t('park.pick')}</option>{types.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
        </LabeledSelect>
        <LabeledSelect label={t('park.parkedBy')} required value={f.parkedByEmployeeId} onChange={(e) => set({ parkedByEmployeeId: e.target.value })}>
          <option value="">{t('park.pick')}</option>{staff.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
        </LabeledSelect>
      </div>
      <Choices required label={t('park.lot')} value={f.lotId || null} onChange={(lotId) => set({ lotId })} options={lots.map((l) => ({
        key: `${l.id}`, text: l.isVip ? `${l.name} · VIP` : l.name, hint: l.capacity > 0 ? t('park.occupancy', { present: l.present, capacity: l.capacity }) : undefined,
      }))} />
      {full && <p role="alert" className="taxi-warning">{t('park.full', { lot: lot.name })}</p>}
      <details className="parking-more">
        <summary>{t('park.more')}</summary>
        <div className="form-grid">
          <LabeledInput label={t('park.color')} maxLength={50} autoComplete="off" value={f.color} onChange={(e) => set({ color: e.target.value })} />
          <LabeledInput label={t('park.odometer')} type="number" inputMode="numeric" min={0} max={9_999_999} step={1} dir="ltr" value={f.odometer} onChange={(e) => set({ odometer: e.target.value })} />
          <LabeledInput label={t('park.paperTicket')} dir="ltr" maxLength={32} autoComplete="off" value={f.paperTicketNumber} onChange={(e) => set({ paperTicketNumber: e.target.value })} />
          <LabeledInput label={t('park.expectedReturn')} type="date" value={f.expectedReturnDate} onChange={(e) => set({ expectedReturnDate: e.target.value })} />
          <LabeledInput label={t('park.receiver')} maxLength={200} autoComplete="off" value={f.otherReceiverName} onChange={(e) => set({ otherReceiverName: e.target.value })} />
          <LabeledInput label={t('park.receiverDocument')} dir="ltr" maxLength={32} autoComplete="off" value={f.otherReceiverDocument}
            hint={current?.otherReceiverDocumentMasked && f.otherReceiverName.trim() === current.otherReceiverName ? t('park.keeps', { value: current.otherReceiverDocumentMasked }) : undefined}
            onChange={(e) => set({ otherReceiverDocument: e.target.value })} />
          <LabeledTextarea label={t('hr.common.notes')} maxLength={1000} rows={2} value={f.note} onChange={(e) => set({ note: e.target.value })} />
        </div>
      </details>
    </>
  )
}

/** Corrects a request: with a reason once its half hour is over. */
export function CorrectForm({ door, request: p, onDone }: { door: Door; request: ParkingRequestDto; onDone: () => void }) {
  const { t } = useTranslation()
  const { busy, act } = useAct()
  const [f, setF] = useState(() => draftOf(p))
  const [reason, setReason] = useState('')
  const { data: desk, isError } = useQuery({ queryKey: ['parking', 'options', door, p.id], queryFn: () => (door === 'intake' ? parking.desk() : parking.options(p.id)) })
  if (isError) return <p className="muted">{t('hr.common.loadFailed')}</p>
  if (!desk) return <p className="muted">{t('hr.common.loading')}</p>
  const needsReason = door === 'requests'
  const missing = missingOf(f, f.documentKind === p.documentKind, true)
  if (needsReason && !reason.trim()) missing.push('park.reason')
  return (
    <form className="taxi-form" onSubmit={(e) => {
      e.preventDefault()
      void act(() => parking.correct(door, p.id, { car: carOf(f), rowVersion: p.rowVersion, reason: reason.trim() || null }),
        (saved) => saved.samePlateNumbers.length > 0 ? `${t('hr.common.saved')}. ${t('park.samePlate', { list: saved.samePlateNumbers.join(t('common.listSeparator')) })}` : t('hr.common.saved')).then((ok) => { if (ok) onDone() })
    }}>
      <CarFields value={f} onChange={(change) => setF((was) => ({ ...was, ...change }))} desk={desk} current={p} kept={{ kind: p.documentKind, masked: p.documentMasked }} mobileHint={p.mobileMasked} />
      {needsReason && <LabeledTextarea label={t('park.reason')} required maxLength={1000} rows={2} value={reason} onChange={(e) => setReason(e.target.value)} />}
      {missing.length > 0 && <p className="muted" style={{ margin: 0 }} aria-live="polite">{t('park.missing', { list: missing.map((k) => t(k)).join(t('common.listSeparator')) })}</p>}
      <div className="form-actions">
        <button type="button" className="btn btn-ghost" onClick={onDone}>{t('hr.common.cancel')}</button>
        <button className="btn btn-primary" disabled={busy || missing.length > 0}>{t('hr.common.save')}</button>
      </div>
    </form>
  )
}

// ---------------------------------------------------------------- photos

/** Takes pictures with the tablet's camera, or picks them. Gives them back already small. */
export function PhotoButton({ room, busy, onPhotos }: { room: number; busy?: boolean; onPhotos: (photos: Blob[]) => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const [working, setWorking] = useState(false)
  async function pick(e: ChangeEvent<HTMLInputElement>) {
    const files = Array.from(e.target.files ?? [])
    e.target.value = ''
    if (files.length > room) toast.error(t('park.photo.limit', { max: MAX_PHOTOS }))
    setWorking(true)
    const small = (await Promise.all(files.slice(0, Math.max(0, room)).map(smallPhoto))).filter((x): x is Blob => !!x)
    setWorking(false)
    if (small.length < Math.min(files.length, room)) toast.error(t('park.photo.unreadable'))
    if (small.length > 0) onPhotos(small)
  }
  const off = busy || working || room <= 0
  return (
    <label className={`btn btn-ghost parking-add${off ? ' is-disabled' : ''}`} aria-disabled={off}>
      <Camera size={18} aria-hidden /> {t('park.photo.add')}
      <input type="file" className="sr-only" accept="image/jpeg,image/png" multiple disabled={off} onChange={(e) => void pick(e)} />
    </label>
  )
}

function Picture({ blob, alt }: { blob: Blob; alt: string }) {
  const img = useRef<HTMLImageElement>(null)
  useEffect(() => {
    const url = URL.createObjectURL(blob)
    img.current!.src = url
    return () => URL.revokeObjectURL(url)
  }, [blob])
  return <img ref={img} alt={alt} />
}

export function PhotoThumb({ blob, title, onRemove }: { blob: Blob | undefined; title: string; onRemove?: () => void }) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(false)
  return (
    <div className="parking-photo">
      <button type="button" disabled={!blob} onClick={() => setOpen(true)} aria-label={t('park.photo.open', { title })}>{blob && <Picture blob={blob} alt="" />}</button>
      {onRemove && <button type="button" className="parking-photo__remove" onClick={onRemove} aria-label={t('park.photo.remove', { title })}><Trash2 size={15} aria-hidden /></button>}
      {open && blob && (
        <Dialog open onOpenChange={setOpen}>
          <DialogContent className="parking-view" aria-describedby={undefined}>
            <DialogTitle className="ps-10">{title}</DialogTitle>
            <Picture blob={blob} alt={title} />
          </DialogContent>
        </Dialog>
      )}
    </div>
  )
}

function StoredPhoto({ door, requestId, photo, title, onRemove }: { door: Door; requestId: number; photo: PhotoDto; title: string; onRemove?: () => void }) {
  // Not under ['parking']: a stored picture never changes, so an act on the request does not fetch it again.
  const { data } = useQuery({ queryKey: ['parking-photo', door, requestId, photo.id], queryFn: () => parking.photo(door, requestId, photo.id), staleTime: Infinity })
  return <PhotoThumb blob={data} title={title} onRemove={onRemove} />
}

export function RequestPhotos({ door, request: p, photos }: { door: Door; request: ParkingRequestDto; photos: PhotoDto[] }) {
  const { t } = useTranslation()
  const { prompt } = useConfirmDialog()
  const { busy, act } = useAct()
  const mayRemove = door === 'requests' && p.canCorrect

  async function remove(photo: PhotoDto) {
    const reason = await prompt({ title: t('park.photo.removeTitle'), label: t('park.reason'), required: t('park.reasonRequired'), confirmText: t('hr.common.delete') })
    if (reason !== null) await act(() => parking.removePhoto(p.id, photo.id, reason), () => t('hr.common.deleted'))
  }

  return (
    <div className="parking-photos">
      {photos.map((x, i) => <StoredPhoto key={x.id} door={door} requestId={p.id} photo={x} title={t('park.photo.title', { n: i + 1 })} onRemove={mayRemove ? () => void remove(x) : undefined} />)}
      {photos.length === 0 && <p className="taxi-warning" style={{ alignSelf: 'center' }}>{t('park.photo.none')}</p>}
      {p.canCorrect && <PhotoButton room={MAX_PHOTOS - photos.length} busy={busy} onPhotos={(added) => void act(() => sendPhotos(door, p.id, added), () => t('park.photo.added'))} />}
    </div>
  )
}

// ---------------------------------------------------------------- personal numbers

/** A masked number; whoever may see it whole presses for it, and that is recorded. */
export function Personal({ id, field, masked }: { id: number; field: 'document' | 'mobile' | 'receiver'; masked: string }) {
  const { t } = useTranslation()
  const toast = useToast()
  const [value, setValue] = useState<string | null>(null)
  async function toggle() {
    if (value) { setValue(null); return }
    try { setValue(await parking.reveal(id, field)) }
    catch (err) { toast.error(apiError(err, t('hr.common.loadFailed'))) }
  }
  return (
    <span className="row-actions" style={{ justifyContent: 'flex-start' }}>
      <span dir="ltr">{value ?? masked}</span>
      {auth.hasPermission('ParkingSensitive.View') && (
        <button type="button" className="btn btn-ghost btn-sm" onClick={() => void toggle()} title={t('hr.file.revealHint')} aria-label={`${t(value ? 'hr.file.hide' : 'hr.file.reveal')} ${t(`park.personal.${field}`)}`}>
          {value ? <EyeOff size={14} aria-hidden /> : <Eye size={14} aria-hidden />}
        </button>
      )}
    </span>
  )
}
