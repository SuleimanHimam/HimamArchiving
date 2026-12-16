import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Fingerprint, Undo2 } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError } from '../../lib/hr'
import { hrTime, PUNCH_KINDS, type PunchCorrectionDto, type PunchKind } from '../../lib/hrTime'
import { day } from '../../lib/hrHooks'
import { todayHebron } from '../../lib/hrtUtils'
import { canWithdraw } from '../../lib/withdraw'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { ApprovalTrail } from './hrShared'

const MINE = ['hr', 'me', 'corrections'] as const
const TONE: Record<string, string> = { Submitted: 's-onhold', Approved: 's-archived', Rejected: 's-overdue', Returned: 's-overdue' }

/** «تصحيح بصمة»: a punch one forgot, asked for with its reason; the direct manager decides. */
export default function PunchCorrections() {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const { prompt } = useConfirmDialog()
  const rows = useQuery({ queryKey: MINE, queryFn: hrTime.myCorrections, retry: false })
  const [form, setForm] = useState(false)
  const [open, setOpen] = useState<number | null>(null)
  const [f, setF] = useState({ date: todayHebron(), time: '', reason: '', kind: '' })
  const [busy, setBusy] = useState(false)
  const refresh = () => qc.invalidateQueries({ queryKey: ['hr', 'me'] })

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      const sent = await hrTime.askCorrection({ ...f, kind: (f.kind || null) as PunchKind | null })
      toast.success(t('hrt.fix.sent', { number: sent.requestNumber ?? '' }))
      setForm(false)
      setF({ date: todayHebron(), time: '', reason: '', kind: '' })
      await refresh()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  async function withdraw(r: PunchCorrectionDto) {
    const why = await prompt({ title: `${t('withdraw.title')}: ${r.requestNumber ?? ''}`, label: t('withdraw.reason'), required: t('withdraw.reasonRequired') })
    if (why === null) return
    try {
      await hrTime.withdrawCorrection(r.id, why)
      toast.success(t('withdraw.done'))
      await refresh()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  return (
    <section className="doc-card">
      <div className="row-actions" style={{ justifyContent: 'space-between' }}>
        <h3 className="detail-h3" style={{ margin: 0, border: 0, paddingTop: 0 }}>{t('hrt.fix.title')}</h3>
        {!form && auth.hasPermission('SelfService.Create') && (
          <button className="btn btn-ghost btn-sm" onClick={() => setForm(true)}><Fingerprint size={14} aria-hidden /> {t('hrt.fix.ask')}</button>
        )}
      </div>
      <p className="muted">{t('hrt.fix.hint')}</p>
      {form && (
        <form className="form-grid" onSubmit={submit} style={{ marginBottom: '1rem' }}>
          <LabeledInput label={t('hrt.att.date')} type="date" dir="ltr" required max={todayHebron()} value={f.date} onChange={(e) => setF({ ...f, date: e.target.value })} />
          <LabeledInput label={t('hrt.fix.time')} type="time" dir="ltr" required value={f.time} onChange={(e) => setF({ ...f, time: e.target.value })} />
          <LabeledSelect label={t('hrt.punch.kindLabel')} required value={f.kind} onChange={(e) => setF({ ...f, kind: e.target.value })}>
            <option value=""></option>
            {PUNCH_KINDS.map((k) => <option key={k} value={k}>{t(`hrt.punch.kind.${k}`)}</option>)}
          </LabeledSelect>
          <LabeledInput label={t('hrt.fix.reason')} required maxLength={1000} value={f.reason} onChange={(e) => setF({ ...f, reason: e.target.value })} containerClassName="field--wide" />
          <div className="form-actions">
            <button className="btn btn-primary" disabled={busy}>{t('hrt.fix.send')}</button>
            <button type="button" className="btn btn-ghost" onClick={() => setForm(false)}>{t('hr.common.cancel')}</button>
          </div>
        </form>
      )}
      {rows.isError && <p className="muted">{apiError(rows.error, t('hr.common.loadFailed'))}</p>}
      {rows.data && rows.data.length > 0 && (
        <div className="table-scroll">
          <table className="reg-table">
            <thead><tr><th>{t('approvals.number')}</th><th>{t('hrt.fix.punch')}</th><th>{t('hrt.fix.reason')}</th><th>{t('hr.common.status')}</th><th aria-label={t('hr.common.actions')} /></tr></thead>
            <tbody>
              {rows.data.map((r) => (
                <tr key={r.id} className="reg-row">
                  <td><button type="button" className="btn btn-ghost btn-sm mono" dir="ltr" aria-expanded={open === r.id} onClick={() => setOpen(open === r.id ? null : r.id)}>{r.requestNumber ?? '—'}</button></td>
                  <td><span dir="ltr">{day(r.date)} {r.time}</span>{r.kind && <div className="muted">{t(`hrt.punch.kind.${r.kind}`)}</div>}</td><td>{r.reason}</td>
                  <td><span className={`status-pill ${TONE[r.status] ?? 's-new'}`}>{t(`hrt.leaveStatus.${r.status}`)}</span>
                    {r.decisionNote && <div className="muted">{r.decisionNote}</div>}
                    {open === r.id && <ApprovalTrail queryKey={['hr', 'me', 'correctionProgress', r.id, r.status]} load={() => hrTime.correctionProgress(r.id)} />}</td>
                  <td>{canWithdraw(r) && <button className="btn btn-ghost btn-sm" onClick={() => void withdraw(r)}><Undo2 size={14} aria-hidden /> {t('withdraw.action')}</button>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  )
}
