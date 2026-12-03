import { useEffect, useMemo, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { useTranslation } from 'react-i18next'
import { Download, ListTree, Network, ChevronsDownUp, ChevronsUpDown } from 'lucide-react'
import { AxiosError } from 'axios'
import { organization, type OrgTreeNodeDto } from '../../lib/organization'
import { useToast } from '../toast'
import OrgTreeTable from './OrgTreeTable'
import OrgChart from './OrgChart'
import {
  buildTree, flatten, visibleIds, defaultExpanded, allBranches, totals,
  ORG_LEVELS, NO_FILTER, type OrgFilter, type OrgNode,
} from './orgTree'
import './org.css'

type ViewMode = 'table' | 'chart'
const VIEW_KEY = 'org.view'

const readView = (): ViewMode => {
  try { return localStorage.getItem(VIEW_KEY) === 'chart' ? 'chart' : 'table' } catch { return 'table' }
}

interface Props {
  institutionId: number | null
  /** Bump to reload after a unit or seat changes elsewhere on the page. */
  refreshKey: number
  selectedId: number | null
  onSelect: (id: number) => void
  onEdit?: (id: number) => void
  onDelete?: (id: number) => void
  canExport: boolean
}

/** The structure in two views over one data set: an indented table and a chart, with one filter. */
export default function OrgStructureView({ institutionId, refreshKey, selectedId, onSelect, onEdit, onDelete, canExport }: Props) {
  const { t } = useTranslation()
  const toast = useToast()
  const [view, setView] = useState<ViewMode>(readView)
  const [filter, setFilter] = useState<OrgFilter>(NO_FILTER)
  const [expanded, setExpanded] = useState<Set<number> | null>(null)
  const [exporting, setExporting] = useState(false)

  const tree = useQuery({
    queryKey: ['organization', 'tree', institutionId, refreshKey],
    queryFn: () => organization.tree(institutionId!),
    enabled: institutionId != null,
    placeholderData: (prev) => prev,
  })
  const flat: OrgTreeNodeDto[] = useMemo(() => (institutionId == null ? [] : tree.data ?? []), [institutionId, tree.data])
  const loading = tree.isFetching
  useEffect(() => { if (tree.isError) toast.error(t('orgView.loadFailed')) }, [tree.isError, toast, t])

  const roots = useMemo(() => buildTree(flat), [flat])
  const all = useMemo(() => flatten(roots), [roots])
  const byId = useMemo(() => new Map(all.map((n) => [n.id, n])), [all])
  const visible = useMemo(() => visibleIds(all, filter, byId), [all, filter, byId])
  // The selected unit is always revealed: its ancestors are open whatever the user collapsed.
  const open = useMemo(() => {
    const set = new Set(expanded ?? defaultExpanded(all))
    for (let p = selectedId != null ? byId.get(selectedId)?.parentId : null; p != null; p = byId.get(p)?.parentId ?? null) set.add(p)
    return set
  }, [expanded, all, selectedId, byId])
  const sum = useMemo(() => totals(all), [all])

  const toggle = (id: number) => {
    const next = new Set(open)
    if (next.has(id)) next.delete(id); else next.add(id)
    setExpanded(next)
  }

  const switchView = (v: ViewMode) => {
    setView(v)
    try { localStorage.setItem(VIEW_KEY, v) } catch { /* per-viewer convenience only */ }
  }

  async function exportJson() {
    setExporting(true)
    try {
      const file = await organization.exportStructure(institutionId ?? undefined)
      const blob = new Blob([JSON.stringify(file, null, 2)], { type: 'application/json' })
      const url = URL.createObjectURL(blob)
      const a = document.createElement('a')
      a.href = url
      a.download = `org-structure-${new Date().toISOString().slice(0, 10)}.json`
      document.body.appendChild(a)
      a.click()
      a.remove()
      setTimeout(() => URL.revokeObjectURL(url), 30_000)
      toast.success(t('orgView.exported'))
    } catch (err) {
      toast.error((err as AxiosError<{ error?: string }>).response?.data?.error ?? t('orgView.exportFailed'))
    } finally { setExporting(false) }
  }

  const pick = (n: OrgNode) => onSelect(n.id)

  return (
    <div className="org-view">
      <div className="org-view__bar">
        <div className="org-view__switch" role="group" aria-label={t('orgView.viewMode')}>
          <button type="button" className="btn btn-ghost btn-sm" aria-pressed={view === 'table'} onClick={() => switchView('table')}>
            <ListTree size={14} aria-hidden /> {t('orgView.table')}
          </button>
          <button type="button" className="btn btn-ghost btn-sm" aria-pressed={view === 'chart'} onClick={() => switchView('chart')}>
            <Network size={14} aria-hidden /> {t('orgView.chart')}
          </button>
        </div>
        <input type="search" className="org-view__search" placeholder={t('orgView.search')} aria-label={t('orgView.search')}
          value={filter.query} maxLength={100} onChange={(e) => setFilter((f) => ({ ...f, query: e.target.value }))} />
        <select aria-label={t('orgView.levelFilter')} value={filter.level}
          onChange={(e) => setFilter((f) => ({ ...f, level: e.target.value as OrgFilter['level'] }))}>
          <option value="">{t('orgView.allLevels')}</option>
          {ORG_LEVELS.map((l) => <option key={l} value={l}>{t(`orgView.level.${l}`)}</option>)}
        </select>
        <label className="org-view__check">
          <input type="checkbox" checked={filter.vacantOnly} onChange={(e) => setFilter((f) => ({ ...f, vacantOnly: e.target.checked }))} />
          {t('orgView.vacantOnly')}
        </label>
        <button type="button" className="btn btn-ghost btn-sm" onClick={() => setExpanded(allBranches(all))} disabled={!!visible}
          title={t('orgView.expandAll')}><ChevronsUpDown size={14} aria-hidden /> {t('orgView.expandAll')}</button>
        <button type="button" className="btn btn-ghost btn-sm" onClick={() => setExpanded(new Set())} disabled={!!visible}
          title={t('orgView.collapseAll')}><ChevronsDownUp size={14} aria-hidden /> {t('orgView.collapseAll')}</button>
        {canExport && (
          <button type="button" className="btn btn-ghost btn-sm" onClick={exportJson} disabled={exporting || all.length === 0}
            title={t('orgView.exportHint')}><Download size={14} aria-hidden /> {t('orgView.export')}</button>
        )}
      </div>

      <div className="org-view__stats" aria-live="polite">
        <span>{t('orgView.stat.units')} <strong>{sum.units}</strong></span>
        <span>{t('orgView.stat.seats')} <strong>{sum.seats}</strong></span>
        <span className={sum.vacantHeads ? 'org-vacant' : ''}>{t('orgView.stat.vacantHeads')} <strong>{sum.vacantHeads}</strong></span>
        <span>{t('orgView.stat.employees')} <strong>{sum.employees}</strong></span>
        {visible && <span>{t('orgView.stat.shown')} <strong>{visible.size}</strong></span>}
        {loading && <span>{t('orgView.loading')}</span>}
      </div>

      {view === 'table'
        ? <OrgTreeTable roots={roots} visible={visible} expanded={open} onToggle={toggle} selectedId={selectedId} onSelect={pick}
            onEdit={onEdit ? (n) => onEdit(n.id) : undefined} onDelete={onDelete ? (n) => onDelete(n.id) : undefined} />
        : <OrgChart roots={roots} visible={visible} expanded={open} onToggle={toggle} selectedId={selectedId} onSelect={pick} />}
    </div>
  )
}
