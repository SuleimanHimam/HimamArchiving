import { Fragment, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useSearchParams } from 'react-router-dom'
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { Ban, CheckCircle2, PackageMinus, Wrench, X } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError } from '../../lib/hr'
import { day, useSites } from '../../lib/hrHooks'
import { supply, money, type WorkOrderDto } from '../../lib/supply'
import { LabeledInput, LabeledSelect, LabeledTextarea } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { Check, EmployeeSelect } from '../hr/hrtShared'
import { Folders, Pager, WorkOrderStatusPill } from './supplyShared'
import { useItems, useSupplyEmployees, useWarehouses } from '../../lib/supplyHooks'

type Folder = 'open' | 'mine' | 'closed'

/** الصيانة (screen 19, §7.2): from the fault report to closing, with supplies issued on the work order. */
export default function MaintenancePage() {
  const { t } = useTranslation()
  const qc = useQueryClient()
  const [folder, setFolder] = useState<Folder>('open')
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const [open, setOpen] = useState<number | null>(null)
  // «بلاغ عطل» beside a piece in «عهدتي» opens the form with it.
  const [params, setParams] = useSearchParams()
  const preset = Number(params.get('asset')) || null
  const [report, setReport] = useState(preset !== null)
  const closeReport = () => { setReport(false); if (preset) setParams({}, { replace: true }) }
  const counts = useQuery({ queryKey: ['supply', 'woCounts'], queryFn: supply.workOrderCounts }).data
  const { data, isLoading, isError } = useQuery({
    queryKey: ['supply', 'workOrders', folder, search, page],
    queryFn: () => supply.workOrders({ folder, search: search || undefined, page, pageSize: 25 }),
    placeholderData: keepPreviousData,
  })
  const refresh = () => qc.invalidateQueries({ queryKey: ['supply'] })

  return (
    <div>
      <PageHead title={t('sup.wo.title')}>
        {!report && <button className="btn btn-primary" onClick={() => setReport(true)}><Wrench size={15} aria-hidden /> {t('sup.wo.report')}</button>}
      </PageHead>
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('sup.wo.subtitle')}</p>
      {report && <ReportForm key={preset ?? 0} preset={preset} onDone={async () => { closeReport(); await refresh() }} onCancel={closeReport} />}
      <Folders<Folder> value={folder} onChange={(f) => { setFolder(f); setPage(1) }}
        items={[{ key: 'open', label: t('sup.wo.open'), count: counts?.open }, { key: 'mine', label: t('sup.wo.mine'), count: counts?.mine },
          { key: 'closed', label: t('sup.wo.closed'), count: counts?.closed }]} />
      <section className="doc-card">
        <div className="sup-toolbar">
          <LabeledInput label={t('hr.common.search')} value={search} containerClassName="grow" onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
        </div>
        <div className="table-scroll">
          <table className="reg-table">
            <thead><tr><th>{t('sup.wo.number')}</th><th>{t('sup.doc.date')}</th><th>{t('sup.wo.fault')}</th><th>{t('sup.wo.assetOrPlace')}</th><th>{t('sup.wo.reporter')}</th><th>{t('hr.common.status')}</th></tr></thead>
            <tbody>
              {isLoading && <tr><td colSpan={6} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={6} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data?.items.length === 0 && <tr><td colSpan={6} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {data?.items.map((w) => (
                <Fragment key={w.id}>
                  <tr className="reg-row" onClick={() => setOpen(open === w.id ? null : w.id)}>
                    <td dir="ltr" className="mono">{w.number}</td><td dir="ltr">{day(w.createdAt)}</td><td>{w.description}</td>
                    <td>{w.assetNumber ? <span className="mono" dir="ltr">{w.assetNumber}</span> : w.location}</td><td>{w.reporterName ?? '—'}</td>
                    <td><WorkOrderStatusPill status={w.status} /></td>
                  </tr>
                  {open === w.id && <tr><td colSpan={6}><WorkOrderDetail w={w} onChanged={refresh} /></td></tr>}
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

/** What the fault is on: a piece of my custody, another piece named by what is written on it, or a place. */
type On = number | 'other' | 'place'

function ReportForm({ preset, onDone, onCancel }: { preset: number | null; onDone: () => Promise<void>; onCancel: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const sites = useSites()
  const [f, setF] = useState({ barcode: '', location: '', siteId: null as number | null, description: '' })
  const mine = (useQuery({ queryKey: ['supply', 'custodyOf', 'me'], queryFn: supply.myCustody, enabled: auth.hasPermission('SelfService.View'), retry: false }).data ?? [])
    .filter((a) => a.status === 'InCustody')
  const [picked, setPicked] = useState<On | null>(preset)
  const on: On = picked ?? mine[0]?.id ?? 'other'   // the list may arrive after the form
  // The piece is named before the report goes: a wrong barcode is seen here, not by the technician.
  const [code, setCode] = useState('')
  const asset = useQuery({ queryKey: ['supply', 'faultAsset', code], queryFn: () => supply.faultAsset(code), enabled: code !== '', retry: false, staleTime: 0 })
  const known = code !== '' && asset.data ? `${asset.data.itemName} · ${asset.data.assetNumber}${asset.data.holderName ? ` — ${t('sup.asset.holder')}: ${asset.data.holderName}` : ''}` : undefined
  async function submit(e: FormEvent) {
    e.preventDefault()
    try {
      const w = await supply.reportFault({
        assetId: typeof on === 'number' ? on : null, barcode: on === 'other' ? f.barcode.trim() || null : null, location: f.location || null, siteId: f.siteId, description: f.description,
      })
      toast.success(t('sup.wo.reported', { number: w.number }))
      await onDone()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }
  return (
    <form className="doc-card form-grid" onSubmit={submit} style={{ marginBottom: '1rem' }}>
      <h4 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}>{t('sup.wo.report')}</h4>
      <LabeledSelect label={t('sup.wo.on')} value={on} onChange={(e) => setPicked(e.target.value === 'other' || e.target.value === 'place' ? e.target.value : Number(e.target.value))}>
        {mine.length > 0 && <optgroup label={t('sup.common.myCustody')}>
          {mine.map((a) => <option key={a.id} value={a.id}>{a.itemName} · {a.assetNumber}{a.serialNumber ? ` · ${a.serialNumber}` : ''}</option>)}
        </optgroup>}
        <option value="other">{t('sup.wo.onOther')}</option>
        <option value="place">{t('sup.wo.onPlace')}</option>
      </LabeledSelect>
      {on === 'other' && <LabeledInput label={t('sup.wo.scanAsset')} required dir="ltr" data-scan value={f.barcode} hint={known}
        error={code !== '' && asset.isError ? apiError(asset.error, t('sup.common.notFound')) : undefined}
        onChange={(e) => { setF({ ...f, barcode: e.target.value }); setCode('') }} onBlur={() => setCode(f.barcode.trim())}
        // A scanner ends with Enter: look the piece up instead of sending a half-filled report.
        onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); setCode(f.barcode.trim()) } }} />}
      <LabeledInput label={t('sup.wo.place')} required={on === 'place'} value={f.location} onChange={(e) => setF({ ...f, location: e.target.value })} />
      {sites.length > 0 && (
        <LabeledSelect label={t('sup.count.site')} value={f.siteId ?? ''} onChange={(e) => setF({ ...f, siteId: Number(e.target.value) || null })}>
          <option value="" />{sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
        </LabeledSelect>
      )}
      <LabeledTextarea label={t('sup.wo.fault')} required value={f.description} onChange={(e) => setF({ ...f, description: e.target.value })} containerClassName="field--wide" />
      <div className="form-actions">
        <button className="btn btn-primary">{t('sup.wo.send')}</button>
        <button type="button" className="btn btn-ghost" onClick={onCancel}>{t('hr.common.cancel')}</button>
      </div>
    </form>
  )
}

function WorkOrderDetail({ w, onChanged }: { w: WorkOrderDto; onChanged: () => Promise<unknown> }) {
  const { t } = useTranslation()
  const toast = useToast()
  const { prompt } = useConfirmDialog()
  const canManage = auth.hasPermission('SupplyMaintenance.Edit')
  const employees = useSupplyEmployees(canManage)
  const parts = useItems(true).filter((i) => i.kind !== 'FixedAsset')
  const warehouses = useWarehouses()
  const stores = warehouses.filter((x) => x.kind === 'Maintenance' && x.isActive && x.isMine)
  const [m, setM] = useState({ assignee: w.assigneeEmployeeId, status: w.status as string, assessment: w.assessment ?? '' })
  const [part, setPart] = useState({ warehouseId: 0, itemId: 0, quantity: 1 })
  const storeId = part.warehouseId || stores[0]?.id || 0   // the list may arrive after the form
  const [close, setClose] = useState({ repaired: true, laborHours: '', laborCost: '0', outcome: '' })

  async function run(fn: () => Promise<unknown>, done: string) {
    try { await fn(); toast.success(t(done)); await onChanged() } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  async function cancel() {
    const reason = await prompt({ title: `${t('sup.wo.cancel')}: ${w.number}`, label: t('sup.wo.cancelReason'), required: t('sup.wo.cancelReasonRequired') })
    if (reason !== null) await run(() => supply.cancelWorkOrder(w.id, { reason, rowVersion: w.rowVersion }), 'sup.wo.cancelled')
  }

  return (
    <div className="sup-card" style={{ margin: '.25rem 0 .75rem' }}>
      {w.canCancel && <div className="row-actions" style={{ justifyContent: 'flex-end' }}><button className="btn btn-ghost btn-sm" onClick={cancel}><Ban size={14} aria-hidden /> {t('sup.wo.cancel')}</button></div>}
      {w.suggestReplacement && <p className="status-pill s-overdue" style={{ display: 'inline-block' }}>{t('sup.asset.suggestReplacement')}</p>}
      <dl className="sup-facts">
        {w.itemName && <><dt>{t('sup.item.item')}</dt><dd>{w.itemName}</dd></>}
        <dt>{t('sup.wo.assignee')}</dt><dd>{w.assigneeName ?? '—'}</dd>
        <dt>{t('sup.wo.assessment')}</dt><dd>{w.assessment ?? '—'}</dd>
        <dt>{t('sup.wo.cost')}</dt><dd>{money(w.laborCost)} + {t('sup.wo.parts')} {money(w.partsCost)}</dd>
        {w.outcome && <><dt>{t('sup.wo.outcome')}</dt><dd>{w.outcome}</dd></>}
      </dl>
      <>
          {w.canWork && (
          <form className="form-grid" style={{ marginTop: '.8rem' }} onSubmit={(e) => { e.preventDefault(); void run(() => supply.updateWorkOrder(w.id, { assigneeEmployeeId: m.assignee, status: m.status, assessment: m.assessment || null, rowVersion: w.rowVersion }), 'hr.common.saved') }}>
            {canManage && <EmployeeSelect options={employees} label={t('sup.wo.assignee')} value={m.assignee} onChange={(v) => setM({ ...m, assignee: v })} />}
            <LabeledSelect label={t('hr.common.status')} value={m.status} onChange={(e) => setM({ ...m, status: e.target.value })}>
              {['New', 'InProgress', 'AwaitingParts'].map((s) => <option key={s} value={s}>{t(`sup.woStatus.${s}`)}</option>)}
            </LabeledSelect>
            <LabeledInput label={t('sup.wo.assessment')} value={m.assessment} onChange={(e) => setM({ ...m, assessment: e.target.value })} containerClassName="field--wide" />
            <div className="form-actions"><button className="btn btn-ghost btn-sm">{t('hr.common.save')}</button></div>
          </form>
          )}
          {w.canWork && !w.canClose && <p className="muted" style={{ marginBottom: 0 }}>{t('sup.wo.whoCloses')}</p>}
          {w.canIssueParts && <form className="form-grid" style={{ marginTop: '.8rem' }} onSubmit={(e) => { e.preventDefault(); void run(() => supply.issueParts(w.id, { warehouseId: storeId, lines: [{ itemId: part.itemId, quantity: part.quantity }], rowVersion: w.rowVersion }), 'sup.wo.partsIssued') }}>
            <h4 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}><PackageMinus size={15} aria-hidden /> {t('sup.wo.issueParts')}</h4>
            {warehouses.length > 0 && stores.length === 0 && <p className="muted field--wide" style={{ margin: 0 }}>{t('sup.wo.noStore')}</p>}
            <LabeledSelect label={t('sup.req.warehouse')} value={storeId || ''} onChange={(e) => setPart({ ...part, warehouseId: Number(e.target.value) })}>
              {stores.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </LabeledSelect>
            <LabeledSelect label={t('sup.item.item')} required value={part.itemId || ''} onChange={(e) => setPart({ ...part, itemId: Number(e.target.value) })}>
              <option value="" />{parts.map((i) => <option key={i.id} value={i.id}>{i.name}</option>)}
            </LabeledSelect>
            <LabeledInput label={t('sup.doc.qty')} type="number" min={0} step="any" dir="ltr" value={part.quantity} onChange={(e) => setPart({ ...part, quantity: Number(e.target.value) })} />
            <div className="form-actions"><button className="btn btn-ghost btn-sm" disabled={!part.itemId || !storeId}>{t('sup.wo.issue')}</button></div>
          </form>}
          {w.canClose && <form className="form-grid" style={{ marginTop: '.8rem' }} onSubmit={(e) => { e.preventDefault(); void run(() => supply.closeWorkOrder(w.id, { repaired: close.repaired, laborHours: close.laborHours === '' ? null : Number(close.laborHours), laborCost: Number(close.laborCost), outcome: close.outcome, rowVersion: w.rowVersion }), 'sup.wo.closedDone') }}>
            <h4 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}><CheckCircle2 size={15} aria-hidden /> {t('sup.wo.close')}</h4>
            <Check label={t('sup.wo.repaired')} checked={close.repaired} onChange={(v) => setClose({ ...close, repaired: v })} />
            <LabeledInput label={t('sup.wo.hours')} type="number" min={0} step="0.25" dir="ltr" value={close.laborHours} onChange={(e) => setClose({ ...close, laborHours: e.target.value })} />
            <LabeledInput label={t('sup.wo.laborCost')} type="number" min={0} step="0.01" dir="ltr" value={close.laborCost} onChange={(e) => setClose({ ...close, laborCost: e.target.value })} />
            <LabeledInput label={t('sup.wo.outcome')} required value={close.outcome} onChange={(e) => setClose({ ...close, outcome: e.target.value })} containerClassName="field--wide" />
            {!close.repaired && <p className="muted field--wide" style={{ margin: 0 }}><X size={13} aria-hidden /> {t('sup.wo.disposalHint')}</p>}
            <div className="form-actions"><button className="btn btn-success btn-sm">{t('sup.wo.close')}</button></div>
          </form>}
      </>
    </div>
  )
}
