import { Fragment, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useSearchParams } from 'react-router-dom'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { CheckCheck, Undo2 } from 'lucide-react'
import { auth } from '../../lib/auth'
import { useSites } from '../../lib/hrHooks'
import { finance, STREAMS, type ShiftReviewDto } from '../../lib/finance'
import { useAct } from '../../lib/financeHooks'
import { LabeledSelect } from '../../components/ui/labeled-input'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { Folders, Pager } from '../supply/supplyShared'
import { At, Difference, Shekels, ShiftStatusPill } from './financeShared'

type Folder = 'Counted' | 'differences' | 'all'

/** مطابقة الورديات: the accountant compares what was counted with what the receipts add up to, then approves or sends back. */
export default function CashShiftsPage() {
  const { t } = useTranslation()
  const [params, setParams] = useSearchParams()
  const open = Number(params.get('open')) || null
  const setOpen = (id: number | null) => setParams(id ? { open: String(id) } : {}, { replace: true })
  const [folder, setFolder] = useState<Folder>(open ? 'all' : 'Counted')
  const [stream, setStream] = useState('')
  const [site, setSite] = useState<number | null>(null)
  const [page, setPage] = useState(1)
  const sites = useSites()
  const waiting = useQuery({ queryKey: ['finance', 'shifts', 'waiting'], queryFn: () => finance.shifts({ status: 'Counted', page: 1, pageSize: 1 }) }).data?.totalCount
  const { data, isLoading, isError } = useQuery({
    queryKey: ['finance', 'shifts', folder, stream, site, page],
    queryFn: () => finance.shifts({
      status: folder === 'Counted' ? 'Counted' : undefined, onlyDifferences: folder === 'differences' || undefined,
      stream: stream || undefined, siteId: site ?? undefined, page, pageSize: 25,
    }),
    placeholderData: keepPreviousData,
  })

  return (
    <div>
      <PageHead title={t('fin.shift.title')} />
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('fin.shift.subtitle')}</p>
      <Folders<Folder> value={folder} onChange={(f) => { setFolder(f); setPage(1); setOpen(null) }}
        items={[{ key: 'Counted', label: t('fin.shift.waiting'), count: waiting }, { key: 'differences', label: t('fin.shift.differences') }, { key: 'all', label: t('hr.common.all') }]} />
      <section className="doc-card">
        <div className="sup-toolbar">
          <LabeledSelect label={t('fin.common.stream')} value={stream} onChange={(e) => { setStream(e.target.value); setPage(1) }}>
            <option value="">{t('hr.common.all')}</option>{STREAMS.map((s) => <option key={s} value={s}>{t(`fin.stream.${s}`)}</option>)}
          </LabeledSelect>
          <LabeledSelect label={t('fin.common.site')} value={site ?? ''} onChange={(e) => { setSite(Number(e.target.value) || null); setPage(1) }}>
            <option value="">{t('hr.common.all')}</option>{sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </LabeledSelect>
        </div>
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('fin.shift.number')}</th><th>{t('fin.common.stream')}</th><th>{t('fin.common.site')}</th><th>{t('fin.shift.cashier')}</th><th>{t('fin.shift.closedAt')}</th>
                <th className="num">{t('fin.shift.expected')}</th><th className="num">{t('fin.shift.counted')}</th><th className="num">{t('fin.shift.difference')}</th><th>{t('hr.common.status')}</th>
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={9} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={9} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data?.items.length === 0 && <tr><td colSpan={9} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {data?.items.map((s) => (
                <Fragment key={s.id}>
                  <tr className={`reg-row${s.difference ? ' is-low' : ''}`} onClick={() => setOpen(open === s.id ? null : s.id)}>
                    <td dir="ltr" className="mono">{s.number}</td><td>{t(`fin.stream.${s.stream}`)}</td><td>{s.siteName}</td><td>{s.cashierName}</td><td><At value={s.closedAt} /></td>
                    <td className="num"><Shekels value={s.expectedCash} /></td><td className="num"><Shekels value={s.countedCash} /></td>
                    <td className="num"><Difference value={s.difference} /></td><td><ShiftStatusPill status={s.status} /></td>
                  </tr>
                  {open === s.id && <tr><td colSpan={9}>{s.isMine ? <p className="muted">{t('fin.shift.mine')}</p> : <Review id={s.id} />}</td></tr>}
                </Fragment>
              ))}
            </tbody>
          </table>
        </div>
        {data && <Pager page={page} totalPages={data.totalPages} onPage={setPage} />}
      </section>
    </div>
  )
}

function Review({ id }: { id: number }) {
  const { t } = useTranslation()
  const { data, isError } = useQuery({ queryKey: ['finance', 'review', id], queryFn: () => finance.review(id) })
  if (isError) return <p className="muted">{t('hr.common.loadFailed')}</p>
  if (!data) return <p className="muted">{t('hr.common.loading')}</p>
  if (data.shift.expectedCash != null) return <Figures data={data} />
  return <p className="muted">{data.returnReason ? t('fin.shift.recounting', { reason: data.returnReason }) : t('fin.shift.notCounted')}</p>
}

function Figures({ data }: { data: ShiftReviewDto }) {
  const { t } = useTranslation()
  const { confirm, prompt } = useConfirmDialog()
  const { busy, act } = useAct()
  const s = data.shift

  async function approve() {
    let reason: string | null = null
    if (s.difference) {
      reason = await prompt({ title: `${t('fin.shift.approve')}: ${s.number}`, label: t('fin.shift.differenceReason'), required: t('fin.shift.differenceReasonRequired'), confirmText: t('fin.shift.approve') })
      if (reason === null) return
    } else if (!await confirm({ title: t('fin.shift.approve'), message: t('fin.shift.approveConfirm', { number: s.number }), confirmText: t('fin.shift.approve') })) return
    await act(() => finance.approveShift(s.id, reason), () => t('fin.shift.approved', { number: s.number }))
  }
  async function sendBack() {
    const reason = await prompt({ title: `${t('fin.shift.return')}: ${s.number}`, label: t('fin.shift.returnReason'), required: t('fin.shift.returnReasonRequired'), confirmText: t('fin.shift.return') })
    if (reason !== null) await act(() => finance.returnShift(s.id, reason), () => t('fin.shift.returned', { number: s.number }))
  }

  return (
    <div className="sup-card" style={{ margin: '.25rem 0 .75rem' }}>
      {s.status === 'Counted' && auth.hasPermission('FinShifts.Approve') && (
        <div className="row-actions" style={{ justifyContent: 'flex-end' }}>
          <button className="btn btn-ghost btn-sm" disabled={busy} onClick={() => void sendBack()}><Undo2 size={14} aria-hidden /> {t('fin.shift.return')}</button>
          <button className="btn btn-success btn-sm" disabled={busy} onClick={() => void approve()}><CheckCheck size={14} aria-hidden /> {t('fin.shift.approve')}</button>
        </div>
      )}
      <div className="sup-grid2">
        <dl className="sup-facts">
          <dt>{t('fin.shift.expected')}</dt><dd><Shekels value={s.expectedCash} /></dd>
          <dt>{t('fin.shift.counted')}</dt><dd><Shekels value={s.countedCash} /></dd>
          <dt>{t('fin.shift.difference')}</dt><dd><Difference value={s.difference} /></dd>
          {data.differenceReason && <><dt>{t('fin.shift.differenceReason')}</dt><dd>{data.differenceReason}</dd></>}
          <dt>{t('fin.shift.card')}</dt><dd><Shekels value={s.expectedCard} /></dd>
          <dt>{t('fin.shift.openedAt')}</dt><dd><At value={s.openedAt} /></dd>
          {data.reconciledAt && <><dt>{t('fin.shift.approvedBy')}</dt><dd>{data.reconciledByName ?? '—'} · <At value={data.reconciledAt} /></dd></>}
          {s.depositNumber && <><dt>{t('fin.deposit.number')}</dt><dd className="mono" dir="ltr">{s.depositNumber}</dd></>}
        </dl>
        <div>
          <table className="reg-table fin-table">
            <thead><tr><th>{t('fin.receipt.kind')}</th><th>{t('fin.receipt.method')}</th><th className="num">{t('fin.shift.receiptCount')}</th><th className="num">{t('fin.receipt.amount')}</th></tr></thead>
            <tbody>
              {data.totals.length === 0 && <tr><td colSpan={4} className="reg-empty">{t('fin.desk.noReceipts')}</td></tr>}
              {data.totals.map((x) => (
                <tr key={`${x.kind}-${x.method}`}><td>{t(`fin.fee.${x.kind}`)}</td><td>{t(`fin.method.${x.method}`)}</td><td className="num">{x.count}</td><td className="num"><Shekels value={x.amount} /></td></tr>
              ))}
            </tbody>
          </table>
          {(data.counts.length > 1 || data.counts.some((c) => c.note)) && (
            <ul className="sup-timeline" style={{ marginTop: '.8rem' }}>
              {data.counts.map((c, i) => <li key={i}>{t('fin.shift.countNo', { n: i + 1 })}: <Shekels value={c.amount} />{c.note && <> · {c.note}</>}<small><At value={c.at} /></small></li>)}
            </ul>
          )}
        </div>
      </div>
      {data.receipts.length > 0 && (
        <div className="table-scroll" style={{ maxBlockSize: '20rem', overflow: 'auto' }}>
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('fin.receipt.number')}</th><th>{t('fin.receipt.kind')}</th><th>{t('fin.receipt.reference')}</th><th>{t('fin.receipt.method')}</th>
                <th className="num">{t('fin.receipt.amount')}</th><th>{t('fin.receipt.issuedAt')}</th><th>{t('hr.common.notes')}</th>
              </tr>
            </thead>
            <tbody>
              {data.receipts.map((r) => (
                <tr key={r.id}>
                  <td dir="ltr" className="mono">{r.number}</td><td>{t(`fin.fee.${r.kind}`)}</td><td dir="ltr" className="mono">{r.reference}</td><td>{t(`fin.method.${r.method}`)}</td>
                  <td className="num"><Shekels value={r.amount} /></td><td><At value={r.issuedAt} /></td>
                  <td>{r.isVoided ? t('fin.receipt.voided') : r.voidReason ? t('fin.receipt.reversal', { reason: r.voidReason }) : '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}
