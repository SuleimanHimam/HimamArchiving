import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router-dom'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Ban, ClipboardPen } from 'lucide-react'
import { auth } from '../../lib/auth'
import { useAct } from '../../lib/financeHooks'
import { day } from '../../lib/hrHooks'
import { parking, type BookingDto, type BookingStatus } from '../../lib/parking'
import { LabeledInput } from '../../components/ui/labeled-input'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { Folders, Pager } from '../supply/supplyShared'
import { At } from '../finance/financeShared'
import { Plate } from '../taxi/taxiShared'
import { SiteSelect } from '../taxi/PermitsPage'

type Folder = 'waiting' | 'received' | 'cancelled'
const PILL: Record<BookingStatus, string> = { Waiting: 's-new', Received: 's-inprogress', Cancelled: 's-archived' }

/** طلبات الحجز المسبق: what travellers booked on the website. The attendant takes the car in from its booking; the supervisor cancels one. */
export default function BookingsPage() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const { prompt } = useConfirmDialog()
  const { busy, act } = useAct()
  const [folder, setFolder] = useState<Folder>('waiting')
  const [search, setSearch] = useState('')
  const [site, setSite] = useState<number | undefined>()
  const [page, setPage] = useState(1)
  const { data, isLoading, isError } = useQuery({
    queryKey: ['parking', 'bookings', folder, search, site, page],
    queryFn: () => parking.bookings({ folder, search: search || undefined, siteId: site, page, pageSize: 25 }),
    placeholderData: keepPreviousData,
  })
  const to = <T,>(set: (v: T) => void) => (v: T) => { set(v); setPage(1) }
  const receives = auth.hasPermission('ParkingIntake.Create')

  async function cancel(b: BookingDto) {
    const reason = await prompt({ title: `${t('park.booking.cancel')}: ${b.number}`, label: t('park.reason'), required: t('park.reasonRequired'), confirmText: t('park.booking.cancel') })
    if (reason !== null) await act(() => parking.cancelBooking(b.id, reason), () => t('park.booking.cancelled', { number: b.number }))
  }

  return (
    <div>
      <PageHead title={t('park.booking.title')} />
      <Folders value={folder} onChange={to(setFolder)} items={(['waiting', 'received', 'cancelled'] as const).map((key) => (
        { key, label: t(`park.booking.folder.${key}`), count: data?.counts[key] }))} />
      <section className="doc-card">
        <div className="sup-toolbar">
          <LabeledInput label={t('park.booking.search')} value={search} maxLength={60} autoComplete="off" containerClassName="grow" onChange={(e) => to(setSearch)(e.target.value)} />
          {auth.hasPermission('FinShifts.View') && <SiteSelect value={site} onChange={to(setSite)} />}
        </div>
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('park.booking.number')}</th><th>{t('park.booking.departure')}</th><th>{t('park.booking.return')}</th><th>{t('park.driver')}</th><th>{t('park.mobile')}</th>
                <th>{t('park.plate')}</th><th>{t('park.vehicleType')}</th><th>{t('park.lot')}</th><th>{t('hr.common.status')}</th><th>{t('hr.common.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={10} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={10} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data?.page.items.length === 0 && <tr><td colSpan={10} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {data?.page.items.map((b) => (
                <tr key={b.id}>
                  <td><Plate value={b.number} /></td><td className="whitespace-nowrap">{day(b.departureDate)}</td><td className="whitespace-nowrap">{day(b.returnDate)}</td><td>{b.driverName}</td><td><Plate value={b.mobileMasked} /></td>
                  <td><Plate value={b.plateNumber} /></td><td>{b.vehicleType}</td><td>{b.siteName} · {b.lotName}</td>
                  <td><span className={`status-pill ${PILL[b.status]}`}>{t(`park.booking.status.${b.status}`)}</span></td>
                  <td>
                    {b.requestNumber && <Plate value={b.requestNumber} />}
                    {b.status === 'Cancelled' && <span className="muted">{b.cancelReason} · {b.closedByName}{b.closedAt && <> · <At value={b.closedAt} /></>}</span>}
                    {b.status === 'Waiting' && (
                      <div className="row-actions">
                        {receives && <button type="button" className="btn btn-ghost btn-sm" onClick={() => navigate(`/app/parking-intake?booking=${b.id}`)}><ClipboardPen size={14} aria-hidden /> {t('park.booking.receive')}</button>}
                        {b.canCancel && <button type="button" className="btn btn-ghost btn-sm" disabled={busy} onClick={() => void cancel(b)}><Ban size={14} aria-hidden /> {t('park.booking.cancel')}</button>}
                      </div>
                    )}
                  </td>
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
