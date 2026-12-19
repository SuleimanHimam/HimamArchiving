import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Ban } from 'lucide-react'
import { finance, FEE_KINDS, type ReceiptDto } from '../../lib/finance'
import { useAct } from '../../lib/financeHooks'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { Pager } from '../supply/supplyShared'
import { At, Shekels } from './financeShared'

/** الوصولات: the supervisor finds one at their site and voids it, with a reason, while its shift is still collecting. */
export default function ReceiptsPage() {
  const { t } = useTranslation()
  const { prompt } = useConfirmDialog()
  const { busy, act } = useAct()
  const [search, setSearch] = useState('')
  const [kind, setKind] = useState('')
  const [page, setPage] = useState(1)
  const { data, isLoading, isError } = useQuery({
    queryKey: ['finance', 'receipts', search, kind, page],
    queryFn: () => finance.receipts({ search: search || undefined, kind: kind || undefined, page, pageSize: 25 }),
    placeholderData: keepPreviousData,
  })

  async function voidOne(r: ReceiptDto) {
    const reason = await prompt({ title: `${t('fin.receipt.void')}: ${r.number}`, label: t('fin.receipt.voidReason'), required: t('fin.receipt.voidReasonRequired'), confirmText: t('fin.receipt.void') })
    if (reason !== null) await act(() => finance.voidReceipt(r.id, reason), () => t('fin.receipt.voidDone', { number: r.number }))
  }

  return (
    <div>
      <PageHead title={t('fin.receipt.title')} />
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('fin.receipt.subtitle')}</p>
      <section className="doc-card">
        <div className="sup-toolbar">
          <LabeledInput label={t('fin.receipt.search')} value={search} containerClassName="grow" onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
          <LabeledSelect label={t('fin.receipt.kind')} value={kind} onChange={(e) => { setKind(e.target.value); setPage(1) }}>
            <option value="">{t('hr.common.all')}</option>{FEE_KINDS.map((k) => <option key={k} value={k}>{t(`fin.fee.${k}`)}</option>)}
          </LabeledSelect>
        </div>
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('fin.receipt.number')}</th><th>{t('fin.shift.number')}</th><th>{t('fin.common.site')}</th><th>{t('fin.shift.cashier')}</th><th>{t('fin.receipt.kind')}</th>
                <th>{t('fin.receipt.reference')}</th><th className="num">{t('fin.receipt.quantity')}</th><th className="num">{t('fin.receipt.amount')}</th><th>{t('fin.receipt.method')}</th>
                <th>{t('fin.receipt.issuedAt')}</th><th>{t('hr.common.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={11} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={11} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data?.items.length === 0 && <tr><td colSpan={11} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {data?.items.map((r) => (
                <tr key={r.id}>
                  <td dir="ltr" className="mono">{r.number}</td><td dir="ltr" className="mono">{r.shiftNumber}</td><td>{r.siteName}</td><td>{r.cashierName}</td><td>{t(`fin.fee.${r.kind}`)}</td>
                  <td dir="ltr" className="mono">{r.reference}</td><td className="num">{r.quantity}</td><td className="num"><Shekels value={r.amount} /></td>
                  <td>{t(`fin.method.${r.method}`)}{r.cardReference && <> <small className="muted" dir="ltr">{r.cardReference}</small></>}</td><td><At value={r.issuedAt} /></td>
                  <td>
                    {r.canVoid ? <button className="btn btn-ghost btn-sm" disabled={busy} onClick={() => void voidOne(r)}><Ban size={14} aria-hidden /> {t('fin.receipt.void')}</button>
                      : r.isVoided ? <span className="status-pill s-archived">{t('fin.receipt.voided')}</span>
                        : r.voidReason ? <span className="muted">{t('fin.receipt.reversal', { reason: r.voidReason })}</span> : '—'}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {data && <Pager page={page} totalPages={data.totalPages} onPage={setPage} />}
      </section>
    </div>
  )
}
