import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { FileSpreadsheet, Printer } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError, type Paged } from '../../lib/hr'
import { todayHebron } from '../../lib/hrtUtils'
import { openFile } from '../../lib/openFile'
import { parking, type ParkingReport, type ParkingReportQuery, type ParkingRequestDto, type ParkingTotal } from '../../lib/parking'
import { blobError, printPdf } from '../../lib/printPdf'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '../../components/ui/tabs'
import { useToast } from '../../components/toast'
import { PageHead } from '../hr/hrShared'
import { Pager } from '../supply/supplyShared'
import { At } from '../finance/financeShared'
import { Plate } from '../taxi/taxiShared'
import { SiteSelect } from '../taxi/PermitsPage'
import { ParkingStatusPill } from './parkingShared'

const REPORTS = ['requests', 'summary', 'movements', 'present'] as const

/** تقارير المبيت: every request, its totals, what was done to requests, and the cars inside now. */
export default function ParkingReportsPage() {
  const { t, i18n } = useTranslation()
  const [q, setQ] = useState<ParkingReportQuery>({ from: `${todayHebron().slice(0, 8)}01`, to: todayHebron() })
  const [report, setReport] = useState<ParkingReport>('requests')
  const { status, ...rest } = q
  const asked = report === 'requests' ? { ...rest, status } : report === 'present' ? { siteId: q.siteId } : rest
  const key = JSON.stringify(asked)
  return (
    <div>
      <PageHead title={t('park.report.title')} />
      <div className="sup-toolbar">
        {report !== 'present' && <>
          <LabeledInput label={t('sup.rep.from')} type="date" dir="ltr" value={q.from} onChange={(e) => setQ({ ...q, from: e.target.value })} />
          <LabeledInput label={t('sup.rep.to')} type="date" dir="ltr" value={q.to} onChange={(e) => setQ({ ...q, to: e.target.value })} />
        </>}
        {report === 'requests' && (
          <LabeledSelect label={t('hr.common.status')} value={status ?? ''} onChange={(e) => setQ({ ...q, status: e.target.value || undefined })}>
            <option value="">{t('hr.common.all')}</option>{(['New', 'Waiting', 'Cancelled'] as const).map((s) => <option key={s} value={s}>{t(`park.status.${s}`)}</option>)}
          </LabeledSelect>
        )}
        {auth.hasPermission('FinShifts.View') && <SiteSelect value={q.siteId} onChange={(siteId) => setQ({ ...q, siteId })} />}
      </div>
      <Tabs value={report} onValueChange={(v) => setReport(v as ParkingReport)} dir={i18n.language === 'ar' ? 'rtl' : 'ltr'}>
        <TabsList>{REPORTS.map((k) => <TabsTrigger key={k} value={k}>{t(`park.report.${k}`)}</TabsTrigger>)}</TabsList>
        <TabsContent value="requests"><Cars key={key} report="requests" query={asked} /></TabsContent>
        <TabsContent value="summary"><Summary query={asked} /></TabsContent>
        <TabsContent value="movements"><Movements key={key} query={asked} /></TabsContent>
        <TabsContent value="present"><Cars key={key} report="present" query={asked} /></TabsContent>
      </Tabs>
    </div>
  )
}

function Files({ report, query }: { report: ParkingReport; query: ParkingReportQuery }) {
  const { t } = useTranslation()
  const toast = useToast()
  const [busy, setBusy] = useState(false)
  async function make(format: 'pdf' | 'xlsx') {
    setBusy(true)
    try {
      const file = await parking.reportFile(report, format, query)
      if (format === 'pdf') printPdf(file)
      else openFile(file, `parking-${report}-${todayHebron()}.xlsx`)
    } catch (err) { toast.error(await blobError(err, t('hrt.print.failed'))) }
    finally { setBusy(false) }
  }
  return (
    <div className="row-actions" style={{ justifyContent: 'flex-end', marginBottom: '.75rem' }}>
      <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => void make('pdf')}><Printer size={15} aria-hidden /> {t('sup.common.print')}</button>
      <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => void make('xlsx')}><FileSpreadsheet size={15} aria-hidden /> {t('sup.common.excel')}</button>
    </div>
  )
}

/** Nothing to show yet, and why. */
function State({ q }: { q: { isLoading: boolean; isError: boolean; error: unknown } }) {
  const { t } = useTranslation()
  if (q.isLoading) return <p className="muted">{t('hr.common.loading')}</p>
  return q.isError ? <p role="alert" className="taxi-warning">{apiError(q.error, t('hr.common.loadFailed'))}</p> : null
}

function Cars({ report, query }: { report: 'requests' | 'present'; query: ParkingReportQuery }) {
  const { t } = useTranslation()
  const [page, setPage] = useState(1)
  const q = useQuery<Paged<ParkingRequestDto>>({ queryKey: ['parking', 'report', report, query, page], queryFn: () => parking.reportCars(report, query, page), placeholderData: keepPreviousData })
  return (
    <section className="doc-card">
      <Files report={report} query={query} />
      <State q={q} />
      {q.data && (
        <>
          <p>{t('park.report.count')}: <strong>{q.data.totalCount}</strong></p>
          <div className="table-scroll">
            <table className="reg-table fin-table">
              <thead>
                <tr>
                  <th>{t('park.number')}</th><th>{t('park.receivedAt')}</th><th>{t('fin.common.site')}</th><th>{t('park.lot')}</th><th>{t('park.parkedBy')}</th><th>{t('park.driver')}</th>
                  <th>{t('park.mobile')}</th><th>{t('park.personal.document')}</th><th>{t('park.vehicleType')}</th><th>{t('park.plate')}</th><th>{t('park.keyTag')}</th><th>{t('hr.common.status')}</th>
                </tr>
              </thead>
              <tbody>
                {q.data.items.length === 0 && <tr><td colSpan={12} className="reg-empty">{t('hr.common.empty')}</td></tr>}
                {q.data.items.map((p) => (
                  <tr key={p.id}>
                    <td><Plate value={p.number} /></td><td><At value={p.receivedAt} /></td><td>{p.siteName}</td><td>{p.lotName}</td><td>{p.parkedByName}</td><td>{p.driverName}</td>
                    <td><Plate value={p.mobileMasked} /></td><td><Plate value={p.documentMasked} /></td><td>{p.vehicleType}</td><td><Plate value={p.plateNumber} /></td><td><Plate value={p.keyTag} /></td>
                    <td><ParkingStatusPill status={p.status} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <Pager page={page} totalPages={q.data.totalPages} onPage={setPage} />
        </>
      )}
    </section>
  )
}

function Summary({ query }: { query: ParkingReportQuery }) {
  const { t } = useTranslation()
  const q = useQuery({ queryKey: ['parking', 'report', 'summary', query], queryFn: () => parking.reportSummary(query) })
  const s = q.data
  return (
    <section className="doc-card">
      <Files report="summary" query={query} />
      <State q={q} />
      {s && (
        <>
          <p>{t('park.report.standing')}: <strong>{s.count}</strong></p>
          <div className="sup-grid2">
            <Totals title={t('hr.common.status')} rows={s.byStatus} name={(k) => t(`park.status.${k}`)} />
            <Totals title={t('park.lot')} rows={s.byLot} />
            <Totals title={t('park.parkedBy')} rows={s.byParkedBy} />
            <Totals title={t('park.vehicleType')} rows={s.byVehicleType} />
            <Totals title={t('taxi.report.day')} rows={s.byDay} name={(k) => <span dir="ltr">{k}</span>} />
          </div>
        </>
      )}
    </section>
  )
}

function Totals({ title, rows, name = (k) => k }: { title: string; rows: ParkingTotal[]; name?: (key: string) => React.ReactNode }) {
  const { t } = useTranslation()
  return (
    <div className="sup-card">
      <table className="reg-table fin-table">
        <thead><tr><th>{title}</th><th className="num">{t('park.report.cars')}</th></tr></thead>
        <tbody>
          {rows.length === 0 && <tr><td colSpan={2} className="reg-empty">{t('hr.common.empty')}</td></tr>}
          {rows.map((r, i) => <tr key={i}><td>{name(r.key)}</td><td className="num">{r.count}</td></tr>)}
        </tbody>
      </table>
    </div>
  )
}

function Movements({ query }: { query: ParkingReportQuery }) {
  const { t } = useTranslation()
  const [page, setPage] = useState(1)
  const q = useQuery({ queryKey: ['parking', 'report', 'movements', query, page], queryFn: () => parking.reportMovements(query, page), placeholderData: keepPreviousData })
  return (
    <section className="doc-card">
      <Files report="movements" query={query} />
      <State q={q} />
      {q.data && (
        <>
          <div className="table-scroll">
            <table className="reg-table fin-table">
              <thead>
                <tr>
                  <th>{t('park.report.at')}</th><th>{t('park.number')}</th><th>{t('fin.common.site')}</th><th>{t('park.plate')}</th><th>{t('park.driver')}</th>
                  <th>{t('park.report.act')}</th><th>{t('park.report.by')}</th><th>{t('park.reason')}</th>
                </tr>
              </thead>
              <tbody>
                {q.data.items.length === 0 && <tr><td colSpan={8} className="reg-empty">{t('hr.common.empty')}</td></tr>}
                {q.data.items.map((m) => (
                  <tr key={m.id}>
                    <td><At value={m.at} /></td><td><Plate value={m.requestNumber} /></td><td>{m.siteName}</td><td><Plate value={m.plateNumber} /></td><td>{m.driverName}</td>
                    <td>{t(`park.log.${m.kind}`)}</td><td>{m.byName}</td><td>{m.reason ?? '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <Pager page={page} totalPages={q.data.totalPages} onPage={setPage} />
        </>
      )}
    </section>
  )
}
