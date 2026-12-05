import { useEffect, useState, useCallback, useMemo, useRef, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useSites } from '../lib/hrHooks'
import { Pencil, Trash2 } from 'lucide-react'
import { motion } from 'motion/react'
import { AxiosError } from 'axios'
import { auth } from '../lib/auth'
import {
  organization, ORG_UNIT_TYPES,
  type InstitutionDto, type OrgUnitDto, type PositionDto,
} from '../lib/organization'
import { useExcelTable, type ColumnDef } from './ui/use-excel-table'
import { LabeledInput, LabeledSelect } from './ui/labeled-input'
import { ColumnHeaderMenu } from './ui/column-filter'
import { useToast } from './toast'
import { useConfirmDialog } from './ui/confirm-dialog'
import OrgStructureImport from './OrgStructureImport'
import OrgStructureView from './org/OrgStructureView'
import '../pages/documents/documents.css'
import '../pages/settings/settings.css'

const errOf = (err: unknown, fallback: string) =>
  (err as AxiosError<{ error?: string }>).response?.data?.error ?? fallback

interface UnitForm { name: string; nameEn: string; code: string; type: number; sortOrder: number; parentId: number | ''; isActive: boolean; managerPositionId: number | ''; siteId: number | '' }
const EMPTY_UNIT: UnitForm = { name: '', nameEn: '', code: '', type: 2, sortOrder: 0, parentId: '', isActive: true, managerPositionId: '', siteId: '' }

interface PosForm { title: string; code: string; rank: number; isActive: boolean }
const EMPTY_POS: PosForm = { title: '', code: '', rank: 0, isActive: true }

export default function OrganizationSettings() {
  const toast = useToast()
  const { confirm } = useConfirmDialog()
  const canEdit = auth.hasPermission('Organization.Edit')
  const canDelete = auth.hasPermission('Organization.Delete')

  const [institutions, setInstitutions] = useState<InstitutionDto[]>([])
  const [institutionId, setInstitutionId] = useState<number | null>(null)
  const [units, setUnits] = useState<OrgUnitDto[]>([])
  const [selectedUnit, setSelectedUnit] = useState<OrgUnitDto | null>(null)
  const [positions, setPositions] = useState<PositionDto[]>([])

  const [unitForm, setUnitForm] = useState<UnitForm>(EMPTY_UNIT)
  const { t } = useTranslation()
  const sites = useSites()
  // Seats of the unit being edited: the manager seat must be one of them.
  const [unitSeats, setUnitSeats] = useState<PositionDto[]>([])
  const [unitEditId, setUnitEditId] = useState<number | null>(null)
  const [posForm, setPosForm] = useState<PosForm>(EMPTY_POS)
  const [posEditId, setPosEditId] = useState<number | null>(null)
  const [busy, setBusy] = useState(false)
  // Reloads the structure view after anything on this page changes a unit or a seat.
  const [treeKey, setTreeKey] = useState(0)
  const refreshTree = () => setTreeKey((k) => k + 1)
  const unitFormRef = useRef<HTMLFormElement>(null)
  const seatsRef = useRef<HTMLDivElement>(null)

  // "Parent ← grandparent …" labels: names repeat across the tree (each crossing has its own HR
  // section), so a bare name in the parent picker is ambiguous.
  const unitPath = useMemo(() => {
    const byId = new Map(units.map((u) => [u.id, u]))
    const label = new Map<number, string>()
    for (const u of units) {
      const names: string[] = []
      const seen = new Set<number>()
      for (let cur: OrgUnitDto | undefined = u; cur && !seen.has(cur.id) && names.length < 4; cur = cur.parentId != null ? byId.get(cur.parentId) : undefined) {
        seen.add(cur.id); names.push(cur.name)
      }
      label.set(u.id, names.join(' ← '))
    }
    return label
  }, [units])

  const loadInstitutions = useCallback(async () => {
    try {
      const list = await organization.institutions()
      setInstitutions(list)
      setInstitutionId((cur) => cur ?? list[0]?.id ?? null)
    } catch { toast.error(t('orgAdmin.loadInstitutionsFailed')) }
  }, [toast, t])

  const loadUnits = useCallback(async (instId: number | null) => {
    if (instId == null) { setUnits([]); return }
    try { setUnits(await organization.orgUnits(instId)) }
    catch { toast.error(t('orgAdmin.loadUnitsFailed')) }
  }, [toast, t])

  const loadPositions = useCallback(async (unitId: number | null) => {
    if (unitId == null) { setPositions([]); return }
    try { setPositions(await organization.positions(unitId)) }
    catch { toast.error(t('orgAdmin.loadSeatsFailed')) }
  }, [toast, t])

  useEffect(() => { loadInstitutions() }, [loadInstitutions])
  useEffect(() => { loadUnits(institutionId) }, [institutionId, loadUnits])
  useEffect(() => { loadPositions(selectedUnit?.id ?? null) }, [selectedUnit, loadPositions])

  // ── departments (org units) ──
  const setU = <K extends keyof UnitForm>(k: K, v: UnitForm[K]) => setUnitForm((f) => ({ ...f, [k]: v }))
  function resetUnit() { setUnitForm(EMPTY_UNIT); setUnitEditId(null) }
  function editUnit(u: OrgUnitDto) {
    setUnitEditId(u.id)
    const typeNum = ORG_UNIT_TYPES.find((x) => x.name === u.type)?.v ?? 2
    setUnitForm({ name: u.name, nameEn: u.nameEn ?? '', code: u.code ?? '', type: typeNum,
      sortOrder: u.sortOrder, parentId: u.parentId ?? '', isActive: u.isActive,
      managerPositionId: u.managerPositionId ?? '', siteId: u.siteId ?? '' })
    organization.positions(u.id).then(setUnitSeats).catch(() => setUnitSeats([]))
    requestAnimationFrame(() => unitFormRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' }))
  }

  function selectUnitById(id: number) {
    const u = units.find((x) => x.id === id)
    if (!u) return
    setSelectedUnit(u)
    requestAnimationFrame(() => seatsRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' }))
  }

  async function submitUnit(e: FormEvent) {
    e.preventDefault()
    if (institutionId == null) { toast.error(t('orgAdmin.pickInstitution')); return }
    if (!unitForm.name.trim()) { toast.error(t('orgAdmin.unitNameRequired')); return }
    const base = {
      parentId: unitForm.parentId === '' ? null : Number(unitForm.parentId),
      name: unitForm.name.trim(), nameEn: unitForm.nameEn.trim() || null,
      code: unitForm.code.trim() || null, type: Number(unitForm.type), sortOrder: Number(unitForm.sortOrder) || 0,
      managerPositionId: unitForm.managerPositionId === '' ? null : Number(unitForm.managerPositionId),
      siteId: unitForm.siteId === '' ? null : Number(unitForm.siteId),
    }
    setBusy(true)
    try {
      if (unitEditId) { await organization.updateOrgUnit(unitEditId, { ...base, isActive: unitForm.isActive }); toast.success(t('orgAdmin.unitSaved')) }
      else { await organization.createOrgUnit({ ...base, institutionId }); toast.success(t('orgAdmin.unitAdded')) }
      resetUnit(); await loadUnits(institutionId); refreshTree()
    } catch (err) { toast.error(errOf(err, t('orgAdmin.unitSaveFailed'))) }
    finally { setBusy(false) }
  }

  async function removeUnit(u: OrgUnitDto) {
    if (!(await confirm({ message: t('orgAdmin.confirmDeleteUnit', { name: u.name }), destructive: true }))) return
    setBusy(true)
    try {
      await organization.deleteOrgUnit(u.id)
      if (unitEditId === u.id) resetUnit()
      if (selectedUnit?.id === u.id) setSelectedUnit(null)
      await loadUnits(institutionId); refreshTree(); toast.success(t('orgAdmin.unitDeleted'))
    } catch (err) { toast.error(errOf(err, t('orgAdmin.unitDeleteFailed'))) }
    finally { setBusy(false) }
  }

  // ── employees (positions) ──
  const setP = <K extends keyof PosForm>(k: K, v: PosForm[K]) => setPosForm((f) => ({ ...f, [k]: v }))
  function resetPos() { setPosForm(EMPTY_POS); setPosEditId(null) }
  function editPos(p: PositionDto) {
    setPosEditId(p.id)
    setPosForm({ title: p.title, code: p.code ?? '', rank: p.rank, isActive: p.isActive })
  }

  async function submitPos(e: FormEvent) {
    e.preventDefault()
    if (!selectedUnit) { toast.error(t('orgAdmin.pickUnit')); return }
    if (!posForm.title.trim()) { toast.error(t('orgAdmin.seatTitleRequired')); return }
    const body = { title: posForm.title.trim(), code: posForm.code.trim() || null, orgUnitId: selectedUnit.id, rank: Number(posForm.rank) || 0 }
    setBusy(true)
    try {
      if (posEditId) { await organization.updatePosition(posEditId, { ...body, isActive: posForm.isActive }); toast.success(t('orgAdmin.seatSaved')) }
      else { await organization.createPosition(body); toast.success(t('orgAdmin.seatAdded')) }
      resetPos(); await loadPositions(selectedUnit.id); refreshTree()
    } catch (err) { toast.error(errOf(err, t('orgAdmin.seatSaveFailed'))) }
    finally { setBusy(false) }
  }

  async function removePos(p: PositionDto) {
    if (!(await confirm({ message: t('orgAdmin.confirmDeleteSeat', { name: p.title }), destructive: true }))) return
    setBusy(true)
    try { await organization.deletePosition(p.id); if (posEditId === p.id) resetPos(); await loadPositions(selectedUnit?.id ?? null); refreshTree(); toast.success(t('orgAdmin.seatDeleted')) }
    catch (err) { toast.error(errOf(err, t('orgAdmin.seatDeleteFailed'))) }
    finally { setBusy(false) }
  }



  // Excel-style headers for the positions table.
  const posCols = useMemo<ColumnDef<PositionDto>[]>(() => [
    { key: 'title',    accessor: (p) => p.title },
    { key: 'code',     accessor: (p) => p.code ?? '—' },
    { key: 'rank',     accessor: (p) => String(p.rank), sortValue: (p) => p.rank },
    { key: 'occupant', accessor: (p) => p.currentOccupantName ?? t('orgView.vacant') },
    { key: 'status',   accessor: (p) => (p.isActive ? t('orgAdmin.active') : t('orgAdmin.inactive')) },
  ], [t])
  const { viewRows: posRows, getColumnProps: posCol } = useExcelTable(positions, posCols)

  return (
    <motion.section className="doc-card" initial={{ opacity: 0, y: 12 }} animate={{ opacity: 1, y: 0 }}>
      <h3 className="detail-h3">{t('orgAdmin.title')}</h3>
      <p className="muted">{t('orgAdmin.subtitle')}</p>

      <div style={{ maxWidth: 320 }}>
        <LabeledSelect label={t('orgAdmin.institution')} value={institutionId ?? ''}
          onChange={(e) => { setInstitutionId(e.target.value ? Number(e.target.value) : null); setSelectedUnit(null) }}>
          {institutions.length === 0 && <option value="">{t('orgAdmin.noInstitutions')}</option>}
          {institutions.map((i) => <option key={i.id} value={i.id}>{i.name}</option>)}
        </LabeledSelect>
      </div>

      {canEdit && auth.hasPermission('Organization.Create') && (
        <OrgStructureImport onImported={() => { void loadUnits(institutionId); refreshTree() }} />
      )}

      {/* Departments: the structure as a tree table or a chart */}
      <OrgStructureView institutionId={institutionId} refreshKey={treeKey} selectedId={selectedUnit?.id ?? null}
        onSelect={selectUnitById}
        onEdit={canEdit ? (id) => { const u = units.find((x) => x.id === id); if (u) editUnit(u) } : undefined}
        onDelete={canDelete ? (id) => { const u = units.find((x) => x.id === id); if (u) void removeUnit(u) } : undefined}
        canExport={canEdit} />

      {canEdit && (
        <form ref={unitFormRef} className="form-grid" onSubmit={submitUnit} style={{ marginTop: '1rem' }}>
          <h4 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}>{unitEditId ? t('orgAdmin.editUnit') : t('orgAdmin.addUnit')}</h4>
          <LabeledInput label={t('orgAdmin.name')} required value={unitForm.name} onChange={(e) => setU('name', e.target.value)} />
          <LabeledInput label={t('orgAdmin.nameEn')} dir="ltr" value={unitForm.nameEn} onChange={(e) => setU('nameEn', e.target.value)} />
          <LabeledSelect label={t('orgAdmin.type')} value={unitForm.type} onChange={(e) => setU('type', Number(e.target.value))}>
            {ORG_UNIT_TYPES.map((x) => <option key={x.v} value={x.v}>{t(`orgUnitType.${x.name}`)}</option>)}
          </LabeledSelect>
          <LabeledSelect label={t('orgAdmin.parent')} value={unitForm.parentId} onChange={(e) => setU('parentId', e.target.value === '' ? '' : Number(e.target.value))}>
            <option value="">—</option>
            {units.filter((u) => u.id !== unitEditId)
              .sort((a, b) => (unitPath.get(a.id) ?? a.name).localeCompare(unitPath.get(b.id) ?? b.name, 'ar'))
              .map((u) => <option key={u.id} value={u.id}>{unitPath.get(u.id) ?? u.name}</option>)}
          </LabeledSelect>
          <LabeledInput label={t('orgAdmin.code')} dir="ltr" value={unitForm.code} onChange={(e) => setU('code', e.target.value)} />
          <LabeledInput label={t('orgAdmin.order')} type="number" dir="ltr" value={unitForm.sortOrder} onChange={(e) => setU('sortOrder', Number(e.target.value))} />
          <LabeledSelect label={t('hrt.org.site')} value={unitForm.siteId} onChange={(e) => setU('siteId', e.target.value === '' ? '' : Number(e.target.value))}>
            <option value="">—</option>
            {sites.filter((s) => s.isActive).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </LabeledSelect>
          {unitEditId && (
            <LabeledSelect label={t('hrt.org.managerSeat')} value={unitForm.managerPositionId}
              onChange={(e) => setU('managerPositionId', e.target.value === '' ? '' : Number(e.target.value))}>
              <option value="">{t('hrt.org.noManager')}</option>
              {unitSeats.filter((p) => p.isActive).map((p) => <option key={p.id} value={p.id}>{p.title}</option>)}
            </LabeledSelect>
          )}
          {unitEditId && (
            <LabeledSelect label={t('orgAdmin.status')} value={unitForm.isActive ? '1' : '0'} onChange={(e) => setU('isActive', e.target.value === '1')}>
              <option value="1">{t('orgAdmin.active')}</option><option value="0">{t('orgAdmin.inactive')}</option>
            </LabeledSelect>
          )}
          <div className="form-actions">
            <button className="btn btn-primary" disabled={busy}>{unitEditId ? t('orgAdmin.save') : t('orgAdmin.add')}</button>
            {unitEditId && <button type="button" className="btn btn-ghost" onClick={resetUnit}>{t('orgAdmin.cancel')}</button>}
          </div>
        </form>
      )}

      {/* Employees (positions) for the selected department */}
      {selectedUnit && (
        <div ref={seatsRef} style={{ marginTop: '2rem', borderTop: '1px solid var(--line, #e5e7eb)', paddingTop: '1rem' }}>
          <h3 className="detail-h3">{t('orgAdmin.seatsOf', { name: selectedUnit.name, n: positions.length })}</h3>
          <p className="muted">{t('orgAdmin.seatsHint')}</p>
          <p className="muted">{t('orgView.occupantHint')}</p>

          <div className="table-scroll">
            <table className="reg-table">
              <thead>
                <tr><th><ColumnHeaderMenu label={t('orgAdmin.seatTitle')} {...posCol('title')} /></th><th><ColumnHeaderMenu label={t('orgAdmin.codeShort')} {...posCol('code')} /></th><th><ColumnHeaderMenu label={t('orgAdmin.rankShort')} {...posCol('rank')} /></th><th><ColumnHeaderMenu label={t('orgAdmin.holder')} {...posCol('occupant')} /></th><th><ColumnHeaderMenu label={t('orgAdmin.status')} {...posCol('status')} /></th><th></th></tr>
              </thead>
              <tbody>
                {positions.length === 0 && <tr><td colSpan={6} className="reg-empty">{t('orgAdmin.noSeats')}</td></tr>}
                {posRows.map((p) => (
                  <tr key={p.id} className={posEditId === p.id ? 'reg-row is-editing' : 'reg-row'}>
                    <td>{p.title}</td>
                    <td className="mono">{p.code ?? '—'}</td>
                    <td className="mono">{p.rank}</td>
                    {/* Read-only: the holder follows the employee on the seat (hire, transfer, employee file). */}
                    <td>{p.currentOccupantName ?? <span className="org-vacant">{t('orgView.vacant')}</span>}</td>
                    <td>{p.isActive ? <span className="badge internal">{t('orgAdmin.active')}</span> : <span className="badge">{t('orgAdmin.inactive')}</span>}</td>
                    <td className="row-actions">
                      {canEdit && <button className="btn btn-ghost btn-sm" title={t('orgAdmin.edit')} aria-label={t('orgAdmin.edit')} onClick={() => editPos(p)}><Pencil size={14} aria-hidden /></button>}
                      {canDelete && <button className="btn btn-ghost btn-sm" title={t('orgAdmin.delete')} aria-label={t('orgAdmin.delete')} onClick={() => removePos(p)}><Trash2 size={14} aria-hidden /></button>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          {canEdit && (
            <form className="form-grid" onSubmit={submitPos} style={{ marginTop: '1rem' }}>
              <h4 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}>{posEditId ? t('orgAdmin.editSeat') : t('orgAdmin.addSeat')}</h4>
              <LabeledInput label={t('orgAdmin.seatTitle')} required value={posForm.title} onChange={(e) => setP('title', e.target.value)} />
              <LabeledInput label={t('orgAdmin.code')} dir="ltr" value={posForm.code} onChange={(e) => setP('code', e.target.value)} />
              <LabeledInput label={t('orgAdmin.rank')} type="number" dir="ltr" value={posForm.rank} onChange={(e) => setP('rank', Number(e.target.value))} />
              {posEditId && (
                <LabeledSelect label={t('orgAdmin.status')} value={posForm.isActive ? '1' : '0'} onChange={(e) => setP('isActive', e.target.value === '1')}>
                  <option value="1">{t('orgAdmin.active')}</option><option value="0">{t('orgAdmin.inactive')}</option>
                </LabeledSelect>
              )}
              <div className="form-actions">
                <button className="btn btn-primary" disabled={busy}>{posEditId ? t('orgAdmin.save') : t('orgAdmin.add')}</button>
                {posEditId && <button type="button" className="btn btn-ghost" onClick={resetPos}>{t('orgAdmin.cancel')}</button>}
              </div>
            </form>
          )}
        </div>
      )}
    </motion.section>
  )
}
