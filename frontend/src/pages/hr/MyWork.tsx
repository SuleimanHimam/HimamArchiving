import { useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Fingerprint, MapPin, UserRound } from 'lucide-react'
import { apiError, hrApi, type MyFileDto } from '../../lib/hr'
import { hrTime, money, punchTime } from '../../lib/hrTime'
import { currentFix, FixError, locationBlocked, deviceId } from '../../lib/geo'
import { day } from '../../lib/hrHooks'
import { useToast } from '../../components/toast'

/* «بياناتي» and the punch from the employee's own device: on the home page in short, in self-service in full. */

const MY_FILE = ['hr', 'me', 'file'] as const
const MY_PUNCH = ['hr', 'me', 'punch'] as const

const useMyFile = (enabled = true) =>
  useQuery({ queryKey: MY_FILE, queryFn: hrApi.myFile, retry: false, enabled })

function Item({ label, children }: { label: string; children: ReactNode }) {
  return <div className="detail-field"><span className="muted">{label}</span><div>{children ?? '—'}</div></div>
}

/** Where the employee works, whom they report to, and the punch. Nothing for a login without an employee record. */
export function MyWorkStrip() {
  const { t } = useTranslation()
  const mine = useMyFile()
  if (!mine.data) return null
  const e = mine.data.file.employee
  return (
    <div className="dash-panel">
      <div className="dash-panel__head">
        <span className="dash-panel__title"><UserRound size={15} aria-hidden /> {t('hrt.me.title')}</span>
        <Link to="/app/me" className="dash-backup__link">{t('hrt.me.all')}</Link>
      </div>
      <div className="form-grid" style={{ padding: '14px 18px' }}>
        <WorkFacts mine={mine.data} short />
        <div className="field--wide"><LocationPunch /></div>
      </div>
      {e.status !== 'Active' && <p className="dash-panel__hint">{t(`hr.employeeStatus.${e.status}`)}</p>}
    </div>
  )
}

function WorkFacts({ mine, short }: { mine: MyFileDto; short?: boolean }) {
  const { t } = useTranslation()
  const e = mine.file.employee
  const site = e.secondedSiteName ? t('hr.file.seconded', { site: e.secondedSiteName, until: e.secondedUntil, home: e.siteName ?? '—' }) : e.siteName
  return (
    <>
      <Item label={t('hr.employees.unit')}>{e.orgUnitName}</Item>
      <Item label={t('hr.employees.site')}>{site}</Item>
      <Item label={t('hrt.org.directManager')}>{mine.directManagerName ?? t('hrt.org.noManagerFound')}</Item>
      <Item label={t('hr.employees.jobTitle')}>{e.jobTitle}</Item>
      {!short && (
        <>
          <Item label={t('hr.employees.number')}>{e.employeeNumber}</Item>
          <Item label={t('hr.employees.category')}>{t(`hr.category.${e.category}`)}</Item>
          <Item label={t('hr.file.seat')}>{mine.seatTitle}</Item>
          {mine.actingSeats.length > 0 && <Item label={t('hr.file.acting')}>{mine.actingSeats.map((s) => <div key={s}>{s}</div>)}</Item>}
          <Item label={t('hr.employees.hireDate')}>{day(e.hireDate)}</Item>
          <Item label={t('hr.common.status')}>{t(`hr.employeeStatus.${e.status}`)}</Item>
        </>
      )}
    </>
  )
}

/** The punch from this device: the server decides, from where the device says it is, whether it is at the site. */
export function LocationPunch() {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const status = useQuery({ queryKey: MY_PUNCH, queryFn: hrTime.myPunch, retry: false })
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const s = status.data
  if (!s) return null
  if (!s.enabled) return <p className="muted" style={{ margin: 0 }}><Fingerprint size={14} aria-hidden /> {t('hrt.punch.off')}</p>

  const placed = s.sites.filter((x) => x.hasLocation)
  const blocked = locationBlocked()

  async function punch() {
    setBusy(true)
    setProblem(null)
    try {
      const fix = await currentFix()
      const done = await hrTime.punch({ latitude: fix.latitude, longitude: fix.longitude, accuracy: fix.accuracy, deviceId: deviceId() })
      toast.success(t('hrt.punch.done', { time: punchTime(done.at), site: done.siteName, meters: done.distanceMeters }))
      await qc.invalidateQueries({ queryKey: MY_PUNCH })
      await qc.invalidateQueries({ queryKey: ['hr', 'me', 'attendance'] })
    } catch (err) {
      // The server's own words say how far, or how rough the fix was.
      setProblem(err instanceof FixError ? t(`geo.${err.reason}`) : apiError(err, t('hrt.punch.failed')))
    } finally { setBusy(false) }
  }

  return (
    <div className="row-actions" style={{ flexWrap: 'wrap', alignItems: 'center', gap: '.75rem' }}>
      <button type="button" className="btn btn-primary" disabled={busy || placed.length === 0 || !!blocked} onClick={() => void punch()}>
        <Fingerprint size={16} aria-hidden /> {t(busy ? 'hrt.punch.locating' : 'hrt.punch.button')}
      </button>
      <span className="muted">
        {placed.length === 0
          ? t('hrt.punch.noPlace')
          : placed.map((x) => <span key={x.id}><MapPin size={13} aria-hidden /> {t('hrt.punch.within', { site: x.name, meters: x.radiusMeters })} </span>)}
      </span>
      <span className="muted field--wide" style={{ fontSize: '.8rem' }}>{t('hrt.punch.kept')}</span>
      {blocked && <p className="field--wide" role="alert" style={{ margin: 0, color: 'var(--seal)' }}>{t(`geo.${blocked}`)}</p>}
      {problem && <p className="field--wide" role="alert" style={{ margin: 0, color: 'var(--seal)' }}>{problem}</p>}
      <span className="muted field--wide">
        {s.today.length === 0
          ? t('hrt.punch.noneToday')
          : t('hrt.punch.today', { list: s.today.map((p) => `${punchTime(p.at)}${p.source === 'Mobile' ? '' : ` (${t(`hrt.source.${p.source}`, { defaultValue: p.source })})`}${p.rejected ? ` (${t('hrt.punch.rejected')})` : ''}`).join('، ') })}
      </span>
    </div>
  )
}

/** Self-service «بياناتي»: the whole file, read-only, with the pay as it stands today. */
export function MyFileSection() {
  const { t } = useTranslation()
  const mine = useMyFile()
  if (mine.isLoading) return <section className="doc-card"><p className="muted">{t('hr.common.loading')}</p></section>
  if (!mine.data) return null
  const m = mine.data
  const p = m.file.profile
  const name = (id: number | null) => (id == null ? null : m.lookupNames[String(id)] ?? null)

  return (
    <>
      <section className="doc-card">
        <h3 className="detail-h3">{t('hrt.me.title')}</h3>
        <div className="form-grid">
          <WorkFacts mine={m} />
          <Item label={t('hr.file.grade')}>{name(p.gradeId)}</Item>
          <Item label={t('hr.file.appointmentType')}>{name(p.appointmentTypeId)}</Item>
        </div>
        <div style={{ marginTop: '1rem' }}><LocationPunch /></div>
      </section>

      <section className="doc-card">
        <h3 className="detail-h3">{t('hrt.me.pay')}</h3>
        <p className="muted">{t('hrt.me.payHint')}</p>
        {m.pay.length === 0 ? <p className="reg-empty">{t('hrt.me.noPay')}</p> : (
          <div className="table-scroll">
            <table className="reg-table">
              <thead><tr><th>{t('hrt.pay.element')}</th><th>{t('hrt.pay.earning')}</th><th>{t('hrt.pay.deduction')}</th></tr></thead>
              <tbody>
                {m.pay.map((l) => (
                  <tr key={l.name} className="reg-row">
                    <td>{l.name}{l.percent != null && <span className="muted" dir="ltr"> ({l.percent}%)</span>}</td>
                    <td dir="ltr">{l.kind === 'Earning' ? money(l.amount) : ''}</td>
                    <td dir="ltr">{l.kind === 'Deduction' ? money(l.amount) : ''}</td>
                  </tr>
                ))}
                <tr>
                  <th>{t('hrt.pay.totals')}</th><th dir="ltr">{money(m.payGross)}</th><th dir="ltr">{money(m.payDeductions)}</th>
                </tr>
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="doc-card">
        <h3 className="detail-h3">{t('hrt.me.personal')}</h3>
        <div className="form-grid">
          <Item label={t('hr.file.birthDate')}>{day(p.birthDate)}</Item>
          <Item label={t('hr.file.maritalStatus')}>{name(p.maritalStatusId)}</Item>
          <Item label={t('hr.file.address')}>{p.address}</Item>
          <Item label={t('hr.file.nationalId')}><span dir="ltr">{p.nationalIdMasked ?? '—'}</span></Item>
          <Item label={t('hr.file.mobile')}><span dir="ltr">{p.mobileMasked ?? '—'}</span></Item>
          {m.file.bankAccounts.map((b) => (
            <Item key={b.id} label={t('hrt.me.bank', { bank: b.bankName })}><span dir="ltr">{b.accountMasked}</span></Item>
          ))}
        </div>
        <p className="muted">{t('hrt.me.correct')}</p>
        {m.file.family.length > 0 && (
          <>
            <h4 className="detail-h3">{t('hr.file.tabs.family')}</h4>
            <ul>{m.file.family.map((f) => <li key={f.id}>{f.fullName} · {name(f.relationshipId)}{f.birthDate ? ` · ${day(f.birthDate)}` : ''}</li>)}</ul>
          </>
        )}
        {m.file.qualifications.length > 0 && (
          <>
            <h4 className="detail-h3">{t('hr.file.tabs.qualifications')}</h4>
            <ul>{m.file.qualifications.map((q) => <li key={q.id}>{q.title} · {name(q.qualificationTypeId)}{q.institution ? ` · ${q.institution}` : ''}{q.year ? ` · ${q.year}` : ''}</li>)}</ul>
          </>
        )}
        {m.file.actions.length > 0 && (
          <>
            <h4 className="detail-h3">{t('hr.file.tabs.actions')}</h4>
            <ul>{m.file.actions.map((a) => <li key={a.id}><span dir="ltr">{a.number}</span> · {a.actionTypeName} · {day(a.effectiveDate)}</li>)}</ul>
          </>
        )}
      </section>
    </>
  )
}
