import { Fragment, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useSearchParams } from 'react-router-dom'
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { Ban, CheckCircle2, PackageMinus, PackageSearch, Plus, TriangleAlert, Wrench, X } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError } from '../../lib/hr'
import { day, useSites } from '../../lib/hrHooks'
import { supply, money, num, type WorkOrderDto } from '../../lib/supply'
import { LabeledInput, LabeledSelect, LabeledTextarea } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { EmployeeSelect } from '../hr/hrtShared'
import { Folders, Pager, WorkOrderStatusPill } from './supplyShared'
import { useItems, useWarehouses } from '../../lib/supplyHooks'
import { focusParam } from '../../lib/notificationRoutes'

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
  // The order a notification is about, whichever tab it would be under (QA 88).
  const focus = focusParam(params, 'open')
  const focused = useQuery({ queryKey: ['supply', 'workOrder', focus], queryFn: () => supply.workOrder(focus!), enabled: focus !== null, retry: false, staleTime: 0 })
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
      {focus !== null && (
        <section className="doc-card" style={{ marginBottom: '1rem' }}>
          <div className="row-actions" style={{ justifyContent: 'space-between' }}>
            <h4 className="detail-h3" style={{ margin: 0 }}>
              {focused.data ? <><span className="mono" dir="ltr">{focused.data.number}</span> · {focused.data.description} <WorkOrderStatusPill status={focused.data.status} /></>
                : t(focused.isError ? 'hr.common.loadFailed' : 'hr.common.loading')}
            </h4>
            <button className="btn btn-ghost btn-sm" onClick={() => setParams({}, { replace: true })}><X size={14} aria-hidden /> {t('sup.wo.showAll')}</button>
          </div>
          {focused.data && <WorkOrderDetail key={focused.data.rowVersion} w={focused.data} onChanged={refresh} />}
        </section>
      )}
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
                  {open === w.id && <tr><td colSpan={6}><WorkOrderDetail key={w.rowVersion} w={w} onChanged={refresh} /></td></tr>}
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
  const employees = useQuery({ queryKey: ['supply', 'technicians'], queryFn: supply.technicians, enabled: canManage, staleTime: 60_000 }).data ?? []
  const parts = useItems(true).filter((i) => i.kind !== 'FixedAsset')
  const warehouses = useWarehouses()
  const stores = warehouses.filter((x) => x.kind === 'Maintenance' && x.isActive && x.isMine)
  const [m, setM] = useState({ assignee: w.assigneeEmployeeId, status: w.status as string, assessment: w.assessment ?? '' })
  const [part, setPart] = useState({ warehouseId: 0, itemId: 0, quantity: 1 })
  const storeId = part.warehouseId || stores[0]?.id || 0   // the list may arrive after the form
  const [close, setClose] = useState({ repaired: null as boolean | null, laborHours: '', laborCost: '0', outcome: '' })

  async function run(fn: () => Promise<unknown>, done: string) {
    try { await fn(); toast.success(t(done)); await onChanged() } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  async function cancel() {
    const reason = await prompt({ title: `${t('sup.wo.cancel')}: ${w.number}`, label: t('sup.wo.cancelReason'), required: t('sup.wo.cancelReasonRequired') })
    if (reason !== null) await run(() => supply.cancelWorkOrder(w.id, { reason, rowVersion: w.rowVersion }), 'sup.wo.cancelled')
  }

  async function shortage() {
    const note = await prompt({ title: `${t('sup.wo.reportShortage')}: ${w.number}`, label: t('sup.wo.shortageLabel'), required: t('sup.wo.shortageRequired') })
    if (note !== null) await run(() => supply.reportShortage(w.id, { note, rowVersion: w.rowVersion }), 'sup.wo.shortageSent')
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
      {w.shortageNote && (
        <p role="status" style={{ border: '1px solid var(--warn)', borderRadius: 8, padding: '.5rem .7rem', margin: '.8rem 0 0' }}>
          <TriangleAlert size={14} aria-hidden /> <strong>{t('sup.wo.shortage')}</strong> ({day(w.shortageAt)}): {w.shortageNote}
        </p>
      )}
      <Parts w={w} />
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
          {w.canWork && <NeedsForm w={w} items={parts} onSave={(lines) => run(() => supply.requestParts(w.id, { lines, rowVersion: w.rowVersion }), 'sup.wo.needsSent')} />}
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
            <div className="form-actions"><button className="btn btn-ghost btn-sm" disabled={!part.itemId || !storeId}>{t('sup.wo.issue')}</button>
              <button type="button" className="btn btn-ghost btn-sm" onClick={shortage}>{t('sup.wo.reportShortage')}</button></div>
          </form>}
          {w.canClose && <form className="form-grid" style={{ marginTop: '.8rem' }} onSubmit={(e) => { e.preventDefault(); void run(() => supply.closeWorkOrder(w.id, { repaired: close.repaired, laborHours: close.laborHours === '' ? null : Number(close.laborHours), laborCost: Number(close.laborCost), outcome: close.outcome, rowVersion: w.rowVersion }), 'sup.wo.closedDone') }}>
            <h4 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}><CheckCircle2 size={15} aria-hidden /> {t('sup.wo.close')}</h4>
            <fieldset className="field--wide" style={{ display: 'flex', flexWrap: 'wrap', gap: '1.2rem', border: 0, padding: 0, margin: 0 }}>
              <legend className="muted" style={{ fontSize: '.8rem' }}>{t('sup.wo.result')} *</legend>
              {[true, false].map((v) => (
                <label key={String(v)} style={{ display: 'inline-flex', gap: '.4rem', alignItems: 'center' }}>
                  <input type="radio" name={`result-${w.id}`} required checked={close.repaired === v} onChange={() => setClose({ ...close, repaired: v })} />
                  {t(v ? 'sup.wo.repaired' : 'sup.wo.notRepaired')}
                </label>
              ))}
            </fieldset>
            <LabeledInput label={t('sup.wo.hours')} type="number" min={0} step="0.25" dir="ltr" value={close.laborHours} onChange={(e) => setClose({ ...close, laborHours: e.target.value })} />
            <LabeledInput label={t('sup.wo.laborCost')} type="number" min={0} step="0.01" dir="ltr" value={close.laborCost} onChange={(e) => setClose({ ...close, laborCost: e.target.value })} />
            <LabeledInput label={t('sup.wo.outcome')} required value={close.outcome} onChange={(e) => setClose({ ...close, outcome: e.target.value })} containerClassName="field--wide" />
            {close.repaired === false && <p className="muted field--wide" style={{ margin: 0 }}><X size={13} aria-hidden /> {t('sup.wo.disposalHint')}</p>}
            <div className="form-actions"><button className="btn btn-success btn-sm">{t('sup.wo.close')}</button></div>
          </form>}
      </>
    </div>
  )
}

/** What was asked for and what was given, with the document it went out by. */
function Parts({ w }: { w: WorkOrderDto }) {
  const { t } = useTranslation()
  if (w.requestedParts.length === 0 && w.issuedParts.length === 0) return null
  return (
    <div className="table-scroll" style={{ marginTop: '.8rem' }}>
      {w.requestedParts.length > 0 && (
        <table className="reg-table">
          <thead><tr><th>{t('sup.wo.needs')}</th><th className="num">{t('sup.doc.qty')}</th><th className="num">{t('sup.wo.given')}</th><th>{t('sup.wo.inStores')}</th></tr></thead>
          <tbody>
            {w.requestedParts.map((p) => (
              <tr key={p.itemId}>
                <td>{p.itemName}</td><td className="num">{num(p.quantity)} {p.unit}</td><td className="num">{num(p.issued)}</td>
                <td>{p.stores === null ? '—' : p.stores.length === 0 ? <span style={{ color: 'var(--seal)' }}>{t('sup.wo.nowhere')}</span>
                  : p.stores.map((s) => `${s.warehouseName}: ${num(s.quantity)}`).join('، ')}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {w.issuedParts.length > 0 && (
        <table className="reg-table" style={{ marginTop: '.5rem' }}>
          <thead><tr><th>{t('sup.wo.issuedParts')}</th><th className="num">{t('sup.doc.qty')}</th><th>{t('sup.wo.issueDoc')}</th><th>{t('sup.doc.date')}</th></tr></thead>
          <tbody>
            {w.issuedParts.map((p, i) => (
              <tr key={i}><td>{p.itemName}</td><td className="num">{num(p.quantity)} {p.unit}</td><td className="mono" dir="ltr">{p.documentNumber ?? '—'}</td><td dir="ltr">{day(p.date)}</td></tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  )
}

/** The technician's list of what the repair needs. It says the whole need: sent again, it replaces the one before. */
function NeedsForm({ w, items, onSave }: { w: WorkOrderDto; items: { id: number; name: string; unit: string }[]; onSave: (lines: { itemId: number; quantity: number }[]) => Promise<void> }) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(false)
  const [lines, setLines] = useState(() => w.requestedParts.length > 0 ? w.requestedParts.map((p) => ({ itemId: p.itemId, quantity: p.quantity })) : [{ itemId: 0, quantity: 1 }])
  const set = (i: number, patch: Partial<{ itemId: number; quantity: number }>) => setLines((all) => all.map((l, j) => (j === i ? { ...l, ...patch } : l)))
  if (!open) return <div className="row-actions" style={{ marginTop: '.8rem' }}><button type="button" className="btn btn-ghost btn-sm" onClick={() => setOpen(true)}><PackageSearch size={14} aria-hidden /> {t(w.requestedParts.length > 0 ? 'sup.wo.editNeeds' : 'sup.wo.askParts')}</button></div>
  return (
    <form className="sup-card" style={{ marginTop: '.8rem' }} onSubmit={(e) => { e.preventDefault(); void onSave(lines.filter((l) => l.itemId > 0)) }}>
      <h4 className="detail-h3" style={{ marginTop: 0 }}><PackageSearch size={15} aria-hidden /> {t('sup.wo.askParts')}</h4>
      {lines.map((l, i) => (
        <div key={i} className="form-grid" style={{ marginBottom: '.4rem' }}>
          <LabeledSelect label={t('sup.item.item')} required value={l.itemId || ''} onChange={(e) => set(i, { itemId: Number(e.target.value) })}>
            <option value="" />{items.map((x) => <option key={x.id} value={x.id}>{x.name} ({x.unit})</option>)}
          </LabeledSelect>
          <div className="row-actions">
            <LabeledInput label={t('sup.doc.qty')} type="number" min={0} step="any" dir="ltr" required value={l.quantity} onChange={(e) => set(i, { quantity: Number(e.target.value) })} />
            {lines.length > 1 && <button type="button" className="btn btn-ghost btn-sm" aria-label={t('hr.common.delete')} onClick={() => setLines((all) => all.filter((_, j) => j !== i))}><X size={14} aria-hidden /></button>}
          </div>
        </div>
      ))}
      <div className="form-actions">
        <button type="button" className="btn btn-ghost btn-sm" disabled={lines.some((l) => l.itemId === 0)} title={lines.some((l) => l.itemId === 0) ? t('sup.wo.fillFirst') : undefined}
          onClick={() => setLines((all) => [...all, { itemId: 0, quantity: 1 }])}><Plus size={14} aria-hidden /> {t('hr.common.add')}</button>
        <button className="btn btn-primary btn-sm" disabled={!lines.some((l) => l.itemId > 0)}>{t('sup.wo.sendNeeds')}</button>
        <button type="button" className="btn btn-ghost btn-sm" onClick={() => setOpen(false)}>{t('hr.common.cancel')}</button>
      </div>
    </form>
  )
}
