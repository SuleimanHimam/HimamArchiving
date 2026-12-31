import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { mailHierarchy } from '../lib/internalMail'
import { organization } from '../lib/organization'
import { apiError } from '../lib/hr'
import { useToast } from './toast'
import { Dialog, DialogContent, DialogTitle } from './ui/dialog'
import { LabeledInput, LabeledSelect, LabeledTextarea } from './ui/labeled-input'

const STATUS_PILL: Record<string, string> = {
  Submitted: 's-pending', Approved: 's-active', Rejected: 's-overdue', Returned: 's-onhold', Revoked: 's-archived',
}

/** Asking to write to one person past the structure, and what was asked before. The direct manager decides it. */
export default function MailExceptionDialog({ reachable, onClose }: { reachable: Set<number>; onClose: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const people = useQuery({ queryKey: ['organization', 'users'], queryFn: organization.users }).data ?? []
  const mine = useQuery({ queryKey: ['mail', 'exceptions', 'mine'], queryFn: mailHierarchy.mine }).data ?? []
  const [target, setTarget] = useState('')
  const [reason, setReason] = useState('')
  const [until, setUntil] = useState('')
  const [busy, setBusy] = useState(false)

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      await mailHierarchy.request({ targetUserId: Number(target), reason: reason.trim(), validUntil: until })
      toast.success(t('mailHierarchy.requested'))
      setTarget(''); setReason(''); setUntil('')
      await qc.invalidateQueries({ queryKey: ['mail', 'exceptions'] })
    } catch (err) { toast.error(apiError(err, t('mailHierarchy.requestFailed'))) } finally { setBusy(false) }
  }

  // Only those out of reach: asking for someone already reachable would be refused anyway.
  const outOfReach = people.filter((p) => !reachable.has(p.id))
  return (
    <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent aria-describedby={undefined}>
        <DialogTitle className="ps-10">{t('mailHierarchy.requestTitle')}</DialogTitle>
        <p className="muted">{t('mailHierarchy.requestHint')}</p>
        <form className="form-grid" onSubmit={submit}>
          <LabeledSelect label={t('mailHierarchy.target')} required value={target} onChange={(e) => setTarget(e.target.value)}>
            <option value="" />
            {outOfReach.map((p) => <option key={p.id} value={p.id}>{p.fullName}</option>)}
          </LabeledSelect>
          <LabeledInput label={t('mailHierarchy.until')} type="date" dir="ltr" required value={until} onChange={(e) => setUntil(e.target.value)} />
          <LabeledTextarea label={t('mailHierarchy.reason')} required maxLength={1000} value={reason} onChange={(e) => setReason(e.target.value)}
            containerClassName="field--wide" />
          <div className="form-actions">
            <button className="btn btn-primary" disabled={busy || !target || !until || !reason.trim()}>{t('mailHierarchy.send')}</button>
            <button type="button" className="btn btn-ghost" onClick={onClose}>{t('hr.common.cancel')}</button>
          </div>
        </form>
        {mine.length > 0 && (
          <div className="table-scroll" style={{ marginTop: '1rem' }}>
            <table className="reg-table">
              <thead><tr><th>{t('mailHierarchy.target')}</th><th>{t('mailHierarchy.until')}</th><th>{t('hr.common.status')}</th></tr></thead>
              <tbody>
                {mine.map((x) => (
                  <tr key={x.id} className="reg-row">
                    <td>{x.targetName}</td>
                    <td dir="ltr">{x.validUntil}</td>
                    <td>
                      <span className={`status-pill ${STATUS_PILL[x.status] ?? ''}`}>{t(`mailHierarchy.status.${x.status}`)}</span>
                      {x.decisionNote && <div className="muted">{x.decisionNote}</div>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </DialogContent>
    </Dialog>
  )
}
