import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { mailHierarchy, type MailHierarchySettings as Settings } from '../lib/internalMail'
import { workflow } from '../lib/workflow'
import { auth } from '../lib/auth'
import { apiError } from '../lib/hr'
import { useToast } from './toast'
import { useConfirmDialog } from './ui/confirm-dialog'
import { LabeledSelect } from './ui/labeled-input'

/** المراسلات حسب الهيكلية: the switch, the approval path of exceptions, and the exceptions running now. */
export default function MailHierarchySettings() {
  const { t } = useTranslation()
  const saved = useQuery({ queryKey: ['mail', 'hierarchy', 'settings'], queryFn: mailHierarchy.settings }).data
  // The form starts from what is saved, so it waits for it rather than copying it in afterwards.
  return saved ? <Panel saved={saved} /> : <section className="doc-card"><p className="muted">{t('hr.common.loading')}</p></section>
}

function Panel({ saved }: { saved: Settings }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const { prompt } = useConfirmDialog()
  const canEdit = auth.hasPermission('Settings.Edit')
  const paths = (useQuery({ queryKey: ['workflow', 'definitions'], queryFn: workflow.definitions, enabled: canEdit }).data ?? [])
    .filter((w) => w.isActive && w.triggerModule === 'ApprovalRequest')
  const active = useQuery({ queryKey: ['mail', 'exceptions', 'active'], queryFn: mailHierarchy.active }).data ?? []
  const [f, setF] = useState<Settings>(saved)
  const [busy, setBusy] = useState(false)

  async function save() {
    setBusy(true)
    try {
      await mailHierarchy.saveSettings(f)
      toast.success(t('hr.common.saved'))
      await qc.invalidateQueries({ queryKey: ['mail', 'hierarchy'] })
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) } finally { setBusy(false) }
  }

  async function revoke(id: number, name: string | null) {
    const reason = await prompt({ title: t('mailHierarchy.revokeTitle', { name: name ?? '' }), label: t('mailHierarchy.revokeReason'),
      required: t('mailHierarchy.revokeReason') })
    if (reason === null) return
    try {
      await mailHierarchy.revoke(id, reason)
      toast.success(t('mailHierarchy.revoked'))
      await qc.invalidateQueries({ queryKey: ['mail', 'exceptions'] })
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  return (
    <section className="doc-card">
      <h3 className="detail-h3">{t('mailHierarchy.title')}</h3>
      <p className="muted">{t('mailHierarchy.hint')}</p>
      <div className="form-grid">
        <label style={{ display: 'flex', gap: '.5rem', alignItems: 'center' }}>
          <input type="checkbox" checked={f.enforced} disabled={!canEdit} onChange={(e) => setF({ ...f, enforced: e.target.checked })} />
          {t('mailHierarchy.enforce')}
        </label>
        <LabeledSelect label={t('mailHierarchy.path')} hint={t('mailHierarchy.pathHint')} disabled={!canEdit}
          value={f.exceptionWorkflowId ?? ''} onChange={(e) => setF({ ...f, exceptionWorkflowId: e.target.value ? Number(e.target.value) : null })}>
          <option value="">{t('hr.actions.noPath')}</option>
          {f.exceptionWorkflowId != null && !paths.some((w) => w.id === f.exceptionWorkflowId)
            && <option value={f.exceptionWorkflowId}>#{f.exceptionWorkflowId}</option>}
          {paths.map((w) => <option key={w.id} value={w.id}>{w.name}</option>)}
        </LabeledSelect>
        {canEdit && <div className="form-actions"><button className="btn btn-primary" disabled={busy} onClick={save}>{t('hr.common.save')}</button></div>}
      </div>

      <h4 className="detail-h3" style={{ marginTop: '1.25rem' }}>{t('mailHierarchy.active')}</h4>
      <div className="table-scroll">
        <table className="reg-table">
          <thead><tr>
            <th>{t('mailHierarchy.requester')}</th><th>{t('mailHierarchy.target')}</th><th>{t('mailHierarchy.until')}</th>
            <th>{t('mailHierarchy.reason')}</th>{canEdit && <th aria-label={t('hr.common.actions')} />}
          </tr></thead>
          <tbody>
            {active.length === 0 && <tr><td colSpan={5} className="reg-empty">{t('hr.common.empty')}</td></tr>}
            {active.map((x) => (
              <tr key={x.id} className="reg-row">
                <td>{x.requesterName}</td><td>{x.targetName}</td><td dir="ltr">{x.validUntil}</td>
                <td style={{ whiteSpace: 'normal' }}>{x.reason}</td>
                {canEdit && <td><button className="btn btn-ghost btn-sm" onClick={() => revoke(x.id, x.targetName)}>{t('mailHierarchy.revoke')}</button></td>}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  )
}
