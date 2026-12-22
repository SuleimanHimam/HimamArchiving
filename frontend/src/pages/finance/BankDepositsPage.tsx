import { Fragment, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useSearchParams } from 'react-router-dom'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Ban, CheckCheck, FileText, Paperclip, Plus } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError } from '../../lib/hr'
import { day, useSites } from '../../lib/hrHooks'
import { todayHebron } from '../../lib/hrtUtils'
import { finance, STREAMS, type BankDepositDto } from '../../lib/finance'
import { useAct } from '../../lib/financeHooks'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { Dialog, DialogContent, DialogTitle } from '../../components/ui/dialog'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { Check } from '../hr/hrtShared'
import { Folders, Pager } from '../supply/supplyShared'
import { At, DepositStatusPill, Difference, Shekels } from './financeShared'

const FOLDERS = ['AwaitingSlip', 'AwaitingMatch', 'Matched'] as const
type Folder = 'all' | (typeof FOLDERS)[number]

/** الإيداعات البنكية: cash of approved shifts, the bank's slip, then the match. */
export default function BankDepositsPage() {
  const { t } = useTranslation()
  const [params, setParams] = useSearchParams()
  const open = Number(params.get('open')) || null
  const setOpen = (id: number | null) => setParams(id ? { open: String(id) } : {}, { replace: true })
  const [folder, setFolder] = useState<Folder>('all')
  const [page, setPage] = useState(1)
  const [creating, setCreating] = useState(false)
  const { data, isLoading, isError } = useQuery({
    queryKey: ['finance', 'deposits', folder, page],
    queryFn: () => finance.deposits({ status: folder === 'all' ? undefined : folder, page, pageSize: 25 }),
    placeholderData: keepPreviousData,
  })

  return (
    <div>
      <PageHead title={t('fin.deposit.title')}>
        {auth.hasPermission('FinDeposits.Create') && !creating && <button className="btn btn-primary" onClick={() => setCreating(true)}><Plus size={15} aria-hidden /> {t('fin.deposit.new')}</button>}
      </PageHead>
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('fin.deposit.subtitle')}</p>
      {creating && <NewDeposit onCancel={() => setCreating(false)} onDone={(d) => { setCreating(false); setFolder('all'); setPage(1); setOpen(d.id) }} />}
      <Folders<Folder> value={folder} onChange={(f) => { setFolder(f); setPage(1); setOpen(null) }}
        items={[{ key: 'all', label: t('hr.common.all') }, ...FOLDERS.map((k) => ({ key: k, label: t(`fin.depositStatus.${k}`) }))]} />
      <section className="doc-card">
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('fin.deposit.number')}</th><th>{t('fin.common.stream')}</th><th>{t('fin.common.site')}</th><th>{t('fin.deposit.date')}</th><th className="num">{t('fin.receipt.amount')}</th>
                <th>{t('fin.deposit.slip')}</th><th>{t('fin.deposit.recordedBy')}</th><th>{t('hr.common.status')}</th>
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data?.items.length === 0 && <tr><td colSpan={8} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {data?.items.map((x) => (
                <Fragment key={x.id}>
                  <tr className="reg-row" onClick={() => setOpen(open === x.id ? null : x.id)}>
                    <td dir="ltr" className="mono">{x.number}</td><td>{t(`fin.stream.${x.stream}`)}</td><td>{x.siteName}</td><td dir="ltr">{day(x.depositDate)}</td>
                    <td className="num"><Shekels value={x.amount} /></td>
                    <td>{x.slipNumber ? <span className="mono" dir="ltr">{x.slipNumber}</span> : x.status === 'Cancelled' ? '—' : <strong style={{ color: 'var(--seal)' }}>{t('fin.deposit.noSlip')}</strong>}</td>
                    <td>{x.recordedByName ?? '—'}</td><td><DepositStatusPill status={x.status} /></td>
                  </tr>
                  {open === x.id && <tr><td colSpan={8}><Deposit d={x} /></td></tr>}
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

function NewDeposit({ onDone, onCancel }: { onDone: (d: BankDepositDto) => void; onCancel: () => void }) {
  const { t } = useTranslation()
  const { busy, act } = useAct()
  const sites = useSites()
  const [f, setF] = useState({ stream: '', siteId: 0, depositDate: todayHebron(), note: '' })
  const [chosen, setChosen] = useState<number[]>([])
  const ready = f.stream !== '' && f.siteId > 0
  const pending = useQuery({ queryKey: ['finance', 'pending', f.stream, f.siteId], queryFn: () => finance.pendingShifts(f.stream, f.siteId), enabled: ready }).data
  const total = pending?.filter((s) => chosen.includes(s.id)).reduce((sum, s) => sum + s.countedCash, 0) ?? 0

  async function submit(e: FormEvent) {
    e.preventDefault()
    const saved = await act(() => finance.createDeposit({ ...f, note: f.note.trim() || null, shiftIds: chosen }), (x) => t('fin.deposit.created', { number: x.number }))
    if (saved) onDone(saved.result)
  }

  return (
    <form className="doc-card form-grid" onSubmit={submit} style={{ marginBottom: '1rem' }}>
      <h3 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}>{t('fin.deposit.new')}</h3>
      <LabeledSelect label={t('fin.common.stream')} required value={f.stream} onChange={(e) => { setF({ ...f, stream: e.target.value }); setChosen([]) }}>
        <option value="" />{STREAMS.map((s) => <option key={s} value={s}>{t(`fin.stream.${s}`)}</option>)}
      </LabeledSelect>
      <LabeledSelect label={t('fin.common.site')} required value={f.siteId || ''} onChange={(e) => { setF({ ...f, siteId: Number(e.target.value) }); setChosen([]) }}>
        <option value="" />{sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
      </LabeledSelect>
      <LabeledInput label={t('fin.deposit.date')} type="date" dir="ltr" required max={todayHebron()} value={f.depositDate} onChange={(e) => setF({ ...f, depositDate: e.target.value })} />
      <LabeledInput label={t('hr.common.notes')} maxLength={500} value={f.note} onChange={(e) => setF({ ...f, note: e.target.value })} />
      {ready && (
        <fieldset className="field--wide" style={{ border: '1px solid var(--line)', borderRadius: 8, padding: '.5rem .8rem' }}>
          <legend className="muted" style={{ fontSize: '.8rem' }}>{t('fin.deposit.shifts')}</legend>
          {pending?.length === 0 && <p className="muted" style={{ margin: 0 }}>{t('fin.deposit.noPending')}</p>}
          {pending?.map((s) => (
            <div key={s.id} style={{ display: 'flex', gap: '1rem', alignItems: 'center', justifyContent: 'space-between' }}>
              <Check label={`${s.number} · ${s.cashierName} · ${day(s.openedAt)}`} checked={chosen.includes(s.id)}
                onChange={(v) => setChosen(v ? [...chosen, s.id] : chosen.filter((x) => x !== s.id))} />
              <Shekels value={s.countedCash} />
            </div>
          ))}
        </fieldset>
      )}
      <div className="form-actions">
        <button className="btn btn-primary" disabled={busy || chosen.length === 0}>{t('fin.deposit.create')}</button>
        <button type="button" className="btn btn-ghost" onClick={onCancel}>{t('hr.common.cancel')}</button>
        {chosen.length > 0 && <span>{t('fin.deposit.total')}: <strong><Shekels value={total} /></strong></span>}
      </div>
    </form>
  )
}

function Deposit({ d }: { d: BankDepositDto }) {
  const { t } = useTranslation()
  const toast = useToast()
  const { confirm, prompt } = useConfirmDialog()
  const { busy, act } = useAct()
  const [slip, setSlip] = useState({ number: d.slipNumber ?? '', amount: d.slipAmount == null ? '' : String(d.slipAmount) })
  const [file, setFile] = useState<File | null>(null)
  const [shown, setShown] = useState<Slip | null>(null)

  async function match() {
    let reason: string | null = null
    if (d.difference) {
      reason = await prompt({ title: `${t('fin.deposit.match')}: ${d.number}`, label: t('fin.shift.differenceReason'), required: t('fin.shift.differenceReasonRequired'), confirmText: t('fin.deposit.match') })
      if (reason === null) return
    } else if (!await confirm({ title: t('fin.deposit.match'), message: t('fin.deposit.matchConfirm', { number: d.number }), confirmText: t('fin.deposit.match') })) return
    await act(() => finance.matchDeposit(d.id, reason), () => t('fin.deposit.matched', { number: d.number }))
  }
  async function cancel() {
    const reason = await prompt({ title: `${t('fin.deposit.cancel')}: ${d.number}`, label: t('fin.deposit.cancelReason'), required: t('fin.deposit.cancelReasonRequired'), confirmText: t('fin.deposit.cancel') })
    if (reason !== null) await act(() => finance.cancelDeposit(d.id, reason), () => t('fin.deposit.cancelled', { number: d.number }))
  }
  async function saveSlip(e: FormEvent) {
    e.preventDefault()
    if (file && await act(() => finance.attachSlip(d.id, file, slip.number, slip.amount), () => t('fin.deposit.slipSaved', { number: d.number }))) setFile(null)
  }
  async function openSlip() {
    try {
      const slip = await finance.slip(d.id)
      setShown({ url: URL.createObjectURL(slip), isImage: slip.type.startsWith('image/') })
    }
    catch (err) { toast.error(apiError(err, t('hr.common.loadFailed'))) }
  }

  return (
    <div className="sup-card" style={{ margin: '.25rem 0 .75rem' }}>
      {shown && <SlipView slip={shown} title={`${t('fin.deposit.slip')}: ${d.number}`} onClose={() => { URL.revokeObjectURL(shown.url); setShown(null) }} />}
      <div className="row-actions" style={{ justifyContent: 'flex-end' }}>
        {d.hasSlip && <button className="btn btn-ghost btn-sm" onClick={() => void openSlip()}><FileText size={14} aria-hidden /> {t('fin.deposit.openSlip')}</button>}
        {d.canEdit && <button className="btn btn-ghost btn-sm" disabled={busy} onClick={() => void cancel()}><Ban size={14} aria-hidden /> {t('fin.deposit.cancel')}</button>}
        {d.canMatch && <button className="btn btn-success btn-sm" disabled={busy} onClick={() => void match()}><CheckCheck size={14} aria-hidden /> {t('fin.deposit.match')}</button>}
      </div>
      <div className="sup-grid2">
        <dl className="sup-facts">
          <dt>{t('fin.deposit.total')}</dt><dd><Shekels value={d.amount} /></dd>
          <dt>{t('fin.deposit.slipAmount')}</dt><dd><Shekels value={d.slipAmount} /></dd>
          <dt>{t('fin.shift.difference')}</dt><dd><Difference value={d.difference} /></dd>
          {d.differenceReason && <><dt>{t('fin.shift.differenceReason')}</dt><dd>{d.differenceReason}</dd></>}
          {d.note && <><dt>{t('hr.common.notes')}</dt><dd>{d.note}</dd></>}
          {d.cancelReason && <><dt>{t('fin.deposit.cancelReason')}</dt><dd>{d.cancelReason}</dd></>}
          {d.matchedAt && <><dt>{t('fin.deposit.matchedBy')}</dt><dd>{d.matchedByName ?? '—'} · <At value={d.matchedAt} /></dd></>}
        </dl>
        <ul className="sup-list">
          {d.shifts.map((s) => <li key={s.id}><span><span className="mono" dir="ltr">{s.number}</span> · {s.cashierName}</span><Shekels value={s.countedCash} /></li>)}
        </ul>
      </div>
      {d.canEdit && (
        <form className="form-grid" onSubmit={saveSlip}>
          <h4 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}><Paperclip size={15} aria-hidden /> {t(d.hasSlip ? 'fin.deposit.replaceSlip' : 'fin.deposit.attachSlip')}</h4>
          <LabeledInput label={t('fin.deposit.slipNumber')} dir="ltr" required maxLength={64} value={slip.number} onChange={(e) => setSlip({ ...slip, number: e.target.value })} />
          <LabeledInput label={t('fin.deposit.slipAmount')} type="number" inputMode="decimal" min={0.01} step="0.01" invalid={t('fin.common.amountInvalid')} dir="ltr" required value={slip.amount} onChange={(e) => setSlip({ ...slip, amount: e.target.value })} />
          <div className="form-actions">
            <label className="btn btn-ghost btn-sm">
              <Paperclip size={14} aria-hidden /> {file?.name ?? t('fin.deposit.chooseFile')}
              <input type="file" accept=".pdf,.jpg,.jpeg,.png" hidden onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
            </label>
            <button className="btn btn-primary btn-sm" disabled={busy || !file}>{t('hr.common.save')}</button>
          </div>
        </form>
      )}
    </div>
  )
}

type Slip = { url: string; isImage: boolean }

/** The bank's slip over the page. The server accepts a PDF, a JPG or a PNG only. */
function SlipView({ slip, title, onClose }: { slip: Slip; title: string; onClose: () => void }) {
  const { t } = useTranslation()
  return (
    <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent className="fin-slip" aria-describedby={undefined}>
        <DialogTitle className="ps-10">{title}</DialogTitle>
        {slip.isImage ? <img src={slip.url} alt={title} /> : <iframe src={slip.url} title={title} />}
        <div className="form-actions"><button type="button" className="btn btn-ghost" onClick={onClose}>{t('common.close')}</button></div>
      </DialogContent>
    </Dialog>
  )
}
