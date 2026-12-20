import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { FileSpreadsheet, Printer } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError } from '../../lib/hr'
import { todayHebron } from '../../lib/hrtUtils'
import { openFile } from '../../lib/openFile'
import { blobError, printPdf } from '../../lib/printPdf'
import { taxi, type PermitTotal, type ReportPeriod, type TaxiReport } from '../../lib/taxi'
import { LabeledInput } from '../../components/ui/labeled-input'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '../../components/ui/tabs'
import { useToast } from '../../components/toast'
import { PageHead } from '../hr/hrShared'
import { Pager } from '../supply/supplyShared'
import { At, Shekels } from '../finance/financeShared'
import { Passengers, SiteSelect } from './PermitsPage'
import { PermitStatusPill, Plate } from './taxiShared'

/** تقارير العمومي: the tickets, the comprehensive report and the differences at the gate, for one period and site. */
export default function TaxiReportsPage() {
  const { t, i18n } = useTranslation()
  const [period, setPeriod] = useState<ReportPeriod>({ from: `${todayHebron().slice(0, 8)}01`, to: todayHebron() })
  return (
    <div>
      <PageHead title={t('taxi.report.title')} />
      <div className="sup-toolbar">
        <LabeledInput label={t('sup.rep.from')} type="date" dir="ltr" value={period.from} onChange={(e) => setPeriod({ ...period, from: e.target.value })} />
        <LabeledInput label={t('sup.rep.to')} type="date" dir="ltr" value={period.to} onChange={(e) => setPeriod({ ...period, to: e.target.value })} />
        {auth.hasPermission('FinShifts.View') && <SiteSelect value={period.siteId} onChange={(siteId) => setPeriod({ ...period, siteId })} />}
      </div>
      <Tabs defaultValue="tickets" dir={i18n.language === 'ar' ? 'rtl' : 'ltr'}>
        <TabsList>{(['tickets', 'summary', 'gate'] as const).map((k) => <TabsTrigger key={k} value={k}>{t(`taxi.report.${k}`)}</TabsTrigger>)}</TabsList>
        <TabsContent value="tickets"><Tickets key={JSON.stringify(period)} period={period} /></TabsContent>
        <TabsContent value="summary"><Summary period={period} /></TabsContent>
        <TabsContent value="gate"><GateIssues period={period} /></TabsContent>
      </Tabs>
    </div>
  )
}

function Files({ report, period }: { report: TaxiReport; period: ReportPeriod }) {
  const { t } = useTranslation()
  const toast = useToast()
  const [busy, setBusy] = useState(false)
  async function make(format: 'pdf' | 'xlsx') {
    setBusy(true)
    try {
      const file = await taxi.reportFile(report, format, period)
      if (format === 'pdf') printPdf(file)
      else openFile(file, `taxi-${report}-${period.to}.xlsx`)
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

function Tickets({ period }: { period: ReportPeriod }) {
  const { t } = useTranslation()
  const [page, setPage] = useState(1)
  const q = useQuery({ queryKey: ['taxi', 'report', 'tickets', period, page], queryFn: () => taxi.tickets(period, page), placeholderData: keepPreviousData })
  return (
    <section className="doc-card">
      <Files report="tickets" period={period} />
      <State q={q} />
      {q.data && (
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('fin.receipt.number')}</th><th>{t('fin.receipt.issuedAt')}</th><th>{t('fin.common.site')}</th><th>{t('taxi.driver')}</th><th>{t('taxi.driverPermit')}</th><th>{t('taxi.plate')}</th>
                <th>{t('taxi.kind')}</th><th>{t('taxi.movementLabel')}</th><th className="num">{t('taxi.passengers')}</th><th className="num">{t('fin.receipt.amount')}</th><th>{t('hr.common.status')}</th>
              </tr>
            </thead>
            <tbody>
              {q.data.items.length === 0 && <tr><td colSpan={11} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {q.data.items.map((p) => (
                <tr key={p.id}>
                  <td><Plate value={p.number} /></td><td><At value={p.issuedAt} /></td><td>{p.siteName}</td><td>{p.driverName}</td><td><Plate value={p.driverPermitNumber} /></td><td><Plate value={p.plateNumber} /></td>
                  <td>{t(`taxi.kindName.${p.kind}`)}</td><td>{t(`taxi.movement.${p.movement}`)}</td><td className="num"><Passengers permit={p} /></td><td className="num"><Shekels value={p.amount} /></td>
                  <td><PermitStatusPill status={p.status} late={p.isLate} /></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {q.data && <Pager page={page} totalPages={q.data.totalPages} onPage={setPage} />}
    </section>
  )
}

function Summary({ period }: { period: ReportPeriod }) {
  const { t } = useTranslation()
  const q = useQuery({ queryKey: ['taxi', 'report', 'summary', period], queryFn: () => taxi.summary(period) })
  const s = q.data
  return (
    <section className="doc-card">
      <Files report="summary" period={period} />
      <State q={q} />
      {s && (
        <>
          <p>{t('taxi.report.count')}: <strong>{s.count}</strong> · {t('taxi.report.amount')}: <strong><Shekels value={s.amount} /></strong></p>
          {s.ownLeftOut && <p className="muted" role="note">{t('taxi.report.ownLeftOut')}</p>}
          <div className="sup-grid2">
            <Totals title={t('hr.common.status')} rows={s.byStatus} name={(k) => t(`taxi.status.${k}`)} />
            <Totals title={t('taxi.kind')} rows={s.byKind} name={(k) => t(`taxi.kindName.${k}`)} />
            <Totals title={t('taxi.movementLabel')} rows={s.byMovement} name={(k) => t(`taxi.movement.${k}`)} />
            <Totals title={t('taxi.report.day')} rows={s.byDay} name={(k) => <span dir="ltr">{k}</span>} />
          </div>
        </>
      )}
    </section>
  )
}

function Totals({ title, rows, name }: { title: string; rows: PermitTotal[]; name: (key: string) => React.ReactNode }) {
  const { t } = useTranslation()
  return (
    <div className="sup-card">
      <table className="reg-table fin-table">
        <thead><tr><th>{title}</th><th className="num">{t('taxi.report.count')}</th><th className="num">{t('fin.receipt.amount')}</th></tr></thead>
        <tbody>
          {rows.length === 0 && <tr><td colSpan={3} className="reg-empty">{t('hr.common.empty')}</td></tr>}
          {rows.map((r) => <tr key={r.key}><td>{name(r.key)}</td><td className="num">{r.count}</td><td className="num"><Shekels value={r.amount} /></td></tr>)}
        </tbody>
      </table>
    </div>
  )
}

function GateIssues({ period }: { period: ReportPeriod }) {
  const { t } = useTranslation()
  const q = useQuery({ queryKey: ['taxi', 'report', 'gate', period], queryFn: () => taxi.gateIssues(period) })
  return (
    <section className="doc-card">
      <Files report="gate" period={period} />
      <State q={q} />
      {q.data && (
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('taxi.report.issue')}</th><th>{t('fin.receipt.number')}</th><th>{t('fin.receipt.issuedAt')}</th><th>{t('fin.common.site')}</th><th>{t('taxi.driver')}</th><th>{t('taxi.plate')}</th>
                <th className="num">{t('taxi.passengers')}</th><th className="num">{t('taxi.gate.count')}</th><th>{t('fin.receipt.voidReason')}</th>
              </tr>
            </thead>
            <tbody>
              {q.data.length === 0 && <tr><td colSpan={9} className="reg-empty">{t('taxi.report.noIssues')}</td></tr>}
              {q.data.map(({ issue, permit: p }) => (
                <tr key={p.id}>
                  <td>{t(`taxi.report.issues.${issue}`)}</td><td><Plate value={p.number} /></td><td><At value={p.issuedAt} /></td><td>{p.siteName}</td><td>{p.driverName}</td><td><Plate value={p.plateNumber} /></td>
                  <td className="num">{p.passengerCount}</td><td className="num">{p.gatePassengerCount ?? '—'}</td><td>{p.cancelReason ?? '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  )
}
