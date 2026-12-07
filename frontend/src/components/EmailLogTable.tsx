import { useTranslation } from 'react-i18next'
import { RotateCw } from 'lucide-react'
import { isSkipReason, type EmailLogItem, type EmailState } from '../lib/email'

const PILL: Record<EmailState, string> = { Pending: 's-inprogress', Sent: 's-closed', Test: 's-onhold', Skipped: 's-archived', Failed: 's-overdue' }

/** E-mails and what became of them: the whole log for an administrator, one's own for everybody else. */
export default function EmailLogTable({ rows, loading, failed, showRecipient, onRetry }: {
  rows: EmailLogItem[] | undefined; loading: boolean; failed: boolean; showRecipient?: boolean; onRetry?: (id: number) => void
}) {
  const { t, i18n } = useTranslation()
  const locale = i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en'
  const cols = 4 + (showRecipient ? 1 : 0) + (onRetry ? 1 : 0)
  return (
    <div className="table-scroll">
      <table className="reg-table">
        <thead>
          <tr>
            <th>{t('email.at')}</th>{showRecipient && <th>{t('email.person')}</th>}<th>{t('email.to')}</th><th>{t('email.subject')}</th>
            <th>{t('hr.common.status')}</th>{onRetry && <th aria-label={t('hr.common.actions')} />}
          </tr>
        </thead>
        <tbody>
          {loading && <tr><td colSpan={cols} className="reg-empty">{t('hr.common.loading')}</td></tr>}
          {failed && <tr><td colSpan={cols} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
          {rows?.length === 0 && <tr><td colSpan={cols} className="reg-empty">{t('email.empty')}</td></tr>}
          {rows?.map((r) => (
            <tr key={r.id} className="reg-row">
              <td><bdi>{new Date(r.createdAt).toLocaleString(locale, { timeZone: 'Asia/Hebron', dateStyle: 'short', timeStyle: 'short' })}</bdi></td>
              {showRecipient && <td>{r.recipientName ?? '—'}</td>}
              <td><bdi dir="ltr">{r.address ?? '—'}</bdi></td>
              <td>{r.subject}</td>
              <td>
                <span className={`status-pill ${PILL[r.state]}`}>{t(`email.state.${r.state}`)}</span>
                {r.error && <div className="muted">{isSkipReason(r.error) ? t(`email.skip.${r.error}`) : onRetry ? <bdi dir="ltr">{r.error}</bdi> : null}</div>}
              </td>
              {onRetry && (
                <td className="row-actions">
                  {(r.state === 'Failed' || r.state === 'Skipped') && (
                    <button type="button" className="btn btn-ghost btn-sm" title={t('email.retry')} aria-label={t('email.retry')} onClick={() => onRetry(r.id)}>
                      <RotateCw size={14} aria-hidden /></button>
                  )}
                </td>
              )}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
