import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { Printer, ReceiptText } from 'lucide-react'
import type { PaymentMethod } from '../../lib/finance'
import { useAct } from '../../lib/financeHooks'
import { money } from '../../lib/hrTime'
import { blobError, printPdf } from '../../lib/printPdf'
import { MAX_PASSENGERS, MAX_TAXI_PASSENGERS, MOVEMENTS, PERMIT_KINDS, requestKey, SEATS, taxi, type KnownVehicleDto, type Movement, type PermitDeskDto, type PermitKind } from '../../lib/taxi'
import { LabeledInput } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'
import { PageHead } from '../hr/hrShared'
import { At } from '../finance/financeShared'
import { Choices, PermitStatusPill, Plate } from './taxiShared'

/** إذن مغادرة: the yard fills it in, collects its fee and prints it, in one step. Below it, the permits of the open shift to
 *  print again: without amounts or a count, because the till is blind. */
export default function PermitDeskPage() {
  const { t } = useTranslation()
  const { data: desk, isLoading, isError } = useQuery({ queryKey: ['taxi', 'desk'], queryFn: taxi.desk })
  const print = usePrintTicket()
  return (
    <div>
      <PageHead title={t('taxi.desk.title')} />
      {isLoading && <p className="muted">{t('hr.common.loading')}</p>}
      {isError && <p className="muted">{t('hr.common.loadFailed')}</p>}
      {desk && !desk.shiftNumber && (
        <p className="doc-card" role="alert">{t('taxi.desk.noShift')} <Link to="/app/cash-desk">{t('taxi.desk.openShift')}</Link></p>
      )}
      {desk?.shiftNumber && (
        <>
          <p className="muted" style={{ marginTop: '-.5rem' }}>{t('taxi.desk.shift')} <span dir="ltr" className="mono">{desk.shiftNumber}</span> · {desk.siteName}</p>
          <PermitForm desk={desk} onIssued={print} />
          <MyPermits onPrint={print} />
        </>
      )}
    </div>
  )
}

function usePrintTicket() {
  const { t } = useTranslation()
  const toast = useToast()
  return async (id: number) => {
    try { printPdf(await taxi.ticket(id)) }
    catch (err) { toast.error(await blobError(err, t('hrt.print.failed'))) }
  }
}

const blank = () => ({
  requestKey: requestKey(), plateNumber: '', driverPermitNumber: '', driverName: '', mobile: '', kind: null as PermitKind | null,
  passengers: '', movement: null as Movement | null, method: 'Cash' as PaymentMethod, cardReference: '',
})

function PermitForm({ desk, onIssued }: { desk: PermitDeskDto; onIssued: (id: number) => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, act } = useAct()
  const [f, setF] = useState(blank)
  /** The answer for the plate it was asked for: one that comes late must not speak of the next vehicle. */
  const [answer, setAnswer] = useState<{ plate: string; vehicle: KnownVehicleDto | null } | null>(null)
  const set = (change: Partial<typeof f>) => setF((was) => ({ ...was, ...change }))
  const price = desk.prices.find((p) => p.kind === f.kind)?.amount ?? null
  const passengers = Number(f.passengers)
  const seats = f.kind && SEATS[f.kind]
  const missing = [
    !f.plateNumber.trim() && 'taxi.plate', !f.driverPermitNumber.trim() && 'taxi.driverPermit', !f.driverName.trim() && 'taxi.driver',
    (!f.kind || price == null) && 'taxi.kind', !(passengers > 0) && 'taxi.passengers', !f.movement && 'taxi.movementLabel',
  ].filter((x): x is string => !!x)
  const started = missing.length < 6
  const waiting = answer?.plate === f.plateNumber.trim() ? answer.vehicle?.waitingNumber ?? null : null
  const ready = missing.length === 0 && !waiting

  /** What was entered last time for this plate, where nothing is typed yet. Only a help: without an answer the form is as good. */
  async function lookUp() {
    const plate = f.plateNumber.trim()
    if (!plate) return
    const found = await taxi.vehicle(plate).catch(() => null)
    setAnswer({ plate, vehicle: found })
    if (found) setF((was) => was.plateNumber.trim() !== plate ? was
      : { ...was, driverName: was.driverName || found.driverName, driverPermitNumber: was.driverPermitNumber || found.driverPermitNumber })
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!ready || !f.kind || !f.movement) return
    const { kind, movement } = f
    const done = await act(() => taxi.issue({
      requestKey: f.requestKey, driverPermitNumber: f.driverPermitNumber, driverName: f.driverName, plateNumber: f.plateNumber, mobile: f.mobile.trim() || null,
      kind, passengerCount: passengers, movement, method: f.method, cardReference: f.method === 'Card' ? f.cardReference.trim() || null : null,
    }).then((p) => {
      // Cleared the moment it is issued: act() then waits for the lists, and by then the next vehicle is being typed.
      setF(blank())
      return p
    }), (p) => t('taxi.desk.issued', { number: p.number }))
    if (!done) return void lookUp()   // the form and its key stay: sent again, it is still one permit
    await onIssued(done.result.id)
  }

  return (
    <form className="doc-card taxi-form" onSubmit={submit} style={{ marginBottom: '1rem' }}>
      <div className="form-grid">
        <LabeledInput label={t('taxi.plate')} required dir="ltr" maxLength={20} autoComplete="off" value={f.plateNumber} onChange={(e) => set({ plateNumber: e.target.value })} onBlur={() => void lookUp()} />
        <LabeledInput label={t('taxi.driverPermit')} required dir="ltr" maxLength={32} autoComplete="off" value={f.driverPermitNumber} onChange={(e) => set({ driverPermitNumber: e.target.value })} />
        <LabeledInput label={t('taxi.driver')} required maxLength={200} autoComplete="off" value={f.driverName} onChange={(e) => set({ driverName: e.target.value })} />
        <LabeledInput label={t('taxi.mobile')} type="tel" inputMode="tel" dir="ltr" maxLength={20} autoComplete="off" value={f.mobile} onChange={(e) => set({ mobile: e.target.value })} />
      </div>
      {waiting && <p role="alert" className="taxi-warning taxi-warning--block">{t('taxi.desk.waiting', { number: waiting })}</p>}

      <Choices required label={t('taxi.kind')} value={f.kind} onChange={(kind) => set({ kind, passengers: '' })}
        options={PERMIT_KINDS.map((k) => {
          const amount = desk.prices.find((p) => p.kind === k)?.amount
          return { key: k, text: t(`fin.fee.${k}`), hint: amount == null ? t('taxi.desk.noPrice') : <span dir="ltr">{money(amount)} ₪</span>, disabled: amount == null }
        })} />

      {f.kind === 'Bus' ? (
        <LabeledInput label={t('taxi.passengers')} required type="number" inputMode="numeric" min={1} max={MAX_PASSENGERS} step={1} dir="ltr" value={f.passengers} onChange={(e) => set({ passengers: e.target.value })} />
      ) : (
        <Choices required label={t('taxi.passengers')} width="4rem" value={f.passengers || null} onChange={(n) => set({ passengers: n })}
          options={Array.from({ length: MAX_TAXI_PASSENGERS }, (_, i) => ({ key: `${i + 1}`, text: i + 1 }))} />
      )}
      {seats != null && passengers > seats && <p role="alert" className="taxi-warning">{t('taxi.desk.overSeats', { seats })}</p>}

      <Choices required label={t('taxi.movementLabel')} value={f.movement} onChange={(movement) => set({ movement })} options={MOVEMENTS.map((m) => ({ key: m, text: t(`taxi.movement.${m}`) }))} />
      <Choices label={t('fin.receipt.method')} value={f.method} onChange={(method) => set({ method })} options={(['Cash', 'Card'] as const).map((m) => ({ key: m, text: t(`fin.method.${m}`) }))} />
      {f.method === 'Card' && <LabeledInput label={t('taxi.desk.cardReference')} hint={t('taxi.desk.cardHint')} dir="ltr" maxLength={32} autoComplete="off" value={f.cardReference} onChange={(e) => set({ cardReference: e.target.value })} />}

      {started && !waiting && missing.length > 0 && (
        <p id="permit-missing" className="muted" style={{ margin: 0 }} aria-live="polite">{t('taxi.desk.missing', { list: missing.map((k) => t(k)).join(t('common.listSeparator')) })}</p>
      )}
      <button className="btn btn-success taxi-submit" disabled={busy || !ready} aria-describedby={started && missing.length > 0 ? 'permit-missing' : undefined}>
        <Printer size={18} aria-hidden /> {price == null ? t('taxi.desk.submit') : t('taxi.desk.submitPrice', { amount: money(price) })}
      </button>
    </form>
  )
}

function MyPermits({ onPrint }: { onPrint: (id: number) => Promise<void> }) {
  const { t } = useTranslation()
  const { data, isLoading, isError } = useQuery({ queryKey: ['taxi', 'mine'], queryFn: taxi.myPermits, refetchInterval: 30_000 })
  return (
    <section className="doc-card">
      <h3 className="detail-h3" style={{ marginTop: 0 }}><ReceiptText size={16} aria-hidden /> {t('taxi.desk.mine')}</h3>
      <div className="table-scroll">
        <table className="reg-table fin-table">
          <thead>
            <tr>
              <th>{t('fin.receipt.number')}</th><th>{t('fin.receipt.issuedAt')}</th><th>{t('taxi.plate')}</th><th>{t('taxi.driver')}</th><th>{t('taxi.kind')}</th>
              <th className="num">{t('taxi.passengers')}</th><th>{t('hr.common.status')}</th><th>{t('hr.common.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {isLoading && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loading')}</td></tr>}
            {isError && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
            {data?.length === 0 && <tr><td colSpan={8} className="reg-empty">{t('taxi.desk.none')}</td></tr>}
            {data?.map((p) => (
              <tr key={p.id}>
                <td><Plate value={p.number} /></td><td><At value={p.issuedAt} /></td><td><Plate value={p.plateNumber} /></td><td>{p.driverName}</td>
                <td>{t(`fin.fee.${p.kind}`)}</td><td className="num">{p.passengerCount}</td><td><PermitStatusPill status={p.status} /></td>
                <td>{p.status === 'Cancelled' ? '—' : <button type="button" className="btn btn-ghost btn-sm" onClick={() => void onPrint(p.id)}><Printer size={14} aria-hidden /> {t('taxi.desk.reprint')}</button>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  )
}
