import { useState, type FormEvent, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Pencil, UserRound } from 'lucide-react'
import { apiError, hrApi, type MyFileDto, type ProfileDto } from '../../lib/hr'
import { auth } from '../../lib/auth'
import { useToast } from '../../components/toast'
import { LabeledInput, LabeledTextarea } from '../../components/ui/labeled-input'
import { money } from '../../lib/hrTime'
import { day } from '../../lib/hrHooks'
import LocationPunch from './LocationPunch'

/* «بياناتي» and the punch from the employee's own device: on the home page in short, in self-service in full. */

const MY_FILE = ['hr', 'me', 'file'] as const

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
        <div className="field--wide"><LocationPunch /></div>
        <WorkFacts mine={mine.data} short />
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
        {/* First: on a phone this is what the page is opened for. */}
        <div style={{ marginBottom: '1.25rem' }}><LocationPunch /></div>
        <div className="form-grid">
          <WorkFacts mine={m} />
          <Item label={t('hr.file.grade')}>{name(p.gradeId)}</Item>
          <Item label={t('hr.file.appointmentType')}>{name(p.appointmentTypeId)}</Item>
        </div>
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
        {auth.hasPermission('SelfService.Create') && <ContactEditor profile={p} />}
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

/** The employee's own mobile and address (authority meeting 28/12). The bank account stays with HR. */
function ContactEditor({ profile }: { profile: ProfileDto }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const [open, setOpen] = useState(false)
  const [mobile, setMobile] = useState('')
  const [address, setAddress] = useState(profile.address ?? '')
  const [busy, setBusy] = useState(false)

  async function save(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      // An empty mobile box keeps the number on file: it is shown masked and never sent back.
      await hrApi.saveMyContact({ mobile: mobile.trim() || null, address: address.trim() || null, rowVersion: profile.rowVersion })
      toast.success(t('hr.common.saved'))
      setOpen(false); setMobile('')
      await qc.invalidateQueries({ queryKey: MY_FILE })
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) } finally { setBusy(false) }
  }

  if (!open) return (
    <div className="form-actions">
      <button type="button" className="btn btn-ghost btn-sm" onClick={() => { setAddress(profile.address ?? ''); setOpen(true) }}>
        <Pencil size={14} aria-hidden /> {t('hrt.me.editContact')}
      </button>
    </div>
  )
  return (
    <form className="form-grid" onSubmit={save} style={{ marginTop: '.75rem' }}>
      <LabeledInput label={t('hr.file.mobile')} dir="ltr" inputMode="tel" maxLength={32} value={mobile}
        onChange={(e) => setMobile(e.target.value)} hint={t('hrt.me.mobileKeep')} />
      <LabeledTextarea label={t('hr.file.address')} maxLength={500} value={address} onChange={(e) => setAddress(e.target.value)}
        containerClassName="field--wide" />
      <div className="form-actions">
        <button className="btn btn-primary" disabled={busy}>{t('hr.common.save')}</button>
        <button type="button" className="btn btn-ghost" onClick={() => setOpen(false)}>{t('hr.common.cancel')}</button>
      </div>
    </form>
  )
}
