import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { FilePen, Printer, ReceiptText } from 'lucide-react'
import { useAct } from '../../lib/financeHooks'
import { MAX_PHOTOS, documentNumber, parking, type IntakeDeskDto, type KnownDriverDto, type ParkingRequestDto } from '../../lib/parking'
import { blankCar, carOf, missingOf, sendPhotos, usePrintSlip, type CarDraft } from '../../lib/parkingForm'
import { requestKey } from '../../lib/taxi'
import { useToast } from '../../components/toast'
import { PageHead } from '../hr/hrShared'
import { At } from '../finance/financeShared'
import { Plate } from '../taxi/taxiShared'
import { CarFields, CorrectForm, PhotoButton, PhotoThumb, RequestPhotos, SamePlate } from './parkingShared'

/** استلام سيارة: the attendant fills it in beside the car, and prints its slip. Below it, what they took in and may still correct. */
export default function IntakePage() {
  const { t } = useTranslation()
  const { data: desk, isLoading, isError } = useQuery({ queryKey: ['parking', 'desk'], queryFn: parking.desk })
  const print = usePrintSlip('intake')
  const notReady = desk && !desk.refusal && (desk.lots.length === 0 ? 'park.desk.noLots' : desk.vehicleTypes.length === 0 ? 'park.desk.noTypes' : null)
  return (
    <div>
      <PageHead title={t('park.desk.title')} />
      {desk?.siteName && <p className="muted" style={{ marginTop: '-.5rem' }}>{desk.siteName}</p>}
      {isLoading && <p className="muted">{t('hr.common.loading')}</p>}
      {isError && <p className="muted">{t('hr.common.loadFailed')}</p>}
      {desk?.refusal && <p className="doc-card" role="alert">{desk.refusal}</p>}
      {notReady && <p className="doc-card" role="alert">{t(notReady)}</p>}
      {desk && !desk.refusal && !notReady && <IntakeForm desk={desk} onReceived={print} />}
      {desk && !desk.refusal && <Mine onPrint={print} />}
    </div>
  )
}

function IntakeForm({ desk, onReceived }: { desk: IntakeDeskDto; onReceived: (id: number) => Promise<void> }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const { busy, act } = useAct()
  const [key, setKey] = useState(requestKey)
  const [f, setF] = useState(() => blankCar())
  const [photos, setPhotos] = useState<Blob[]>([])
  /** Answers for the document and the plate they were asked for: one that comes late must not speak of the next car. */
  const [known, setKnown] = useState<{ document: string; driver: KnownDriverDto | null } | null>(null)
  const [present, setPresent] = useState<{ plate: string; number: string | null } | null>(null)
  const set = (change: Partial<CarDraft>) => setF((was) => ({ ...was, ...change }))
  const documentOf = (x: CarDraft) => `${x.documentKind}:${documentNumber(x.documentKind, x.documentNumber)}`
  const driver = known?.document === documentOf(f) ? known.driver : null
  const inside = present?.plate === f.plateNumber.trim() ? present.number : null
  const missing = missingOf(f, false, !!driver)
  const started = missing.length < 7
  const ready = missing.length === 0

  /** What was entered last time for this document, where nothing is typed yet. Only a help: without an answer the form is as good. */
  async function lookUpDriver() {
    const [number, asked] = [documentNumber(f.documentKind, f.documentNumber), documentOf(f)]
    if (!number) return
    const found = await parking.driver(f.documentKind, number).catch(() => null)
    setKnown({ document: asked, driver: found })
    if (!found) return
    setF((was) => documentOf(was) !== asked ? was : {
      ...was, driverName: was.driverName || found.driverName, plateNumber: was.plateNumber || found.plateNumber, color: was.color || (found.color ?? ''),
      vehicleTypeId: was.vehicleTypeId || (desk.vehicleTypes.some((x) => x.id === found.vehicleTypeId) ? `${found.vehicleTypeId}` : ''),
    })
    if (!f.plateNumber.trim()) await lookUpPlate(found.plateNumber)
  }

  async function lookUpPlate(typed: string) {
    const plate = typed.trim()
    if (plate) setPresent({ plate, number: await parking.present(plate).catch(() => null) })
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!ready) return
    const taken = photos
    const done = await act(() => parking.receive(key, carOf(f)).then((p) => {
      // Cleared the moment it is recorded: the next car is already waiting.
      setKey(requestKey()); setF(blankCar(f.lotId)); setPhotos([])
      return p
    }), (p) => t('park.desk.received', { number: p.number }))
    if (!done) return   // the form and its key stay: sent again, it is still one car
    await onReceived(done.result.id)
    if (taken.length === 0) return
    // The car is in either way; what did not arrive is taken again from the list below.
    try { await sendPhotos('intake', done.result.id, taken) }
    catch { toast.error(t('park.photo.failed', { number: done.result.number })) }
    await qc.invalidateQueries({ queryKey: ['parking'] })
  }

  return (
    <form className="doc-card taxi-form" onSubmit={(e) => void submit(e)} style={{ marginBottom: '1rem' }}>
      <CarFields value={f} onChange={set} desk={desk} mobileHint={driver?.mobileMasked} onDocument={() => void lookUpDriver()} onPlate={() => void lookUpPlate(f.plateNumber)} />
      {inside && <p role="alert" className="taxi-warning">{t('park.desk.present', { number: inside })}</p>}
      <div role="group" aria-label={t('park.photo.label')}>
        <p className="parking-label" aria-hidden>{t('park.photo.label')}</p>
        <div className="parking-photos">
          {photos.map((x, i) => <PhotoThumb key={i} blob={x} title={t('park.photo.title', { n: i + 1 })} onRemove={() => setPhotos((was) => was.filter((y) => y !== x))} />)}
          <PhotoButton room={MAX_PHOTOS - photos.length} busy={busy} onPhotos={(added) => setPhotos((was) => [...was, ...added].slice(0, MAX_PHOTOS))} />
        </div>
      </div>
      {ready && photos.length === 0 && <p role="status" className="taxi-warning">{t('park.photo.missing')}</p>}
      {started && missing.length > 0 && (
        <p id="car-missing" className="muted" style={{ margin: 0 }} aria-live="polite">{t('park.missing', { list: missing.map((k) => t(k)).join(t('common.listSeparator')) })}</p>
      )}
      <button className="btn btn-success taxi-submit" disabled={busy || !ready} aria-describedby={started && missing.length > 0 ? 'car-missing' : undefined}>
        <Printer size={18} aria-hidden /> {t('park.desk.submit')}
      </button>
    </form>
  )
}

function Mine({ onPrint }: { onPrint: (id: number) => Promise<void> }) {
  const { t } = useTranslation()
  const { data, isLoading, isError } = useQuery({ queryKey: ['parking', 'mine'], queryFn: parking.mine, refetchInterval: 30_000 })
  const [open, setOpen] = useState<number | null>(null)
  const shown = data?.find((p) => p.id === open)
  return (
    <section className="doc-card">
      <h3 className="detail-h3" style={{ marginTop: 0 }}><ReceiptText size={16} aria-hidden /> {t('park.desk.mine')}</h3>
      <div className="table-scroll">
        <table className="reg-table fin-table">
          <thead>
            <tr>
              <th>{t('park.number')}</th><th>{t('park.receivedAt')}</th><th>{t('park.plate')}</th><th>{t('park.driver')}</th><th>{t('park.lot')}</th>
              <th className="num">{t('park.photo.label')}</th><th>{t('park.desk.until')}</th><th>{t('hr.common.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {isLoading && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loading')}</td></tr>}
            {isError && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
            {data?.length === 0 && <tr><td colSpan={8} className="reg-empty">{t('park.desk.none')}</td></tr>}
            {data?.map((p) => (
              <tr key={p.id}>
                <td><Plate value={p.number} /></td><td><At value={p.receivedAt} /></td><td><Plate value={p.plateNumber} /></td><td>{p.driverName}</td><td>{p.lotName}</td>
                <td className="num">{p.photoCount}</td><td><At value={p.editableUntil} /></td>
                <td>
                  <div className="row-actions">
                    <button type="button" className="btn btn-ghost btn-sm" aria-expanded={open === p.id} onClick={() => setOpen(open === p.id ? null : p.id)}><FilePen size={14} aria-hidden /> {t('hr.common.edit')}</button>
                    <button type="button" className="btn btn-ghost btn-sm" onClick={() => void onPrint(p.id)}><Printer size={14} aria-hidden /> {t('park.slip')}</button>
                  </div>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {shown && <Correct key={shown.id} request={shown} onDone={() => setOpen(null)} />}
    </section>
  )
}

function Correct({ request: p, onDone }: { request: ParkingRequestDto; onDone: () => void }) {
  const { t } = useTranslation()
  const { data } = useQuery({ queryKey: ['parking', 'detail', 'intake', p.id], queryFn: () => parking.get('intake', p.id) })
  return (
    <div style={{ marginTop: '1rem', display: 'grid', gap: '1rem' }}>
      <h3 className="detail-h3" style={{ margin: 0 }}>{t('park.correct')} <Plate value={p.number} /></h3>
      <SamePlate request={p} />
      {data && <RequestPhotos door="intake" request={p} photos={data.photos} />}
      <CorrectForm key={p.rowVersion} door="intake" request={p} onDone={onDone} />
    </div>
  )
}
