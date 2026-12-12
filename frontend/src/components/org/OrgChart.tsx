import { useLayoutEffect, useMemo, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Minus, Plus, Maximize2, ChevronLeft, ChevronRight } from 'lucide-react'
import { levelOf, isHeadVacant, unitName, vacantLabel, type OrgNode } from './orgTree'

interface Props {
  roots: OrgNode[]
  visible: Set<number> | null
  expanded: Set<number>
  onToggle: (id: number) => void
  selectedId: number | null
  onSelect: (n: OrgNode) => void
}

const CARD_W = 232, CARD_H = 70, COL_GAP = 56, ROW_GAP = 12
const MIN_SCALE = 0.3, MAX_SCALE = 1.5

interface Placed { node: OrgNode; x: number; y: number; open: boolean }

/**
 * The structure as a chart, read right to left like the page: the head of the authority on the right,
 * each level one column further left. Tidy layout: leaves stack down the page and every parent sits
 * level with the middle of its children, so 150+ units stay legible and a closed branch frees its space.
 */
function layout(roots: OrgNode[], visible: Set<number> | null, expanded: Set<number>) {
  const placed: Placed[] = []
  let nextY = 0
  let maxDepth = 0
  const place = (n: OrgNode): number => {
    const open = n.children.length > 0 && (visible ? true : expanded.has(n.id))
    const kids = open ? n.children.filter((c) => !visible || visible.has(c.id)) : []
    maxDepth = Math.max(maxDepth, n.depth)
    let y: number
    if (kids.length === 0) { y = nextY; nextY += CARD_H + ROW_GAP }
    else {
      const ys = kids.map(place)
      y = (ys[0] + ys[ys.length - 1]) / 2
    }
    placed.push({ node: n, x: 0, y, open })
    return y
  }
  roots.filter((r) => !visible || visible.has(r.id)).forEach(place)
  // Root column on the right (RTL).
  for (const p of placed) p.x = (maxDepth - p.node.depth) * (CARD_W + COL_GAP)
  const width = (maxDepth + 1) * (CARD_W + COL_GAP) - COL_GAP
  const height = Math.max(nextY - ROW_GAP, CARD_H)
  return { placed, width, height }
}

export default function OrgChart({ roots, visible, expanded, onToggle, selectedId, onSelect }: Props) {
  const { t, i18n } = useTranslation()
  const box = useRef<HTMLDivElement>(null)
  const [scale, setScale] = useState(1)
  const { placed, width, height } = useMemo(() => layout(roots, visible, expanded), [roots, visible, expanded])
  const byId = useMemo(() => new Map(placed.map((p) => [p.node.id, p])), [placed])

  // Keep the root column in view when the chart reflows (RTL scroll starts at the right edge).
  // scrollLeft is 0 at the right edge in RTL; the max covers browsers that count from the left.
  useLayoutEffect(() => {
    const el = box.current
    if (el) el.scrollLeft = getComputedStyle(el).direction === 'rtl' ? 0 : el.scrollWidth
  }, [width, scale])

  const zoom = (f: number) => setScale((s) => Math.min(MAX_SCALE, Math.max(MIN_SCALE, +(s * f).toFixed(2))))
  const fit = () => {
    const w = box.current?.clientWidth ?? width
    setScale(Math.min(1, Math.max(MIN_SCALE, +((w - 16) / width).toFixed(2))))
  }

  // Elbow from the parent's left edge to the child's right edge; siblings share the vertical trunk.
  const edges: string[] = []
  for (const p of placed) {
    const parent = p.node.parentId != null ? byId.get(p.node.parentId) : undefined
    if (!parent) continue
    const px = parent.x, py = parent.y + CARD_H / 2
    const cx = p.x + CARD_W, cy = p.y + CARD_H / 2
    const mid = cx + COL_GAP / 2
    edges.push(`M ${px} ${py} H ${mid} V ${cy} H ${cx}`)
  }

  return (
    <div className="org-chart">
      <div className="org-chart__tools" role="toolbar" aria-label={t('orgView.zoom')}>
        <button type="button" className="btn btn-ghost btn-sm" onClick={() => zoom(1.2)} title={t('orgView.zoomIn')} aria-label={t('orgView.zoomIn')}><Plus size={14} aria-hidden /></button>
        <span className="mono org-chart__pct">{Math.round(scale * 100)}%</span>
        <button type="button" className="btn btn-ghost btn-sm" onClick={() => zoom(1 / 1.2)} title={t('orgView.zoomOut')} aria-label={t('orgView.zoomOut')}><Minus size={14} aria-hidden /></button>
        <button type="button" className="btn btn-ghost btn-sm" onClick={fit} title={t('orgView.fit')} aria-label={t('orgView.fit')}><Maximize2 size={14} aria-hidden /></button>
        <span className="org-chart__legend">
          {(['presidency', 'deputy', 'directorate', 'unit', 'division', 'section', 'branch', 'other'] as const).map((l) => (
            <span key={l} className={`org-level org-level--${l}`}>{t(`orgView.level.${l}`)}</span>
          ))}
        </span>
      </div>
      <div className="org-chart__viewport" ref={box}>
        {placed.length === 0 ? <p className="reg-empty">{t('orgView.empty')}</p> : (
          <div className="org-chart__sizer" style={{ width: width * scale, height: height * scale }}>
            <div className="org-chart__stage" style={{ width, height, transform: `scale(${scale})` }}>
              <svg className="org-chart__wires" width={width} height={height} aria-hidden>
                {edges.map((d, i) => <path key={i} d={d} />)}
              </svg>
              {placed.map(({ node: n, x, y, open }) => {
                const vacant = isHeadVacant(n)
                return (
                  <div key={n.id} className={`org-card org-card--${levelOf(n.type)} ${selectedId === n.id ? 'is-selected' : ''} ${n.isActive ? '' : 'is-inactive'}`}
                    style={{ left: x, top: y, width: CARD_W, height: CARD_H }}>
                    <button type="button" className="org-card__body" onClick={() => onSelect(n)} title={n.path.join(' ← ')}>
                      <span className="org-card__name">{unitName(n, i18n.language)}</span>
                      <span className={`org-card__head ${vacant ? 'org-vacant' : ''}`}>
                        {n.managerName ?? (n.managerSeatTitle ? vacantLabel(t, n.actingManagerName, n.actingManagerUntil) : t('orgView.noHeadSeat'))}
                      </span>
                      <span className="org-card__meta">
                        {t('orgView.cardMeta', { seats: n.seats, employees: n.employees })}
                        {n.siteName ? ` · ${n.siteName}` : ''}
                      </span>
                    </button>
                    {n.children.length > 0 && (
                      <button type="button" className="org-card__toggle" onClick={() => onToggle(n.id)} disabled={!!visible}
                        aria-expanded={open} aria-label={t(open ? 'orgView.collapse' : 'orgView.expand')}
                        title={t(open ? 'orgView.collapse' : 'orgView.expandN', { n: n.children.length })}>
                        {open ? <ChevronRight size={12} aria-hidden /> : <><ChevronLeft size={12} aria-hidden /><span>{n.children.length}</span></>}
                      </button>
                    )}
                  </div>
                )
              })}
            </div>
          </div>
        )}
      </div>
    </div>
  )
}
