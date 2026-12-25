import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Ban, Eye, FilePen, Printer, X } from 'lucide-react'
import { auth } from '../../lib/auth'
import { useAct } from '../../lib/financeHooks'
import { day } from '../../lib/hrHooks'
import { parking, type RequestEventDto } from '../../lib/parking'
import { usePrintSlip } from '../../lib/parkingForm'
import { LabeledInput } from '../../components/ui/labeled-input'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { Folders, Pager } from '../supply/supplyShared'
import { At } from '../finance/financeShared'
import { Plate } from '../taxi/taxiShared'
import { SiteSelect } from '../taxi/PermitsPage'
import { CorrectForm, ParkingStatusPill, Personal, RequestPhotos, SamePlate } from './parkingShared'

type Folder = 'all' | 'new' | 'waiting' | 'cancelled'

/** طلبات الاصطفاف: the supervisor's site, or every site for the accountant. The supervisor corrects and cancels with a reason. */
export default function RequestsPage() {
  const { t } = useTranslation()
  const [folder, setFolder] = useState<Folder>('all')
  const [search, setSearch] = useState('')
  const [site, setSite] = useState<number | undefined>()
  const [page, setPage] = useState(1)
  const [open, setOpen] = useState<number | null>(null)
  const { data, isLoading, isError } = useQuery({
    queryKey: ['parking', 'requests', folder, search, site, page],
    queryFn: () => parking.list({ folder, search: search || undefined, siteId: site, page, pageSize: 25 }),
    placeholderData: keepPreviousData,
  })
  const rows = data?.page.items
  const c = data?.counts
  const to = <T,>(set: (v: T) => void) => (v: T) => { set(v); setPage(1) }

  return (
    <div>
      <PageHead title={t('park.list.title')} />
      <Folders value={folder} onChange={to(setFolder)} items={[
        { key: 'all', label: t('hr.common.all'), count: c && c.new + c.waiting + c.cancelled }, { key: 'new', label: t('park.status.New'), count: c?.new },
        { key: 'waiting', label: t('park.status.Waiting'), count: c?.waiting }, { key: 'cancelled', label: t('park.status.Cancelled'), count: c?.cancelled },
      ]} />
      {open !== null && <Details key={open} id={open} onClose={() => setOpen(null)} />}
      <section className="doc-card">
        <div className="sup-toolbar">
          <LabeledInput label={t('park.list.search')} value={search} maxLength={60} autoComplete="off" containerClassName="grow" onChange={(e) => to(setSearch)(e.target.value)} />
          {auth.hasPermission('FinShifts.View') && <SiteSelect value={site} onChange={to(setSite)} />}
        </div>
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('park.number')}</th><th>{t('park.receivedAt')}</th><th>{t('fin.common.site')}</th><th>{t('park.driver')}</th><th>{t('park.plate')}</th>
                <th>{t('park.vehicleType')}</th><th>{t('park.lot')}</th><th className="num">{t('park.photo.label')}</th><th>{t('hr.common.status')}</th><th>{t('hr.common.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={10} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={10} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {rows?.length === 0 && <tr><td colSpan={10} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {rows?.map((p) => (
                <tr key={p.id}>
                  <td><Plate value={p.number} /></td><td><At value={p.receivedAt} /></td><td>{p.siteName}</td><td>{p.driverName}</td><td><Plate value={p.plateNumber} /></td>
                  <td>{p.vehicleType}</td><td>{p.lotName}</td><td className="num">{p.photoCount}</td><td><ParkingStatusPill status={p.status} /></td>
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

function Details({ id, onClose }: { id: number; onClose: () => void }) {
  const { t } = useTranslation()
  const { prompt } = useConfirmDialog()
  const { busy, act } = useAct()
  const print = usePrintSlip('requests')
  const [editing, setEditing] = useState(false)
  const { data, isError } = useQuery({ queryKey: ['parking', 'detail', 'requests', id], queryFn: () => parking.get('requests', id) })
  if (!data) return <p className="doc-card muted" style={{ marginBottom: '1rem' }}>{t(isError ? 'hr.common.loadFailed' : 'hr.common.loading')}</p>
  const p = data.request
  const mayCorrect = p.canCorrect && auth.hasPermission('ParkingRequests.Edit')

  async function cancel() {
    const reason = await prompt({ title: `${t('park.list.cancel')}: ${p.number}`, label: t('park.reason'), required: t('park.reasonRequired'), confirmText: t('park.list.cancel') })
    if (reason !== null) await act(() => parking.cancel(p.id, reason), () => t('park.list.cancelled', { number: p.number }))
  }

  return (
    <section className="doc-card" style={{ marginBottom: '1rem', display: 'grid', gap: '1.1rem' }} aria-label={p.number}>
      <div className="row-actions" style={{ justifyContent: 'space-between', alignItems: 'flex-start' }}>
        <div className="row-actions"><strong className="parking-tag"><Plate value={p.number} /></strong> <ParkingStatusPill status={p.status} /></div>
        <div className="row-actions">
          {mayCorrect && !editing && <button type="button" className="btn btn-ghost" onClick={() => setEditing(true)}><FilePen size={15} aria-hidden /> {t('hr.common.edit')}</button>}
          {mayCorrect && <button type="button" className="btn btn-ghost" onClick={() => void print(p.id)}><Printer size={15} aria-hidden /> {t('park.slip')}</button>}
          {p.canCancel && <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => void cancel()}><Ban size={15} aria-hidden /> {t('park.list.cancel')}</button>}
          <button type="button" className="btn btn-ghost" onClick={onClose}><X size={15} aria-hidden /> {t('hr.common.close')}</button>
        </div>
      </div>
      <SamePlate request={p} />
      {editing && mayCorrect ? <CorrectForm key={p.rowVersion} door="requests" request={p} onDone={() => setEditing(false)} /> : (
        <dl className="sup-facts">
          <dt>{t('park.plate')}</dt><dd><Plate value={p.plateNumber} /> · {p.vehicleType}{p.color && ` · ${p.color}`}</dd>
          <dt>{t('park.lot')}</dt><dd>{p.siteName} · {p.lotName}</dd>
          <dt>{t('park.keyTag')}</dt><dd><Plate value={p.keyTag} /></dd>
          <dt>{t('park.driver')}</dt><dd>{p.driverName}</dd>
          <dt>{t(`park.document.${p.documentKind}`)}</dt><dd><Personal id={p.id} field="document" masked={p.documentMasked} /></dd>
          <dt>{t('park.mobile')}</dt><dd><Personal id={p.id} field="mobile" masked={p.mobileMasked} /></dd>
          <dt>{t('park.receivedBy')}</dt><dd>{p.receivedByName} · <At value={p.receivedAt} /></dd>
          <dt>{t('park.parkedBy')}</dt><dd>{p.parkedByName}</dd>
          {p.odometer != null && <><dt>{t('park.odometer')}</dt><dd><Plate value={p.odometer.toLocaleString('en-US')} /></dd></>}
          {p.paperTicketNumber && <><dt>{t('park.paperTicket')}</dt><dd><Plate value={p.paperTicketNumber} /></dd></>}
          {p.expectedReturnDate && <><dt>{t('park.expectedReturn')}</dt><dd>{day(p.expectedReturnDate)}</dd></>}
          {p.otherReceiverName && <><dt>{t('park.receiver')}</dt><dd>{p.otherReceiverName}{p.otherReceiverDocumentMasked && <Personal id={p.id} field="receiver" masked={p.otherReceiverDocumentMasked} />}</dd></>}
          {p.note && <><dt>{t('hr.common.notes')}</dt><dd>{p.note}</dd></>}
          {p.cancelledAt && <><dt>{t('park.list.cancelledBy')}</dt><dd>{p.cancelledByName} · <At value={p.cancelledAt} /></dd><dt>{t('park.reason')}</dt><dd>{p.cancelReason}</dd></>}
        </dl>
      )}
      <div><h3 className="detail-h3" style={{ marginTop: 0 }}>{t('park.photo.label')}</h3><RequestPhotos door="requests" request={{ ...p, canCorrect: mayCorrect }} photos={data.photos} /></div>
      <div><h3 className="detail-h3" style={{ marginTop: 0 }}>{t('park.log.title')}</h3><Log events={data.events} /></div>
    </section>
  )
}

function Log({ events }: { events: RequestEventDto[] }) {
  const { t } = useTranslation()
  const shown = (field: string, value: string | null) => value == null ? t('park.log.empty') : field === 'documentKind' ? t(`park.document.${value}`) : value
  return (
    <ol className="parking-log">
      {events.map((e, i) => (
        <li key={i}>
          <strong>{t(`park.log.${e.kind}`)}</strong> · {e.byName} · <At value={e.at} />
          {e.changes.map((x) => <p key={x.field}>{t(`park.field.${x.field}`)}: <bdi>{shown(x.field, x.before)}</bdi> ← <bdi>{shown(x.field, x.after)}</bdi></p>)}
          {e.reason && <p className="muted">{t('park.reason')}: {e.reason}</p>}
        </li>
      ))}
    </ol>
  )
}
