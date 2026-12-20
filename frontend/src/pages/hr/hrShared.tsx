import { useTranslation } from 'react-i18next'
import { useQuery, type QueryKey } from '@tanstack/react-query'
import type { ActionStatus, ApprovalProgress, EmployeeStatus } from '../../lib/hr'
import { DetailFields, DetailField } from '../../components/ui/expandable-row'
import { day } from '../../lib/hrHooks'
import '../documents/documents.css'

const EMPLOYEE_PILL: Record<EmployeeStatus, string> = { Active: 's-active', Suspended: 's-onhold', Terminated: 's-archived' }
const ACTION_PILL: Record<ActionStatus, string> = {
  Draft: 's-new', Submitted: 's-inprogress', Executed: 's-closed', Rejected: 's-overdue', Returned: 's-onhold', Cancelled: 's-archived',
  Approved: 's-assigned',
}

export function EmployeeStatusPill({ status }: { status: EmployeeStatus }) {
  const { t } = useTranslation()
  return <span className={`status-pill ${EMPLOYEE_PILL[status]}`}>{t(`hr.employeeStatus.${status}`)}</span>
}

export function ActionStatusPill({ status }: { status: ActionStatus }) {
  const { t } = useTranslation()
  return <span className={`status-pill ${ACTION_PILL[status]}`}>{t(`hr.actionStatus.${status}`)}</span>
}

export function PageHead({ title, children }: { title: string; children?: React.ReactNode }) {
  return (
    <header className="page__head">
      <div><h1>{title}</h1></div>
      {children && <div className="row-actions">{children}</div>}
    </header>
  )
}

/**
 * Who holds a request's approval now, and who decided each level, when and why. Shared by personnel
 * actions (QA H02/H03) and leave requests (QA leave note 5); the caller supplies the scoped endpoint.
 */
export function ApprovalTrail({ queryKey, load }: { queryKey: QueryKey; load: () => Promise<ApprovalProgress> }) {
  const { t } = useTranslation()
  const { data, isLoading, isError } = useQuery({ queryKey, queryFn: load })
  if (isLoading) return <p className="muted">{t('hrProgress.loading')}</p>
  if (isError) return <p className="muted">{t('hr.common.loadFailed')}</p>
  return data ? <ApprovalSteps progress={data} /> : null
}

/** Where a request stands: who has it now, then what each level decided. */
export function ApprovalSteps({ progress: data }: { progress: ApprovalProgress }) {
  const { t } = useTranslation()
  if (data.status === 'NotSubmitted' && data.steps.length === 0) return null
  return (
    <DetailFields>
      {data.waitingStage && (
        <DetailField label={t('hrProgress.waiting')} wide>
          <strong>{data.waitingStage}</strong>
          {data.noApprover ? <>{data.waitingWith && <> · {data.waitingWith}</>} · <strong>{t(data.onlyBarredLeft ? 'hrProgress.onlyBarredLeft' : 'hrProgress.noApprover')}</strong></> : data.waitingWith && <> · {data.waitingWith}{data.waitingInPlaceOf && <> {t('hrProgress.inPlaceOf', { name: data.waitingInPlaceOf })}</>}</>}
          {data.waitingSince && <span className="muted"> · {t('hrProgress.since', { date: day(data.waitingSince) })}</span>}
        </DetailField>
      )}
      {data.steps.length > 0 && (
        <DetailField label={t('hrProgress.title')} wide>
          <ol style={{ margin: 0, paddingInlineStart: '1.1rem', display: 'grid', gap: '.35rem' }}>
            {data.steps.map((s, i) => (
              <li key={i}>
                {s.stageName && <><strong>{s.stageName}</strong>: </>}{s.actorName ?? '—'}{s.inPlaceOf && <> {t('hrProgress.inPlaceOf', { name: s.inPlaceOf })}</>} {t(`hrProgress.steps.${s.action}`, { defaultValue: s.action })}
                <span className="muted"> · {day(s.at)}</span>
                {s.note && <div className="muted">{s.note}</div>}
              </li>
            ))}
          </ol>
        </DetailField>
      )}
    </DetailFields>
  )
}
