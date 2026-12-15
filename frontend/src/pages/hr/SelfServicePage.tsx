import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Plus } from 'lucide-react'
import { hrTime, money, type LeaveRequestDto } from '../../lib/hrTime'
import CustodyTable from '../supply/CustodyTable'
import MyEmailsCard from '../../components/MyEmailsCard'
import { PageHead } from './hrShared'
import MyMonth from './MyMonth'
import PunchCorrections from './PunchCorrections'
import { MyFileSection } from './MyWork'
import { thisMonth } from '../../lib/hrtUtils'
import { BalanceTable, LeaveForm, LeaveTable, MonthDepartures } from './LeavePage'
import { PayslipView } from './PayrollPage'
import { day } from '../../lib/hrHooks'
import { auth } from '../../lib/auth'
import { supply } from '../../lib/supply'
import { CountStatusPill, RequestStatusPill } from '../supply/supplyShared'
import { focusParam } from '../../lib/notificationRoutes'

/** الخدمة الذاتية (image 03): my balances, my requests, my attendance, my payslips and entitlement balance. */
export default function SelfServicePage() {
  const { t } = useTranslation()
  const qc = useQueryClient()
  const year = new Date().getFullYear()
  const [form, setForm] = useState<LeaveRequestDto | 'new' | null>(null)
  const [month, setMonth] = useState(thisMonth())
  const [openSlip, setOpenSlip] = useState<number | null>(null)
  const focusId = focusParam(useSearchParams()[0], 'leave')

  const balances = useQuery({ queryKey: ['hr', 'me', 'balances', year], queryFn: () => hrTime.myBalances(year), retry: false })
  // The balances call answers 400 when the login has no employee record; everything else waits for it.
  const linked = balances.isSuccess
  const leaves = useQuery({ queryKey: ['hr', 'me', 'leaves'], queryFn: hrTime.myLeaves, enabled: linked })
  const attendance = useQuery({ queryKey: ['hr', 'me', 'attendance', month], queryFn: () => hrTime.myAttendance(month.year, month.month), retry: false, enabled: linked })
  const slips = useQuery({ queryKey: ['hr', 'me', 'payslips'], queryFn: hrTime.myPayslips, enabled: linked })
  const ent = useQuery({ queryKey: ['hr', 'me', 'entitlements'], queryFn: hrTime.myEntitlements, retry: false, enabled: linked })
  const supplies = useQuery({ queryKey: ['supply', 'requests', 'me'], queryFn: () => supply.requests({ mine: true, page: 1, pageSize: 10 }),
    enabled: linked && auth.hasPermission('SupplyRequests.Create') })
  // Counts whose committee I sit on, until they close: the only way in for someone without the counts section.
  const counts = useQuery({ queryKey: ['supply', 'counts'], queryFn: supply.counts, enabled: linked && auth.hasPermission('SupplyRequests.Create') })
    .data?.filter((c) => c.isCommitteeMember && (c.status === 'Counting' || c.status === 'Reconciled')) ?? []
  const refresh = () => qc.invalidateQueries({ queryKey: ['hr', 'me'] })

  if (balances.isLoading) return <div><PageHead title={t('hrt.self.title')} /><p className="muted">{t('hr.common.loading')}</p></div>
  if (balances.isError)
    return <div><PageHead title={t('hrt.self.title')} /><section className="doc-card"><p className="muted">{t('hrt.self.notLinked')}</p></section></div>

  return (
    <div>
      <PageHead title={t('hrt.self.title')}>
        {!form && <button className="btn btn-primary" onClick={() => setForm('new')}><Plus size={15} aria-hidden /> {t('hrt.leave.new')}</button>}
      </PageHead>

      {form && (
        <LeaveForm key={form === 'new' ? 'new' : form.id} existing={form === 'new' ? null : form} mine={leaves.data}
          onDone={async () => { setForm(null); await refresh() }} onCancel={() => setForm(null)} />
      )}

      {counts.length > 0 && (
        <section className="doc-card">
          <h3 className="detail-h3">{t('hrt.self.counts')}</h3>
          <div className="table-scroll">
            <table className="reg-table">
              <thead><tr><th>{t('sup.count.number')}</th><th>{t('sup.count.name')}</th><th>{t('sup.doc.date')}</th><th>{t('hr.common.status')}</th></tr></thead>
              <tbody>
                {counts.map((c) => (
                  <tr key={c.id} className="reg-row">
                    <td><Link to={`/app/supply-counts/${c.id}`} className="mono" dir="ltr">{c.number}</Link></td>
                    <td>{c.name}</td><td dir="ltr">{day(c.plannedDate)}</td><td><CountStatusPill status={c.status} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}

      <MyFileSection />

      <section className="doc-card">
        <h3 className="detail-h3">{t('hrt.self.balances', { year })}</h3>
        <BalanceTable rows={balances.data} loading={balances.isLoading} />
        <MonthDepartures employeeId="me" />
      </section>

      <section className="doc-card">
        <h3 className="detail-h3">{t('hrt.self.requests')}</h3>
        <LeaveTable rows={leaves.data} loading={leaves.isLoading} failed={leaves.isError} mine focusId={focusId} onEdit={(r) => setForm(r)} onChanged={refresh} />
      </section>

      {supplies.data && supplies.data.items.length > 0 && (
        <section className="doc-card">
          <h3 className="detail-h3">{t('hrt.self.supplies')}</h3>
          <div className="table-scroll">
            <table className="reg-table">
              <thead><tr><th>{t('sup.req.number')}</th><th>{t('sup.req.items')}</th><th>{t('sup.doc.date')}</th><th>{t('hr.common.status')}</th></tr></thead>
              <tbody>
                {supplies.data.items.map((r) => (
                  <tr key={r.id} className="reg-row">
                    <td><Link to={`/app/supply-requests?open=${r.id}`} className="mono" dir="ltr">{r.number ?? t('sup.doc.draft')}</Link></td>
                    <td>{r.lines.map((l) => l.itemName).join('، ')}</td><td dir="ltr">{day(r.createdAt)}</td><td><RequestStatusPill status={r.status} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {supplies.data.totalCount > supplies.data.items.length && <Link to="/app/supply-requests">{t('hrt.self.allSupplies')}</Link>}
        </section>
      )}

      <MyEmailsCard />

      <section className="doc-card">
        <h3 className="detail-h3">{t('hrt.self.attendance')}</h3>
        <MyMonth month={month} onMonth={setMonth} days={attendance.data} leaves={leaves.data} />
      </section>

      <PunchCorrections />

      <section className="doc-card">
        <h3 className="detail-h3">{t('sup.common.myCustody')}</h3>
        <CustodyTable employeeId="me" />
      </section>

      <section className="doc-card">
        <h3 className="detail-h3">{t('hrt.self.payslips')}</h3>
        {ent.data && <p>{t('hrt.pay.entitlementBalance')}: <strong dir="ltr">{money(ent.data.balance)}</strong> ₪</p>}
        <div className="table-scroll">
          <table className="reg-table">
            <thead><tr><th>{t('hrt.common.month')}</th><th>{t('hrt.pay.net')}</th><th>{t('hrt.pay.paid')}</th><th>{t('hrt.pay.carried')}</th><th aria-label={t('hr.common.actions')} /></tr></thead>
            <tbody>
              {slips.data?.length === 0 && <tr><td colSpan={5} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {slips.data?.map((s) => (
                <tr key={s.periodId} className="reg-row">
                  <td dir="ltr">{s.year}-{String(s.month).padStart(2, '0')}</td><td dir="ltr">{money(s.net)}</td>
                  <td dir="ltr">{money(s.paid)}</td><td dir="ltr">{money(s.carried)}</td>
                  <td><button className="btn btn-ghost btn-sm" onClick={() => setOpenSlip(openSlip === s.periodId ? null : s.periodId)}>{t('hrt.pay.payslip')}</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {openSlip && slips.data?.find((s) => s.periodId === openSlip) && <PayslipView slip={slips.data.find((s) => s.periodId === openSlip)!} />}
      </section>
    </div>
  )
}
