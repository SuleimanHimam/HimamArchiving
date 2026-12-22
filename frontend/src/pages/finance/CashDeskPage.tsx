import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery } from '@tanstack/react-query'
import { DoorOpen, Lock, ReceiptText, Scale } from 'lucide-react'
import { useSites } from '../../lib/hrHooks'
import { finance, OPEN_STREAMS, type MyCashDeskDto, type MyShiftDto } from '../../lib/finance'
import { useAct } from '../../lib/financeHooks'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { At, Shekels, ShiftStatusPill } from './financeShared'

/** الوردية والصندوق: the cashier's own shifts. Blind (standards §8.3): nothing here says what the till should hold, and the
 *  server does not send it. */
export default function CashDeskPage() {
  const { t } = useTranslation()
  const { data, isLoading, isError } = useQuery({ queryKey: ['finance', 'mine'], queryFn: finance.myDesk })
  const current = data?.shifts.filter((s) => s.status === 'Open' || s.status === 'Closed') ?? []
  const past = data?.shifts.filter((s) => s.status === 'Counted' || s.status === 'Reconciled') ?? []
  // A till sent back for another count does not stop a new shift; one never counted does.
  const free = OPEN_STREAMS.filter((x) => !current.some((s) => s.stream === x && (s.status === 'Open' || !s.countedAt)))

  return (
    <div>
      <PageHead title={t('fin.desk.title')} />
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('fin.desk.subtitle')}</p>
      {isLoading && <p className="muted">{t('hr.common.loading')}</p>}
      {isError && <p className="muted">{t('hr.common.loadFailed')}</p>}
      {data && !data.isEmployee && <p className="doc-card">{t('fin.desk.noEmployee')}</p>}
      {data?.isEmployee && (
        <>
          {current.map((s) => <CurrentShift key={s.id} shift={s} />)}
          {free.length > 0 && <OpenShift desk={data} streams={free} />}
          <section className="doc-card">
            <h3 className="detail-h3" style={{ marginTop: 0 }}>{t('fin.desk.past')}</h3>
            <div className="table-scroll">
              <table className="reg-table fin-table">
                <thead>
                  <tr>
                    <th>{t('fin.shift.number')}</th><th>{t('fin.common.stream')}</th><th>{t('fin.common.site')}</th><th>{t('fin.shift.openedAt')}</th>
                    <th>{t('fin.shift.closedAt')}</th><th className="num">{t('fin.shift.counted')}</th><th>{t('hr.common.status')}</th>
                  </tr>
                </thead>
                <tbody>
                  {past.length === 0 && <tr><td colSpan={7} className="reg-empty">{t('hr.common.empty')}</td></tr>}
                  {past.map((s) => (
                    <tr key={s.id}>
                      <td dir="ltr" className="mono">{s.number}</td><td>{t(`fin.stream.${s.stream}`)}</td><td>{s.siteName}</td>
                      <td><At value={s.openedAt} /></td><td><At value={s.closedAt} /></td>
                      <td className="num"><Shekels value={s.countedCash} /></td><td><ShiftStatusPill status={s.status} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        </>
      )}
    </div>
  )
}

function OpenShift({ desk, streams }: { desk: MyCashDeskDto; streams: readonly string[] }) {
  const { t } = useTranslation()
  const { busy, act } = useAct()
  const sites = useSites().filter((s) => s.isActive)
  const [stream, setStream] = useState('')
  const [site, setSite] = useState<number | null>(desk.siteId)
  const chosen = streams.includes(stream) ? stream : streams.length === 1 ? streams[0] : ''

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (chosen && site && await act(() => finance.openShift(chosen, site), (s) => t('fin.desk.opened', { number: s.number }))) setStream('')
  }

  return (
    <form className="doc-card form-grid" onSubmit={submit} style={{ marginBottom: '1rem' }}>
      <h3 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}><DoorOpen size={16} aria-hidden /> {t('fin.desk.open')}</h3>
      <LabeledSelect label={t('fin.common.stream')} required value={chosen} onChange={(e) => setStream(e.target.value)}>
        <option value="" />{streams.map((s) => <option key={s} value={s}>{t(`fin.stream.${s}`)}</option>)}
      </LabeledSelect>
      <LabeledSelect label={t('fin.common.site')} required value={site ?? ''} onChange={(e) => setSite(Number(e.target.value) || null)}>
        <option value="" />{sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
      </LabeledSelect>
      <div className="form-actions"><button className="btn btn-primary" disabled={busy || !chosen || !site}>{t('fin.desk.open')}</button></div>
    </form>
  )
}

function CurrentShift({ shift: s }: { shift: MyShiftDto }) {
  const { t } = useTranslation()
  const { confirm } = useConfirmDialog()
  const { busy, act } = useAct()
  const [amount, setAmount] = useState('')
  const [note, setNote] = useState('')
  const [receipts, setReceipts] = useState(false)

  async function close() {
    if (await confirm({ title: t('fin.desk.close'), message: t('fin.desk.closeConfirm', { number: s.number }), confirmText: t('fin.desk.close') }))
      await act(() => finance.closeShift(s.id), () => t('fin.desk.closed', { number: s.number }))
  }
  async function count(e: FormEvent) {
    e.preventDefault()
    if (amount !== '' && await confirm({ title: t('fin.desk.count'), message: t('fin.desk.countConfirm', { amount }), confirmText: t('fin.desk.countSend') }))
      await act(() => finance.countShift(s.id, Number(amount), note.trim() || null), () => t('fin.desk.counted', { number: s.number }))
  }

  return (
    <section className="doc-card" style={{ marginBottom: '1rem' }}>
      <div className="row-actions" style={{ justifyContent: 'space-between', alignItems: 'flex-start' }}>
        <dl className="sup-facts">
          <dt>{t('fin.shift.number')}</dt><dd><strong className="mono" dir="ltr">{s.number}</strong> <ShiftStatusPill status={s.status} /></dd>
          <dt>{t('fin.common.stream')}</dt><dd>{t(`fin.stream.${s.stream}`)}</dd>
          <dt>{t('fin.common.site')}</dt><dd>{s.siteName}</dd>
          <dt>{t('fin.shift.openedAt')}</dt><dd><At value={s.openedAt} /></dd>
          {s.closedAt && <><dt>{t('fin.shift.closedAt')}</dt><dd><At value={s.closedAt} /></dd></>}
        </dl>
        {s.status === 'Open' && <button className="btn btn-primary" disabled={busy} onClick={() => void close()}><Lock size={15} aria-hidden /> {t('fin.desk.close')}</button>}
      </div>
      {s.returnReason && <p role="alert" style={{ color: 'var(--seal)', margin: '.75rem 0 0' }}>{t('fin.desk.returned', { reason: s.returnReason })}</p>}
      {s.status === 'Closed' && (
        <form className="form-grid" onSubmit={count} style={{ marginTop: '1rem' }}>
          <h3 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}><Scale size={16} aria-hidden /> {t('fin.desk.count')}</h3>
          <p className="muted field--wide" style={{ margin: 0 }}>{t('fin.desk.countHint')}</p>
          <LabeledInput label={t('fin.desk.cash')} type="number" inputMode="decimal" min={0} step="0.01" invalid={t('fin.common.countInvalid')} dir="ltr" required value={amount} onChange={(e) => setAmount(e.target.value)} />
          <LabeledInput label={t('hr.common.notes')} value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} />
          <div className="form-actions"><button className="btn btn-primary" disabled={busy || amount === ''}>{t('fin.desk.countSend')}</button></div>
        </form>
      )}
      <button type="button" className="btn btn-ghost btn-sm" style={{ marginTop: '.8rem' }} aria-expanded={receipts} onClick={() => setReceipts(!receipts)}>
        <ReceiptText size={14} aria-hidden /> {t(receipts ? 'fin.desk.hideReceipts' : 'fin.desk.showReceipts')}
      </button>
      {receipts && <MyReceipts shiftId={s.id} />}
    </section>
  )
}

/** To find one and print it again. No amounts: added up they would say what the till should hold. */
function MyReceipts({ shiftId }: { shiftId: number }) {
  const { t } = useTranslation()
  const { data, isLoading, isError } = useQuery({ queryKey: ['finance', 'myReceipts', shiftId], queryFn: () => finance.myReceipts(shiftId) })
  return (
    <div className="table-scroll" style={{ marginTop: '.6rem' }}>
      <table className="reg-table fin-table">
        <thead>
          <tr>
            <th>{t('fin.receipt.number')}</th><th>{t('fin.receipt.kind')}</th><th>{t('fin.receipt.reference')}</th><th>{t('fin.receipt.method')}</th>
            <th>{t('fin.receipt.issuedAt')}</th><th>{t('hr.common.status')}</th>
          </tr>
        </thead>
        <tbody>
          {isLoading && <tr><td colSpan={6} className="reg-empty">{t('hr.common.loading')}</td></tr>}
          {isError && <tr><td colSpan={6} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
          {data?.length === 0 && <tr><td colSpan={6} className="reg-empty">{t('fin.desk.noReceipts')}</td></tr>}
          {data?.map((r) => (
            <tr key={r.id}>
              <td dir="ltr" className="mono">{r.number}</td><td>{t(`fin.fee.${r.kind}`)}</td><td dir="ltr" className="mono">{r.reference}</td>
              <td>{t(`fin.method.${r.method}`)}</td><td><At value={r.issuedAt} /></td>
              <td>{r.isVoided ? <span className="status-pill s-archived">{t('fin.receipt.voided')}</span> : '—'}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
