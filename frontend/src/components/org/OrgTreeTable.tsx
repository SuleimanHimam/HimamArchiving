import { useTranslation } from 'react-i18next'
import { ChevronLeft, ChevronDown, Pencil, Trash2, Users } from 'lucide-react'
import { levelOf, isHeadVacant, unitName, vacantLabel, type OrgNode } from './orgTree'

interface Props {
  roots: OrgNode[]
  /** Ids kept by the active filter (with their ancestors); null = no filter. */
  visible: Set<number> | null
  expanded: Set<number>
  onToggle: (id: number) => void
  selectedId: number | null
  onSelect: (n: OrgNode) => void
  onEdit?: (n: OrgNode) => void
  onDelete?: (n: OrgNode) => void
}

/** The structure as an indented, collapsible table: one row per unit, its head and its counts. */
export default function OrgTreeTable({ roots, visible, expanded, onToggle, selectedId, onSelect, onEdit, onDelete }: Props) {
  const { t, i18n } = useTranslation()

  const rows: OrgNode[] = []
  const walk = (n: OrgNode) => {
    if (visible && !visible.has(n.id)) return
    rows.push(n)
    // Under a filter every kept branch is open, so a match is never hidden behind a closed parent.
    if (visible || expanded.has(n.id)) n.children.forEach(walk)
  }
  roots.forEach(walk)

  return (
    <div className="table-scroll org-tt">
      <table className="reg-table">
        <thead>
          <tr>
            <th>{t('orgView.col.unit')}</th>
            <th>{t('orgView.col.level')}</th>
            <th>{t('orgView.col.head')}</th>
            <th className="org-tt__num">{t('orgView.col.seats')}</th>
            <th className="org-tt__num">{t('orgView.col.employees')}</th>
            <th>{t('orgView.col.site')}</th>
            <th></th>
          </tr>
        </thead>
        <tbody>
          {rows.length === 0 && <tr><td colSpan={7} className="reg-empty">{t('orgView.empty')}</td></tr>}
          {rows.map((n) => {
            const open = visible ? true : expanded.has(n.id)
            const vacant = isHeadVacant(n)
            return (
              <tr key={n.id} className={`reg-row ${selectedId === n.id ? 'is-selected' : ''} ${n.isActive ? '' : 'org-tt--inactive'}`}>
                <td>
                  <div className="org-tt__name" style={{ paddingInlineStart: `${n.depth * 1.25}rem` }} title={n.path.join(' ← ')}>
                    {n.children.length > 0 ? (
                      <button type="button" className="org-tt__caret" aria-expanded={open}
                        aria-label={t(open ? 'orgView.collapse' : 'orgView.expand')} onClick={() => onToggle(n.id)} disabled={!!visible}>
                        {open ? <ChevronDown size={14} aria-hidden /> : <ChevronLeft size={14} aria-hidden />}
                      </button>
                    ) : <span className="org-tt__caret" aria-hidden />}
                    <button type="button" className="ou-name" onClick={() => onSelect(n)}>{unitName(n, i18n.language)}</button>
                    {n.children.length > 0 && <span className="org-tt__count">{n.children.length}</span>}
                    {!n.isActive && <span className="badge">{t('orgView.inactive')}</span>}
                  </div>
                </td>
                <td><span className={`org-level org-level--${levelOf(n.type)}`}>{t(`orgView.level.${levelOf(n.type)}`)}</span></td>
                <td>
                  {n.managerSeatTitle ? (
                    <div className="org-tt__head">
                      <span className={vacant ? 'org-vacant' : ''}>{n.managerName ?? vacantLabel(t, n.actingManagerName, n.actingManagerUntil)}</span>
                      <span className="muted">{n.managerSeatTitle}</span>
                    </div>
                  ) : <span className="org-vacant">{t('orgView.noHeadSeat')}</span>}
                </td>
                <td className="org-tt__num">
                  <span className="mono">{n.seats}</span>
                  {n.vacantSeats > 0 && <span className="org-vacant org-tt__vacant">{t('orgView.vacantN', { n: n.vacantSeats })}</span>}
                </td>
                <td className="org-tt__num mono">{n.employees}</td>
                <td>{n.siteName ?? '—'}</td>
                <td className="row-actions">
                  <button className="btn btn-ghost btn-sm" title={t('orgView.seats')} aria-label={t('orgView.seats')} onClick={() => onSelect(n)}><Users size={14} aria-hidden /></button>
                  {onEdit && <button className="btn btn-ghost btn-sm" title={t('orgView.edit')} aria-label={t('orgView.edit')} onClick={() => onEdit(n)}><Pencil size={14} aria-hidden /></button>}
                  {onDelete && <button className="btn btn-ghost btn-sm" title={t('orgView.delete')} aria-label={t('orgView.delete')} onClick={() => onDelete(n)}><Trash2 size={14} aria-hidden /></button>}
                </td>
              </tr>
            )
          })}
        </tbody>
      </table>
    </div>
  )
}
