import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Ban, Eye, EyeOff, X } from 'lucide-react'
import { auth } from '../../lib/auth'
import { useAct } from '../../lib/financeHooks'
import { apiError } from '../../lib/hr'
import { useSites } from '../../lib/hrHooks'
import { PERMIT_KINDS, taxi, type PermitDto } from '../../lib/taxi'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { useToast } from '../../components/toast'
import { PageHead } from '../hr/hrShared'
import { Folders, Pager } from '../supply/supplyShared'
import { At, Shekels } from '../finance/financeShared'
import { PermitStatusPill, Plate } from './taxiShared'

type Folder = 'all' | 'issued' | 'late' | 'departed' | 'cancelled'

/** أذونات المغادرة: the supervisor's site, or every site for the accountant. The supervisor cancels one with its receipt. */
export default function PermitsPage() {
  const { t } = useTranslation()
  const [folder, setFolder] = useState<Folder>('issued')
  const [search, setSearch] = useState('')
  const [kind, setKind] = useState('')
  const [site, setSite] = useState<number | undefined>()
  const [page, setPage] = useState(1)
  const [open, setOpen] = useState<number | null>(null)
  const { data, isLoading, isError } = useQuery({
    queryKey: ['taxi', 'permits', folder, search, kind, site, page],
    queryFn: () => taxi.permits({ folder, search: search || undefined, kind: kind || undefined, siteId: site, page, pageSize: 25 }),
    placeholderData: keepPreviousData,
  })
  const rows = data?.page.items
  const shown = rows?.find((p) => p.id === open)
  const c = data?.counts
  const to = <T,>(set: (v: T) => void) => (v: T) => { set(v); setPage(1) }

  return (
    <div>
      <PageHead title={t('taxi.list.title')} />
      <Folders value={folder} onChange={to(setFolder)} items={[
        { key: 'issued', label: t('taxi.status.Issued'), count: c?.issued }, { key: 'late', label: t('taxi.late'), count: c?.late },
        { key: 'departed', label: t('taxi.status.Departed'), count: c?.departed }, { key: 'cancelled', label: t('taxi.status.Cancelled'), count: c?.cancelled },
        { key: 'all', label: t('hr.common.all'), count: c && c.issued + c.departed + c.cancelled },
      ]} />
      {shown && <Details key={shown.id} permit={shown} onClose={() => setOpen(null)} />}
      <section className="doc-card">
        <div className="sup-toolbar">
          <LabeledInput label={t('taxi.list.search')} value={search} containerClassName="grow" onChange={(e) => to(setSearch)(e.target.value)} />
          <LabeledSelect label={t('taxi.kind')} value={kind} onChange={(e) => to(setKind)(e.target.value)}>
            <option value="">{t('hr.common.all')}</option>{PERMIT_KINDS.map((k) => <option key={k} value={k}>{t(`taxi.kindName.${k}`)}</option>)}
          </LabeledSelect>
          {auth.hasPermission('FinShifts.View') && <SiteSelect value={site} onChange={to(setSite)} />}
        </div>
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('fin.receipt.number')}</th><th>{t('fin.receipt.issuedAt')}</th><th>{t('fin.common.site')}</th><th>{t('taxi.driver')}</th><th>{t('taxi.plate')}</th>
                <th>{t('taxi.kind')}</th><th className="num">{t('taxi.passengers')}</th><th className="num">{t('fin.receipt.amount')}</th><th>{t('hr.common.status')}</th><th>{t('hr.common.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={10} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={10} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {rows?.length === 0 && <tr><td colSpan={10} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {rows?.map((p) => (
                <tr key={p.id} className={p.isLate ? 'is-low' : undefined}>
                  <td><Plate value={p.number} /></td><td><At value={p.issuedAt} /></td><td>{p.siteName}</td><td>{p.driverName}</td><td><Plate value={p.plateNumber} /></td>
                  <td>{t(`taxi.kindName.${p.kind}`)}</td><td className="num"><Passengers permit={p} /></td><td className="num"><Shekels value={p.amount} /></td>
                  <td><PermitStatusPill status={p.status} late={p.isLate} /></td>
                  <td><button type="button" className="btn btn-ghost btn-sm" aria-expanded={open === p.id} onClick={() => setOpen(open === p.id ? null : p.id)}><Eye size={14} aria-hidden /> {t('taxi.list.details')}</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {data && <Pager page={page} totalPages={data.page.totalPages} onPage={setPage} />}
      </section>
    </div>
  )
}

export function SiteSelect({ value, onChange }: { value: number | undefined; onChange: (v: number | undefined) => void }) {
  const { t } = useTranslation()
  const sites = useSites()
  return (
    <LabeledSelect label={t('fin.common.site')} value={value ?? ''} onChange={(e) => onChange(Number(e.target.value) || undefined)}>
      <option value="">{t('hr.common.all')}</option>{sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
    </LabeledSelect>
  )
}

/** The paper's count, and the gate's beside it when they differ. */
export function Passengers({ permit: p }: { permit: PermitDto }) {
  const differs = p.gatePassengerCount != null && p.gatePassengerCount !== p.passengerCount
  return <>{p.passengerCount}{differs && <span className="is-low-num"> ← {p.gatePassengerCount}</span>}</>
}

function Details({ permit: p, onClose }: { permit: PermitDto; onClose: () => void }) {
  const { t } = useTranslation()
  const { prompt } = useConfirmDialog()
  const { busy, act } = useAct()

  async function cancel() {
    const reason = await prompt({ title: `${t('taxi.list.cancel')}: ${p.number}`, label: t('fin.receipt.voidReason'), required: t('fin.receipt.voidReasonRequired'), confirmText: t('taxi.list.cancel') })
    if (reason !== null && await act(() => taxi.cancel(p.id, reason), () => t('taxi.list.cancelled', { number: p.number }))) onClose()
  }

  return (
    <section className="doc-card" style={{ marginBottom: '1rem' }} aria-label={p.number}>
      <div className="row-actions" style={{ justifyContent: 'space-between', alignItems: 'flex-start' }}>
        <dl className="sup-facts">
          <dt>{t('fin.receipt.number')}</dt><dd><strong><Plate value={p.number} /></strong> <PermitStatusPill status={p.status} late={p.isLate} /></dd>
          <dt>{t('taxi.driver')}</dt><dd>{p.driverName}</dd>
          <dt>{t('taxi.driverPermit')}</dt><dd><Plate value={p.driverPermitNumber} /></dd>
          <dt>{t('taxi.mobile')}</dt><dd><Mobile permit={p} /></dd>
          <dt>{t('taxi.plate')}</dt><dd><Plate value={p.plateNumber} /></dd>
          <dt>{t('taxi.kind')}</dt><dd>{t(`taxi.kindName.${p.kind}`)}</dd>
          <dt>{t('taxi.movementLabel')}</dt><dd>{t(`taxi.movement.${p.movement}`)}</dd>
          <dt>{t('taxi.passengers')}</dt><dd>{p.passengerCount}</dd>
          <dt>{t('fin.receipt.amount')}</dt><dd><Shekels value={p.amount} /> · {t(`fin.method.${p.method}`)}</dd>
          <dt>{t('taxi.list.issuedBy')}</dt><dd>{p.issuedByName} · <At value={p.issuedAt} /></dd>
          {p.departedAt && <><dt>{t('taxi.departedAt')}</dt><dd>{p.gateEmployeeName} · <At value={p.departedAt} /></dd><dt>{t('taxi.gate.count')}</dt><dd>{p.gatePassengerCount}</dd></>}
          {p.cancelledAt && <><dt>{t('taxi.list.cancelledBy')}</dt><dd>{p.cancelledByName} · <At value={p.cancelledAt} /></dd><dt>{t('fin.receipt.voidReason')}</dt><dd>{p.cancelReason}</dd></>}
        </dl>
        <div className="row-actions">
          {p.canCancel && <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => void cancel()}><Ban size={15} aria-hidden /> {t('taxi.list.cancel')}</button>}
          <button type="button" className="btn btn-ghost" onClick={onClose}><X size={15} aria-hidden /> {t('hr.common.close')}</button>
        </div>
      </div>
    </section>
  )
}

function Mobile({ permit: p }: { permit: PermitDto }) {
  const { t } = useTranslation()
  const toast = useToast()
  const [value, setValue] = useState<string | null>(null)
  if (!p.mobileMasked) return <span className="muted">—</span>
  async function toggle() {
    if (value) { setValue(null); return }
    try { setValue(await taxi.revealMobile(p.id)) }
    catch (err) { toast.error(apiError(err, t('hr.common.loadFailed'))) }
  }
  return (
    <span className="row-actions" style={{ justifyContent: 'flex-start' }}>
      <span dir="ltr">{value ?? p.mobileMasked}</span>
      {auth.hasPermission('TaxiSensitive.View') && (
        <button type="button" className="btn btn-ghost btn-sm" onClick={() => void toggle()} title={t('hr.file.revealHint')} aria-label={t(value ? 'hr.file.hide' : 'hr.file.reveal')}>
          {value ? <EyeOff size={14} aria-hidden /> : <Eye size={14} aria-hidden />}
        </button>
      )}
    </span>
  )
}
