import { Fragment, useEffect, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useSearchParams } from 'react-router-dom'
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { Ban, ChevronDown, Eye, PackageCheck, Pencil, Plus, Printer, Send, Trash2, Undo2, X } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError } from '../../lib/hr'
import { day, useUnitOptions } from '../../lib/hrHooks'
import { todayHebron } from '../../lib/hrtUtils'
import {
  supply, num, money, isAssetKind, CONDITIONS, DOC_TYPES, MANUAL_DOC_TYPES,
  type AssetDto, type DocType, type DocumentDto, type SaveDocLine, type SaveDocument,
} from '../../lib/supply'
import { LabeledInput, LabeledSelect, LabeledTextarea } from '../../components/ui/labeled-input'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '../../components/ui/dropdown-menu'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { canWithdraw } from '../../lib/withdraw'
import { ApprovalTrail, PageHead } from '../hr/hrShared'
import { EmployeeSelect } from '../hr/hrtShared'
import { BarcodeInput, DocStatusPill, Folders, FrozenNote, KindPill, Pager } from './supplyShared'
import { useItems, useSupplyEmployees, useWarehouses } from '../../lib/supplyHooks'
import { focusParam } from '../../lib/notificationRoutes'
import { blobError, printPdf } from '../../lib/printPdf'

type Folder = 'all' | DocType

/** المحاضر (screen 16): every stock or custody change is a numbered document; no balance is edited directly. */
export default function DocumentsPage() {
  const { t, i18n } = useTranslation()
  const qc = useQueryClient()
  const [params, setParams] = useSearchParams()
  const [folder, setFolder] = useState<Folder>('all')
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const focus = focusParam(params, 'open')
  const [open, setOpen] = useState<number | null>(focus)
  // A notification clicked while this screen is already open.
  const [focused, setFocused] = useState(focus)
  if (focus !== focused) { setFocused(focus); if (focus) { setOpen(focus); setFolder('all'); setPage(1) } }
  const newType = params.get('new') as DocType | null
  const [form, setForm] = useState<DocumentDto | DocType | null>(newType && MANUAL_DOC_TYPES.includes(newType) ? newType : null)
  const canCreate = auth.hasPermission('SupplyDocuments.Create')
  // An issue document takes stock out: the keeper's right (QA 85).
  const writable = MANUAL_DOC_TYPES.filter((d) => d !== 'ISS' || auth.hasPermission('SupplyIssue.Edit'))
  const counts = useQuery({ queryKey: ['supply', 'docCounts'], queryFn: supply.documentCounts }).data
  const { data, isLoading, isError } = useQuery({
    queryKey: ['supply', 'documents', folder, search, page],
    queryFn: () => supply.documents({ type: folder === 'all' ? undefined : folder, search: search || undefined, page, pageSize: 25 }),
    placeholderData: keepPreviousData,
  })
  const refresh = () => qc.invalidateQueries({ queryKey: ['supply'] })
  const toast = useToast()
  async function print(id: number) {
    try { printPdf(await supply.documentFile(id)) }
    catch (err) { toast.error(await blobError(err, t('hrt.print.failed'))) }
  }
  const closeForm = () => { setForm(null); if (params.has('new')) { params.delete('new'); params.delete('asset'); setParams(params, { replace: true }) } }

  return (
    <div>
      <PageHead title={t('sup.doc.title')}>
        {canCreate && !form && (
          <DropdownMenu dir={i18n.dir()}>
            <DropdownMenuTrigger asChild>
              <button type="button" className="btn btn-primary"><Plus size={15} aria-hidden /> {t('sup.doc.new')} <ChevronDown size={14} aria-hidden /></button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end" className="w-56">
              {writable.map((d) => <DropdownMenuItem key={d} onSelect={() => setForm(d)}>{t(`sup.docType.${d}`)}</DropdownMenuItem>)}
            </DropdownMenuContent>
          </DropdownMenu>
        )}
      </PageHead>
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('sup.doc.subtitle')}</p>

      {form && (
        <DocumentForm key={typeof form === 'string' ? form : form.id} existing={typeof form === 'string' ? null : form}
          type={typeof form === 'string' ? form : form.type} presetAssetId={Number(params.get('asset')) || null}
          onDone={async (id) => { closeForm(); setOpen(id); await refresh() }} onCancel={closeForm} />
      )}

      <Folders<Folder> value={folder} onChange={(f) => { setFolder(f); setPage(1) }}
        items={[{ key: 'all', label: t('sup.doc.all'), count: counts?.total },
          ...DOC_TYPES.map((d) => ({ key: d as Folder, label: t(`sup.docType.${d}`), count: counts?.byType[d] ?? 0 }))]} />

      <section className="doc-card">
        <div className="sup-toolbar">
          <LabeledInput label={t('hr.common.search')} value={search} containerClassName="grow" onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
          <span className="muted">{data ? `${data.items.length} / ${data.totalCount}` : ''}</span>
        </div>
        <div className="table-scroll">
          <table className="reg-table">
            <thead>
              <tr>
                <th>{t('sup.doc.type')}</th><th>{t('sup.doc.number')}</th><th>{t('sup.doc.date')}</th><th>{t('sup.doc.statement')}</th>
                <th>{t('sup.doc.by')}</th><th>{t('hr.common.status')}</th><th aria-label={t('hr.common.actions')} />
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={7} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={7} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data?.items.length === 0 && <tr><td colSpan={7} className="reg-empty">
                <p style={{ margin: 0 }}>{t('hr.common.empty')}</p>
                {canCreate && !form && !search && folder !== 'all' && writable.includes(folder) && (
                  <button type="button" className="btn btn-primary btn-sm" style={{ marginTop: '.6rem' }} onClick={() => setForm(folder)}>
                    <Plus size={14} aria-hidden /> {t('sup.doc.newOf', { type: t(`sup.docType.${folder}`) })}
                  </button>
                )}
              </td></tr>}
              {data?.items.map((d) => (
                <Fragment key={d.id}>
                  <tr className="reg-row" onClick={() => setOpen(open === d.id ? null : d.id)}>
                    <td><span className="status-pill s-new">{t(`sup.docType.${d.type}`)}</span></td>
                    <td dir="ltr" className="mono">{d.number ?? '—'}</td>
                    <td dir="ltr">{day(d.docDate)}</td>
                    <td>{d.title}</td>
                    <td>{d.createdByName ?? '—'}</td>
                    <td><DocStatusPill status={d.status} /></td>
                    <td className="row-actions" onClick={(e) => e.stopPropagation()}>
                      <button className="btn btn-ghost btn-sm" title={t('sup.common.view')} aria-label={t('sup.common.view')} onClick={() => setOpen(d.id)}><Eye size={14} aria-hidden /></button>
                      <button className="btn btn-ghost btn-sm" title={t('sup.common.print')} aria-label={t('sup.common.print')}
                        onClick={() => void print(d.id)}><Printer size={14} aria-hidden /></button>
                    </td>
                  </tr>
                  {open === d.id && (
                    <tr><td colSpan={7}><DocumentDetail id={d.id} onEdit={(x) => setForm(x)} onChanged={refresh} /></td></tr>
                  )}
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

/** Details pattern: number and title, actions, info card, lines, decision. */
export function DocumentDetail({ id, onEdit, onChanged }: { id: number; onEdit?: (d: DocumentDto) => void; onChanged: () => Promise<unknown> }) {
  const { t } = useTranslation()
  const toast = useToast()
  const { confirm, prompt } = useConfirmDialog()
  const { data: d, refetch } = useQuery({ queryKey: ['supply', 'document', id], queryFn: () => supply.document(id) })
  const warehouses = useWarehouses()
  const [conditions, setConditions] = useState<Record<number, string>>({})
  if (!d) return <p className="muted">{t('hr.common.loading')}</p>
  const editable = (d.status === 'Draft' || d.status === 'Returned') && auth.hasPermission('SupplyDocuments.Create')
    && (d.type !== 'ISS' || auth.hasPermission('SupplyIssue.Edit'))
  const takes = d.type === 'RET' || d.type === 'TRF' || d.type === 'DSP'   // takes a piece from whoever holds it
  const canReceive = d.status === 'AwaitingReceipt' && auth.hasPermission('SupplyDocuments.Edit')
    && warehouses.some((w) => w.id === (d.type === 'RET' ? d.warehouseId : d.targetWarehouseId) && w.isMine)
  // An employee's returned pieces: the keeper says how they came back, or that they did not.
  const receiving = canReceive && d.type === 'RET'

  async function act(kind: 'submit' | 'cancel' | 'receive') {
    if (!await confirm({ message: t(`sup.doc.confirm.${kind}`), destructive: kind === 'cancel' })) return
    try {
      if (kind === 'submit') await supply.submitDocument(id)
      else if (kind === 'cancel') await supply.cancelDocument(id)
      else await supply.confirmReceipt(id, conditions)
      toast.success(t(`sup.doc.done.${kind}`))
      await refetch()
      await onChanged()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  async function refuse() {
    const why = await prompt({ title: `${t('sup.doc.refuseReturn')}: ${d?.number ?? ''}`, label: t('sup.doc.refuseReason'), required: t('sup.doc.refuseReasonRequired') })
    if (why === null) return
    try {
      await supply.refuseReturn(id, why)
      toast.success(t('sup.doc.refused'))
      await refetch()
      await onChanged()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  async function withdraw() {
    const why = await prompt({ title: `${t('withdraw.title')}: ${d?.number ?? ''}`, label: t('withdraw.reason'), required: t('withdraw.reasonRequired') })
    if (why === null) return
    try {
      await supply.withdrawDocument(id, why)
      toast.success(t('withdraw.done'))
      await refetch()
      await onChanged()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  return (
    <div className="sup-card" style={{ margin: '.25rem 0 .75rem' }}>
      <div style={{ display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: '.5rem', alignItems: 'center' }}>
        <h3 style={{ margin: 0 }}><span className="mono" dir="ltr">{d.number ?? t('sup.doc.draft')}</span> — {d.title}</h3>
        <div className="row-actions sup-no-print">
          {editable && onEdit && <button className="btn btn-ghost btn-sm" onClick={() => onEdit(d)}><Pencil size={14} aria-hidden /> {t('hr.common.edit')}</button>}
          {editable && <button className="btn btn-primary btn-sm" onClick={() => act('submit')}><Send size={14} aria-hidden /> {t('sup.doc.submit')}</button>}
          {editable && <button className="btn btn-ghost btn-sm" onClick={() => act('cancel')}><Ban size={14} aria-hidden /> {t('sup.doc.cancel')}</button>}
          {canWithdraw(d) && <button className="btn btn-ghost btn-sm" onClick={withdraw}><Undo2 size={14} aria-hidden /> {t('withdraw.action')}</button>}
          {receiving && <button className="btn btn-ghost btn-sm" onClick={refuse}><Ban size={14} aria-hidden /> {t('sup.doc.refuseReturn')}</button>}
          {canReceive && <button className="btn btn-primary btn-sm" onClick={() => act('receive')}><PackageCheck size={14} aria-hidden /> {t('sup.doc.confirmReceipt')}</button>}
        </div>
      </div>
      <div style={{ display: 'flex', gap: '.4rem', margin: '.6rem 0' }}>
        <span className="status-pill s-new">{t(`sup.docType.${d.type}`)}</span><DocStatusPill status={d.status} />
      </div>
      <dl className="sup-facts">
        <dt>{t('sup.doc.date')}</dt><dd dir="ltr">{day(d.docDate)}</dd>
        {d.warehouseName && <><dt>{d.type === 'RCV' || d.type === 'RET' ? t('sup.doc.toWarehouse') : t('sup.doc.fromWarehouse')}</dt><dd>{d.warehouseName}</dd></>}
        {d.targetWarehouseName && <><dt>{t('sup.doc.toWarehouse')}</dt><dd>{d.targetWarehouseName}</dd></>}
        {d.recipientName && <><dt>{t('sup.doc.recipient')}</dt><dd>{d.recipientName}</dd></>}
        {d.supplier && <><dt>{t('sup.doc.supplier')}</dt><dd>{d.supplier}{d.invoiceNumber && ` — ${t('sup.doc.invoice')} ${d.invoiceNumber}`}</dd></>}
        {d.receivedByName && <><dt>{t('sup.doc.receivedBy')}</dt><dd>{d.receivedByName}</dd></>}
        <dt>{t('sup.doc.by')}</dt><dd>{d.createdByName ?? '—'}</dd>
        {d.executedAt && <><dt>{t('sup.doc.executedAt')}</dt><dd dir="ltr">{day(d.executedAt)}</dd></>}
        {d.disposalReason && <><dt>{t('sup.doc.disposalReason')}</dt><dd>{d.disposalReason}</dd></>}
        {d.disposalCommittee && <><dt>{t('sup.doc.disposalCommittee')}</dt><dd>{d.disposalCommittee}</dd></>}
        {d.notes && <><dt>{t('hr.common.notes')}</dt><dd>{d.notes}</dd></>}
        {d.decisionNote && <><dt>{t('sup.doc.decision')}</dt><dd>{d.decisionNote}</dd></>}
      </dl>
      {d.approvalRequestId != null && <ApprovalTrail queryKey={['supply', 'documentProgress', d.id, d.status]} load={() => supply.documentProgress(d.id)} />}
      <div className="table-scroll" style={{ marginTop: '.75rem' }}>
        <table className="reg-table">
          <thead><tr><th>{t('sup.item.item')}</th><th>{t('sup.item.kind')}</th><th className="num">{t('sup.doc.qty')}</th><th>{t('sup.asset.number')}</th><th>{t('sup.asset.serial')}</th><th>{t('sup.asset.condition')}</th><th className="num">{t('sup.asset.value')}</th>{takes && <th>{t('sup.doc.from')}</th>}</tr></thead>
          <tbody>
            {d.lines.map((l) => (
              <tr key={l.id}>
                <td>{l.itemName}{l.note && <small className="muted" style={{ display: 'block' }}>{l.note}</small>}</td><td><KindPill kind={l.itemKind} /></td>
                <td className="num" style={{ color: l.quantity < 0 ? 'var(--seal)' : undefined }}>{num(l.quantity)} {l.unit}</td>
                <td dir="ltr" className="mono">{l.assetNumber ?? '—'}</td><td dir="ltr">{l.serialNumber ?? '—'}</td>
                <td>{receiving && l.assetId ? (
                  <select className="input" aria-label={t('sup.asset.condition')} value={conditions[l.id] ?? l.condition ?? 'Good'} onChange={(e) => setConditions((x) => ({ ...x, [l.id]: e.target.value }))}>
                    {CONDITIONS.map((c) => <option key={c} value={c}>{t(`sup.condition.${c}`)}</option>)}
                  </select>
                ) : l.condition ? t(`sup.condition.${l.condition}`) : '—'}</td><td className="num">{money(l.unitValue)}</td>
                {takes && <td>{l.fromName ?? '—'}</td>}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  )
}

interface LineDraft extends SaveDocLine { key: number; label?: string }
const blankLine = (key: number, itemId = 0): LineDraft => ({
  key, itemId, quantity: 1, assetId: null, serialNumber: null, barcode: null, condition: null, unitValue: null, purchaseDate: null,
  warehouseId: null, holderEmployeeId: null, holderOrgUnitId: null, note: null,
})

/** What an employee or a unit holds, so that pieces coming out of custody need not be scanned. */
function CustodyPicker({ employees, units, taken, onPick }: {
  employees: ReturnType<typeof useSupplyEmployees>; units: ReturnType<typeof useUnitOptions>; taken: (number | null)[]; onPick: (a: AssetDto[]) => void
}) {
  const { t } = useTranslation()
  const [from, setFrom] = useState<{ employeeId?: number; orgUnitId?: number }>({})
  const { data, error } = useQuery({
    queryKey: ['supply', 'custody', 'pick', from], queryFn: () => supply.custody({ ...from, includeStaff: false }), enabled: !!(from.employeeId || from.orgUnitId), retry: false,
  })
  const held = data?.assets.filter((a) => a.status === 'InCustody')
  const left = held?.filter((a) => !taken.includes(a.id)) ?? []
  return (
    <div style={{ marginBottom: '.75rem' }}>
      <div className="form-grid">
        <EmployeeSelect options={employees} label={t('sup.doc.fromEmployee')} value={from.employeeId ?? null} onChange={(v) => setFrom(v ? { employeeId: v } : {})} />
        <LabeledSelect label={t('sup.doc.fromUnit')} value={from.orgUnitId ?? ''} onChange={(e) => setFrom(e.target.value ? { orgUnitId: Number(e.target.value) } : {})}>
          <option value="" />
          {units.map((u) => <option key={u.id} value={u.id}>{u.label}</option>)}
        </LabeledSelect>
      </div>
      {error && <p className="muted">{apiError(error, t('hr.common.loadFailed'))}</p>}
      {held?.length === 0 && <p className="muted">{t('sup.custody.none')}</p>}
      {left.length > 0 && (
        <div className="row-actions" style={{ flexWrap: 'wrap', justifyContent: 'flex-start', marginTop: '.5rem' }}>
          {left.map((a) => (
            <button key={a.id} type="button" className="btn btn-ghost btn-sm" onClick={() => onPick([a])}>
              <Plus size={14} aria-hidden /> {a.itemName} <span className="mono" dir="ltr">{a.assetNumber}</span>
            </button>
          ))}
          {left.length > 1 && <button type="button" className="btn btn-ghost btn-sm" onClick={() => onPick(left)}><Plus size={14} aria-hidden /> {t('sup.doc.addAll')}</button>}
        </div>
      )}
    </div>
  )
}

/** The form pattern: fixed bar (exit, add in green), then fields, then the lines. */
function DocumentForm({ existing, type, presetAssetId, onDone, onCancel }: {
  existing: DocumentDto | null; type: DocType; presetAssetId: number | null; onDone: (id: number) => Promise<void>; onCancel: () => void
}) {
  const { t } = useTranslation()
  const toast = useToast()
  const items = useItems(type !== 'DSP' && type !== 'RET')
  const warehouses = useWarehouses().filter((w) => w.isActive)
  const units = useUnitOptions()
  const employees = useSupplyEmployees()
  const [f, setF] = useState<Omit<SaveDocument, 'lines'>>(existing
    ? { type, docDate: existing.docDate, title: existing.title, notes: existing.notes, warehouseId: existing.warehouseId, targetWarehouseId: existing.targetWarehouseId,
        recipientEmployeeId: existing.recipientEmployeeId, recipientOrgUnitId: existing.recipientOrgUnitId, supplier: existing.supplier,
        invoiceNumber: existing.invoiceNumber, receivedByName: existing.receivedByName, rowVersion: existing.rowVersion,
        disposalReason: existing.disposalReason, disposalCommittee: existing.disposalCommittee }
    : { type, docDate: todayHebron(), title: '', notes: null, warehouseId: warehouses.find((w) => w.isMine)?.id ?? null, targetWarehouseId: null,
        recipientEmployeeId: null, recipientOrgUnitId: null, supplier: null, invoiceNumber: null, receivedByName: null })
  const [lines, setLines] = useState<LineDraft[]>(existing
    ? existing.lines.map((l, i) => ({ ...l, key: i, label: l.assetNumber ? `${l.assetNumber} · ${l.itemName}${l.fromName ? ` — ${t('sup.doc.from')}: ${l.fromName}` : ''}` : undefined }))
    : [])
  const [seq, setSeq] = useState(1000)
  const [busy, setBusy] = useState(false)
  const set = (p: Partial<typeof f>) => setF((x) => ({ ...x, ...p }))
  const piece = type !== 'RCV'   // every type but receipt moves existing pieces by barcode

  // Disposal straight from an asset card: the piece is preloaded.
  useEffect(() => {
    if (!presetAssetId || existing) return
    supply.assetCard(presetAssetId).then((c) => addAssets([c.asset])).catch(() => undefined)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [presetAssetId])

  function addAssets(all: AssetDto[]) {
    const fresh = all.filter((a) => !lines.some((l) => l.assetId === a.id))
    if (fresh.length === 0) return
    // A row added and left empty gives way to the scanned piece.
    setLines((ls) => [...ls.filter((l) => l.itemId || l.assetId), ...fresh.map((a, i) => ({
      ...blankLine(seq + i, a.itemId), assetId: a.id, condition: type === 'RET' ? 'Good' : null,
      label: `${a.assetNumber} · ${a.itemName}${a.holderName ? ` — ${t('sup.doc.from')}: ${a.holderName}` : ''}`,
    }))])
    setSeq((s) => s + fresh.length)
  }
  const patch = (key: number, p: Partial<LineDraft>) => setLines((ls) => ls.map((l) => (l.key === key ? { ...l, ...p } : l)))
  const kindOf = (itemId: number) => items.find((i) => i.id === itemId)?.kind

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      const saved = await supply.saveDocument(existing?.id ?? null, {
        ...f, lines: lines.map((l): SaveDocLine => ({
          itemId: l.itemId, quantity: l.quantity, assetId: l.assetId, serialNumber: l.serialNumber, barcode: l.barcode, condition: l.condition,
          unitValue: l.unitValue, purchaseDate: l.purchaseDate, warehouseId: l.warehouseId, holderEmployeeId: l.holderEmployeeId,
          holderOrgUnitId: l.holderOrgUnitId, note: l.note,
        })),
      })
      toast.success(t('hr.common.saved'))
      await onDone(saved.id)
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  // What the warehouse holds, beside each quantity taken out of it.
  const takesStock = type === 'ISS' || type === 'MOV' || type === 'DSP'
  const { data: available } = useQuery({
    queryKey: ['supply', 'available', f.warehouseId], queryFn: () => supply.available(f.warehouseId!), enabled: takesStock && !!f.warehouseId,
  })
  const needsWarehouse = type !== 'TRF'
  const needsRecipient = type === 'ISS' || type === 'TRF'

  return (
    <form className="doc-card" onSubmit={submit} style={{ marginBottom: '1rem' }}>
      <div className="row-actions" style={{ justifyContent: 'space-between', borderBottom: '1px solid var(--line)', paddingBottom: '.6rem', marginBottom: '.8rem' }}>
        <h4 className="detail-h3" style={{ margin: 0 }}>{existing ? `${t('hr.common.edit')} — ${existing.number ?? ''}` : t(`sup.doc.new${type}`, { defaultValue: t(`sup.docType.${type}`) })}</h4>
        <div className="row-actions">
          <button type="button" className="btn btn-ghost" onClick={onCancel}><X size={15} aria-hidden /> {t('hr.common.cancel')}</button>
          <button className="btn btn-success" disabled={busy || lines.length === 0}><Plus size={15} aria-hidden /> {t('hr.common.save')}</button>
        </div>
      </div>
      <div className="form-grid">
        <LabeledInput label={t('sup.doc.statement')} required hint={t('sup.doc.statementHint')} value={f.title} onChange={(e) => set({ title: e.target.value })} containerClassName="field--wide" />
        <LabeledInput label={t('sup.doc.date')} type="date" dir="ltr" required value={f.docDate} onChange={(e) => set({ docDate: e.target.value })} />
        {needsWarehouse && (
          <LabeledSelect label={type === 'RCV' || type === 'RET' ? t('sup.doc.toWarehouse') : t('sup.doc.fromWarehouse')} required value={f.warehouseId ?? ''}
            onChange={(e) => set({ warehouseId: e.target.value ? Number(e.target.value) : null })}>
            <option value="" />
            {warehouses.filter((w) => w.isMine).map((w) => <option key={w.id} value={w.id}>{w.name}</option>)}
          </LabeledSelect>
        )}
        {type === 'MOV' && (
          <LabeledSelect label={t('sup.doc.toWarehouse')} required value={f.targetWarehouseId ?? ''} onChange={(e) => set({ targetWarehouseId: e.target.value ? Number(e.target.value) : null })}>
            <option value="" />
            {warehouses.filter((w) => w.id !== f.warehouseId).map((w) => <option key={w.id} value={w.id}>{w.name}</option>)}
          </LabeledSelect>
        )}
        <FrozenNote warehouses={warehouses} ids={[needsWarehouse ? f.warehouseId : null, type === 'MOV' ? f.targetWarehouseId : null]} />
        {type === 'RCV' && (
          <>
            <LabeledInput label={t('sup.doc.supplier')} required value={f.supplier ?? ''} onChange={(e) => set({ supplier: e.target.value })} />
            <LabeledInput label={t('sup.doc.invoice')} dir="ltr" value={f.invoiceNumber ?? ''} onChange={(e) => set({ invoiceNumber: e.target.value })} />
          </>
        )}
        {needsRecipient && (
          <>
            <EmployeeSelect options={employees} label={t('sup.doc.recipientEmployee')} value={f.recipientEmployeeId} onChange={(v) => set({ recipientEmployeeId: v, recipientOrgUnitId: type === 'TRF' && v ? null : f.recipientOrgUnitId })} />
            <LabeledSelect label={t('sup.doc.recipientUnit')} value={f.recipientOrgUnitId ?? ''}
              onChange={(e) => set({ recipientOrgUnitId: e.target.value ? Number(e.target.value) : null, recipientEmployeeId: type === 'TRF' && e.target.value ? null : f.recipientEmployeeId })}>
              <option value="" />
              {units.map((u) => <option key={u.id} value={u.id}>{u.label}</option>)}
            </LabeledSelect>
          </>
        )}
        {(type === 'ISS' || type === 'RET') && (
          <LabeledInput label={t('sup.doc.receivedBy')} required={type === 'ISS'} value={f.receivedByName ?? ''} onChange={(e) => set({ receivedByName: e.target.value })} />
        )}
        {type === 'DSP' && (
          <>
            <LabeledInput label={t('sup.doc.disposalReason')} required maxLength={500} value={f.disposalReason ?? ''} onChange={(e) => set({ disposalReason: e.target.value })} containerClassName="field--wide" />
            <LabeledInput label={t('sup.doc.disposalCommittee')} hint={t('sup.doc.disposalCommitteeHint')} maxLength={500} value={f.disposalCommittee ?? ''} onChange={(e) => set({ disposalCommittee: e.target.value })} containerClassName="field--wide" />
          </>
        )}
        <LabeledTextarea label={t('hr.common.notes')} value={f.notes ?? ''} onChange={(e) => set({ notes: e.target.value })} containerClassName="field--wide" />
      </div>

      <h4 className="detail-h3">{t('sup.doc.lines')}</h4>
      {(type === 'RET' || type === 'TRF') && <CustodyPicker employees={employees} units={units} taken={lines.map((l) => l.assetId)} onPick={addAssets} />}
      {piece && <BarcodeInput onAsset={(a) => addAssets([a])} />}
      <div className="table-scroll sup-lines" style={{ marginTop: '.5rem' }}>
        <table className="reg-table">
          <thead>
            <tr>
              <th>{t('sup.item.item')}</th><th className="num">{t('sup.doc.qty')}</th>
              {type === 'RCV' && <><th>{t('sup.asset.serial')}</th><th>{t('sup.common.barcode')}</th><th>{t('sup.asset.condition')}</th><th>{t('sup.doc.unitPrice')}</th></>}
              {type === 'RET' && <th>{t('sup.asset.condition')}</th>}
              <th aria-label={t('hr.common.actions')} />
            </tr>
          </thead>
          <tbody>
            {lines.length === 0 && <tr><td colSpan={7} className="reg-empty">{piece ? t('sup.doc.scanOrAdd') : t('sup.doc.addLines')}</td></tr>}
            {lines.map((l) => {
              const asset = isAssetKind(kindOf(l.itemId))
              return (
                <tr key={l.key}>
                  <td>
                    {l.assetId ? <span>{l.label}</span> : (
                      <select className="input" aria-label={t('sup.item.item')} value={l.itemId || ''} onChange={(e) => patch(l.key, { itemId: Number(e.target.value) })}>
                        <option value="" />
                        {items.filter((i) => type === 'RCV' || !isAssetKind(i.kind)).map((i) => <option key={i.id} value={i.id}>{i.code} · {i.name}</option>)}
                      </select>
                    )}
                  </td>
                  <td className="num">
                    {asset ? '1' : <input className="input" type="number" min={0} step="any" dir="ltr" aria-label={t('sup.doc.qty')} value={l.quantity}
                      onChange={(e) => patch(l.key, { quantity: Number(e.target.value) })} />}
                    {!asset && takesStock && available && l.itemId > 0 && (
                      <small style={{ display: 'block', color: l.quantity > (available[l.itemId] ?? 0) ? 'var(--seal)' : 'var(--muted)' }}>
                        {t('sup.doc.inStock', { qty: num(available[l.itemId] ?? 0) })}
                      </small>
                    )}
                  </td>
                  {type === 'RCV' && (
                    <>
                      <td>{asset ? <input className="input" dir="ltr" aria-label={t('sup.asset.serial')} value={l.serialNumber ?? ''} onChange={(e) => patch(l.key, { serialNumber: e.target.value || null })} /> : '—'}</td>
                      <td>{asset ? <input className="input" dir="ltr" maxLength={64} aria-label={t('sup.common.barcode')} placeholder={t('sup.doc.barcodeAuto')} value={l.barcode ?? ''} onChange={(e) => patch(l.key, { barcode: e.target.value || null })} /> : '—'}</td>
                      <td>{asset ? (
                        <select className="input" aria-label={t('sup.asset.condition')} value={l.condition ?? 'Good'} onChange={(e) => patch(l.key, { condition: e.target.value })}>
                          {CONDITIONS.map((c) => <option key={c} value={c}>{t(`sup.condition.${c}`)}</option>)}
                        </select>) : '—'}</td>
                      <td><input className="input" type="number" min={0} step="0.01" dir="ltr" aria-label={t('sup.doc.unitPrice')} value={l.unitValue ?? ''}
                        onChange={(e) => patch(l.key, { unitValue: e.target.value === '' ? null : Number(e.target.value) })} />
                        {asset && !l.unitValue && (
                          <input className="input" style={{ marginTop: '.3rem' }} maxLength={500} required aria-label={t('sup.doc.noValueReason')} placeholder={t('sup.doc.noValueReason')}
                            value={l.note ?? ''} onChange={(e) => patch(l.key, { note: e.target.value || null })} />
                        )}</td>
                    </>
                  )}
                  {type === 'RET' && (
                    <td>{l.assetId ? (
                      <select className="input" aria-label={t('sup.asset.condition')} value={l.condition ?? 'Good'} onChange={(e) => patch(l.key, { condition: e.target.value })}>
                        {CONDITIONS.map((c) => <option key={c} value={c}>{t(`sup.condition.${c}`)}</option>)}
                      </select>) : '—'}</td>
                  )}
                  <td className="row-actions">
                    {type === 'RCV' && asset && (
                      <button type="button" className="btn btn-ghost btn-sm" title={t('sup.doc.duplicatePiece')} aria-label={t('sup.doc.duplicatePiece')}
                        onClick={() => { setLines((ls) => [...ls, { ...l, key: seq, serialNumber: null, barcode: null }]); setSeq((s) => s + 1) }}><Plus size={14} aria-hidden /></button>
                    )}
                    <button type="button" className="btn btn-ghost btn-sm" title={t('sup.common.remove')} aria-label={t('sup.common.remove')}
                      onClick={() => setLines((ls) => ls.filter((x) => x.key !== l.key))}><Trash2 size={14} aria-hidden /></button>
                  </td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>
      {type !== 'TRF' && (
        <button type="button" className="btn btn-ghost" style={{ marginTop: '.5rem' }} onClick={() => { setLines((ls) => [...ls, blankLine(seq)]); setSeq((s) => s + 1) }}>
          <Plus size={14} aria-hidden /> {t('sup.doc.addItem')}
        </button>
      )}
    </form>
  )
}
