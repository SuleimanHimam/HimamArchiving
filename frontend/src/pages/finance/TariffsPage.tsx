import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery } from '@tanstack/react-query'
import { Pencil, Plus, Trash2 } from 'lucide-react'
import { auth } from '../../lib/auth'
import { day } from '../../lib/hrHooks'
import { todayHebron } from '../../lib/hrtUtils'
import { finance, FEE_KINDS, type FeeKind, type TariffDto } from '../../lib/finance'
import { useAct } from '../../lib/financeHooks'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { Shekels } from './financeShared'

/** جدول التعرفة: dated prices. One already charged is frozen; a new price is a new row with the day it starts. */
export default function TariffsPage() {
  const { t } = useTranslation()
  const { confirm } = useConfirmDialog()
  const { busy, act } = useAct()
  const canEdit = auth.hasPermission('FinTariffs.Edit')
  const [form, setForm] = useState<TariffDto | 'new' | null>(null)
  const { data, isLoading, isError } = useQuery({ queryKey: ['finance', 'tariffs'], queryFn: finance.tariffs })
  const missing = data ? FEE_KINDS.filter((k) => !data.some((x) => x.kind === k && x.inForce)) : []

  async function remove(x: TariffDto) {
    if (await confirm({ message: t('hr.common.confirmDelete'), destructive: true })) await act(() => finance.deleteTariff(x.id), () => t('hr.common.deleted'))
  }

  return (
    <div>
      <PageHead title={t('fin.tariff.title')}>
        {canEdit && !form && <button className="btn btn-primary" onClick={() => setForm('new')}><Plus size={15} aria-hidden /> {t('fin.tariff.new')}</button>}
      </PageHead>
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('fin.tariff.subtitle')}</p>
      {missing.length > 0 && <p role="alert" style={{ color: 'var(--seal)' }}>{t('fin.tariff.missing', { list: missing.map((k) => t(`fin.fee.${k}`)).join('، ') })}</p>}
      {form && <TariffForm key={form === 'new' ? 'new' : form.id} existing={form === 'new' ? null : form} onClose={() => setForm(null)} />}
      <section className="doc-card">
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead>
              <tr>
                <th>{t('fin.receipt.kind')}</th><th>{t('fin.common.stream')}</th><th className="num">{t('fin.receipt.amount')}</th><th>{t('fin.tariff.from')}</th>
                <th>{t('fin.tariff.decision')}</th><th>{t('hr.common.status')}</th>{canEdit && <th>{t('hr.common.actions')}</th>}
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={7} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={7} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data?.length === 0 && <tr><td colSpan={7} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {data?.map((x) => {
                const state = x.inForce ? 'inForce' : x.fromDate > todayHebron() ? 'upcoming' : 'past'
                return (
                  <tr key={x.id}>
                    <td>{t(`fin.fee.${x.kind}`)}</td><td>{t(`fin.stream.${x.stream}`)}</td><td className="num"><Shekels value={x.amount} /></td><td dir="ltr">{day(x.fromDate)}</td>
                    <td>{x.decisionNumber ?? <span className="muted">{t('fin.tariff.noDecision')}</span>}{x.decisionDate && <small className="muted" dir="ltr"> {day(x.decisionDate)}</small>}</td>
                    <td><span className={`status-pill ${{ inForce: 's-closed', upcoming: 's-new', past: 's-archived' }[state]}`}>{t(`fin.tariff.${state}`)}</span></td>
                    {canEdit && (
                      <td>
                        {x.isUsed ? <span className="muted">{t('fin.tariff.used')}</span> : (
                          <div className="row-actions">
                            <button className="btn btn-ghost btn-sm" disabled={busy} aria-label={t('hr.common.edit')} onClick={() => setForm(x)}><Pencil size={14} aria-hidden /></button>
                            <button className="btn btn-ghost btn-sm" disabled={busy} aria-label={t('hr.common.delete')} onClick={() => void remove(x)}><Trash2 size={14} aria-hidden /></button>
                          </div>
                        )}
                      </td>
                    )}
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  )
}

function TariffForm({ existing, onClose }: { existing: TariffDto | null; onClose: () => void }) {
  const { t } = useTranslation()
  const { busy, act } = useAct()
  const [f, setF] = useState({
    kind: (existing?.kind ?? '') as FeeKind | '', amount: existing ? String(existing.amount) : '', fromDate: existing?.fromDate ?? todayHebron(),
    decisionNumber: existing?.decisionNumber ?? '', decisionDate: existing?.decisionDate ?? '', note: existing?.note ?? '',
  })

  async function submit(e: FormEvent) {
    e.preventDefault()
    const { kind } = f
    if (!kind) return
    const saved = await act(() => finance.saveTariff(existing?.id ?? null, {
      kind, amount: Number(f.amount), fromDate: f.fromDate, decisionNumber: f.decisionNumber.trim() || null, decisionDate: f.decisionDate || null,
      note: f.note.trim() || null, rowVersion: existing?.rowVersion,
    }), () => t('hr.common.saved'))
    if (saved) onClose()
  }

  return (
    <form className="doc-card form-grid" onSubmit={submit} style={{ marginBottom: '1rem' }}>
      <h3 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}>{t(existing ? 'hr.common.edit' : 'fin.tariff.new')}</h3>
      <LabeledSelect label={t('fin.receipt.kind')} required value={f.kind} onChange={(e) => setF({ ...f, kind: e.target.value as FeeKind })}>
        <option value="" />{FEE_KINDS.map((k) => <option key={k} value={k}>{t(`fin.fee.${k}`)}</option>)}
      </LabeledSelect>
      <LabeledInput label={t('fin.tariff.amount')} type="number" inputMode="decimal" min={0.01} step="0.01" invalid={t('fin.common.amountInvalid')} dir="ltr" required value={f.amount} onChange={(e) => setF({ ...f, amount: e.target.value })} />
      <LabeledInput label={t('fin.tariff.from')} type="date" dir="ltr" required value={f.fromDate} onChange={(e) => setF({ ...f, fromDate: e.target.value })} />
      <LabeledInput label={t('fin.tariff.decision')} maxLength={64} value={f.decisionNumber} onChange={(e) => setF({ ...f, decisionNumber: e.target.value })} />
      <LabeledInput label={t('fin.tariff.decisionDate')} type="date" dir="ltr" value={f.decisionDate} onChange={(e) => setF({ ...f, decisionDate: e.target.value })} />
      <LabeledInput label={t('hr.common.notes')} maxLength={500} value={f.note} onChange={(e) => setF({ ...f, note: e.target.value })} />
      <div className="form-actions">
        <button className="btn btn-primary" disabled={busy}>{t('hr.common.save')}</button>
        <button type="button" className="btn btn-ghost" onClick={onClose}>{t('hr.common.cancel')}</button>
      </div>
    </form>
  )
}
