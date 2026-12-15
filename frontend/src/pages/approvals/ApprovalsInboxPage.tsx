import { Fragment, useCallback, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Check, CornerUpRight, Undo2, X } from 'lucide-react'
import { approvalsApi, type ApprovalInboxItem } from '../../lib/approvals'
import { stageAllows, workflow, WF_ACTION, type WfActionName } from '../../lib/workflow'
import { apiError } from '../../lib/hr'
import { day } from '../../lib/hrHooks'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { UNREAD_COUNT_KEY } from '../../lib/useNotifications'
import { ApprovalSteps, PageHead } from '../hr/hrShared'
import { DetailField, DetailFields, ExpandCell, ExpandedRow, ExpandHeadCell, useExpandedRow } from '../../components/ui/expandable-row'
import { focusParam } from '../../lib/notificationRoutes'
import './approvals.css'

type Decision = Extract<WfActionName, 'Approve' | 'RequestChanges' | 'Return' | 'Reject'>

/** صندوق الموافقات (standards §5.1): every open approval task assigned to the caller, from any module.
 *  The server re-checks task ownership and requires a reason for reject and return. */
export default function ApprovalsInboxPage() {
  const { t } = useTranslation()
  const toast = useToast()
  const { confirm, prompt } = useConfirmDialog()
  const qc = useQueryClient()
  const [busy, setBusy] = useState<number | null>(null)
  const { toggle, isExpanded } = useExpandedRow<number>()
  const { data, isLoading, isError } = useQuery({ queryKey: ['approvals', 'inbox'], queryFn: approvalsApi.inbox, staleTime: 0 })
  // The request a notification pointed at (`?request=`): picked out and scrolled into view once.
  const focusId = focusParam(useSearchParams()[0], 'request')
  const scrollTo = useCallback((el: HTMLTableRowElement | null) => el?.scrollIntoView({ block: 'center' }), [])

  async function decide(item: ApprovalInboxItem, decision: Decision) {
    let note: string | null = null
    if (decision === 'Approve') {
      if (!(await confirm({ title: t('approvals.Approve'), message: t('approvals.approveConfirm', { number: item.number }) }))) return
    } else {
      // Required: an empty reason keeps the dialog open with a message (it used to close silently).
      note = await prompt({ title: `${t(`approvals.${decision}`)}: ${item.number}`, label: t('approvals.reason'),
        required: t('approvals.reasonRequired') })
      if (note === null) return
    }
    setBusy(item.taskId)
    try {
      await workflow.act(item.taskId, WF_ACTION[decision], note?.trim() || null)
      toast.success(t(`approvals.done.${decision}`))
      await qc.invalidateQueries({ queryKey: ['approvals'] })
      await qc.invalidateQueries({ queryKey: ['hr'] })
      // The task's notification is marked read by the server as the decision is taken.
      await qc.invalidateQueries({ queryKey: UNREAD_COUNT_KEY })
      await qc.invalidateQueries({ queryKey: ['notifications'] })
    } catch (err) { toast.error(apiError(err, t('approvals.failed'))) }
    finally { setBusy(null) }
  }

  const buttons: { decision: Decision; Icon: typeof Check; cls: string }[] = [
    { decision: 'Approve', Icon: Check, cls: 'btn-primary' },
    { decision: 'RequestChanges', Icon: Undo2, cls: 'btn-ghost' },
    // Shown only where the stage allows it (stageAllows below); it was never drawn before.
    { decision: 'Return', Icon: CornerUpRight, cls: 'btn-ghost' },
    { decision: 'Reject', Icon: X, cls: 'btn-ghost' },
  ]

  return (
    <div>
      <PageHead title={t('approvals.title')} />
      <section className="doc-card">
        <p className="muted">{t('approvals.hint')}</p>
        <div className="table-scroll">
          <table className="reg-table">
            <thead>
              <tr>
                <ExpandHeadCell />
                <th>{t('approvals.number')}</th><th>{t('approvals.subject')}</th><th>{t('approvals.requester')}</th>
                <th>{t('approvals.stage')}</th><th>{t('approvals.submittedAt')}</th><th>{t('approvals.dueAt')}</th>
                <th aria-label={t('hr.common.actions')} />
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data && data.length === 0 && <tr><td colSpan={8} className="reg-empty">{t('approvals.empty')}</td></tr>}
              {data?.map((i) => (
                <Fragment key={i.taskId}>
                <tr className={`reg-row${i.isOverdue ? ' is-overdue' : ''}${i.requestId === focusId ? ' is-focus' : ''}`}
                  ref={i.requestId === focusId ? scrollTo : undefined} onClick={() => toggle(i.taskId)}>
                  <ExpandCell expanded={isExpanded(i.taskId)} onToggle={() => toggle(i.taskId)} />
                  <td dir="ltr">{i.number}</td>
                  <td>{i.title}</td>
                  <td>{i.requesterName ?? '—'}</td>
                  <td>{i.stageName}</td>
                  <td>{day(i.submittedAt)}</td>
                  <td>
                    {day(i.dueAt)}
                    {i.isOverdue && <span className="status-pill s-overdue" style={{ marginInlineStart: '.4rem' }}>{t('approvals.overdue')}</span>}
                  </td>
                  <td className="row-actions" onClick={(e) => e.stopPropagation()}>
                    {i.isOwnRequest && <span className="muted" title={t('approvals.ownRequestHint')}>{t('approvals.ownRequest')}</span>}
                    {buttons.filter((b) => stageAllows(i.allowedActions, b.decision)).map(({ decision, Icon, cls }) => (
                      <button key={decision} className={`btn btn-sm ${cls}`} disabled={busy === i.taskId}
                        onClick={() => decide(i, decision)}>
                        <Icon size={14} aria-hidden /> {t(`approvals.${decision}`)}
                      </button>
                    ))}
                  </td>
                </tr>
                <ExpandedRow colSpan={8} expanded={isExpanded(i.taskId)}>
                  {isExpanded(i.taskId) && <RequestDetails requestId={i.requestId} />}
                </ExpandedRow>
                </Fragment>
              ))}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  )
}

/** What the request asks for, read before deciding it. */
function RequestDetails({ requestId }: { requestId: number }) {
  const { t } = useTranslation()
  const { data, isLoading, isError } = useQuery({ queryKey: ['approvals', 'details', requestId], queryFn: () => approvalsApi.details(requestId) })
  if (isLoading) return <p className="muted">{t('hr.common.loading')}</p>
  if (isError || !data) return <p className="muted">{t('hr.common.loadFailed')}</p>
  // A quantity asked for beyond what is on hand stands out.
  const asked = data.columns.indexOf('requested'), onHand = data.columns.indexOf('available')
  const isShort = (line: string[]) => asked >= 0 && onHand >= 0 && parseFloat(line[asked]) > parseFloat(line[onHand])
  return (
    <>
      <DetailFields>
        {data.fields.map((f) => (
          <DetailField key={f.key} label={t(`approvals.fields.${f.key}`)} wide={WIDE.has(f.key)}>
            {f.key === 'docType' ? t(`sup.docType.${f.value}`) : f.value}
          </DetailField>
        ))}
      </DetailFields>
      {data.lines.length > 0 && (
        <div className="table-scroll">
          <table className="reg-table">
            <thead><tr>{data.columns.map((c) => <th key={c}>{t(`approvals.columns.${c}`)}</th>)}</tr></thead>
            <tbody>
              {data.lines.map((line, i) => (
                <tr key={i}>{line.map((v, j) => <td key={j} style={j === onHand && isShort(line) ? { color: 'var(--seal)', fontWeight: 700 } : undefined}>{v}</td>)}</tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {data.progress && <ApprovalSteps progress={data.progress} />}
    </>
  )
}

const WIDE = new Set(['reason', 'justification', 'statement', 'notes'])
