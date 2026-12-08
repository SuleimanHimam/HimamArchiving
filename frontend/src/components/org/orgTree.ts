import type { TFunction } from 'i18next'
import type { OrgTreeNodeDto } from '../../lib/organization'

/** A unit placed in the tree: its children, depth and the names above it. */
export interface OrgNode extends OrgTreeNodeDto {
  children: OrgNode[]
  depth: number
  /** Names from the top unit down to this one (inclusive). */
  path: string[]
}

/** Colour/filter group per unit type. Order = seniority, used by the level filter. */
export const ORG_LEVELS = ['presidency', 'deputy', 'directorate', 'unit', 'division', 'section', 'branch', 'other'] as const
export type OrgLevel = (typeof ORG_LEVELS)[number]

const LEVEL_OF: Record<string, OrgLevel> = {
  Presidency: 'presidency', Institution: 'presidency',
  AssistantUndersecretary: 'deputy',
  GeneralDirectorate: 'directorate', Directorate: 'directorate',
  Unit: 'unit',
  Division: 'division',
  Department: 'section',
  Branch: 'branch',
}
export const levelOf = (type: string): OrgLevel => LEVEL_OF[type] ?? 'other'

/** Nests the flat list. A unit whose parent is missing becomes a top unit rather than vanishing. */
export function buildTree(flat: OrgTreeNodeDto[]): OrgNode[] {
  const byId = new Map<number, OrgNode>()
  for (const n of flat) byId.set(n.id, { ...n, children: [], depth: 0, path: [] })
  const roots: OrgNode[] = []
  for (const n of byId.values()) {
    const parent = n.parentId != null ? byId.get(n.parentId) : undefined
    if (parent && parent !== n) parent.children.push(n)
    else roots.push(n)
  }
  const order = (a: OrgNode, b: OrgNode) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name, 'ar')
  // Iterative walk with a visited set: a corrupt parent cycle must not hang the page.
  const seen = new Set<number>()
  const stack: Array<[OrgNode, number, string[]]> = roots.sort(order).map((r) => [r, 0, []])
  while (stack.length) {
    const [n, depth, above] = stack.pop()!
    if (seen.has(n.id)) continue
    seen.add(n.id)
    n.depth = depth
    n.path = [...above, n.name]
    n.children.sort(order)
    for (let i = n.children.length - 1; i >= 0; i--) stack.push([n.children[i], depth + 1, n.path])
  }
  return roots
}

/** The unit's name in the interface language: the English name when one is filled, else the Arabic. */
export const unitName = (n: { name: string; nameEn: string | null }, lang: string) =>
  lang.startsWith('en') && n.nameEn ? n.nameEn : n.name

/** Every node, depth-first in display order. */
export function flatten(roots: OrgNode[]): OrgNode[] {
  const out: OrgNode[] = []
  const walk = (n: OrgNode) => { out.push(n); n.children.forEach(walk) }
  roots.forEach(walk)
  return out
}

/** Arabic search normalisation (standards §4.4): alef forms, ya/alef maqsura, ta marbuta, no diacritics. */
export function normalizeAr(s: string): string {
  return s
    .replace(/[ً-ْٰـ]/g, '')
    .replace(/[أإآٱ]/g, 'ا')
    .replace(/ى/g, 'ي')
    .replace(/ة/g, 'ه')
    .toLowerCase()
    .trim()
}

export interface OrgFilter { query: string; level: OrgLevel | ''; vacantOnly: boolean }
export const NO_FILTER: OrgFilter = { query: '', level: '', vacantOnly: false }
export const isFiltering = (f: OrgFilter) => !!(f.query.trim() || f.level || f.vacantOnly)

/** The ids to show under a filter: each matching unit plus every unit above it, so it keeps its place. */
export function visibleIds(all: OrgNode[], f: OrgFilter, byId: Map<number, OrgNode>): Set<number> | null {
  if (!isFiltering(f)) return null
  const q = normalizeAr(f.query)
  const keep = new Set<number>()
  for (const n of all) {
    const text = normalizeAr([n.name, n.nameEn, n.code, n.managerName, n.actingManagerName, n.managerSeatTitle, n.siteName].filter(Boolean).join(' '))
    const hit = (!q || text.includes(q)) && (!f.level || levelOf(n.type) === f.level) && (!f.vacantOnly || isHeadVacant(n))
    if (!hit) continue
    for (let cur: OrgNode | undefined = n; cur && !keep.has(cur.id); cur = cur.parentId != null ? byId.get(cur.parentId) : undefined)
      keep.add(cur.id)
  }
  return keep
}

/** No head seat, or nobody in it: requests for this unit climb to the unit above, unless somebody acts on it. */
export const isHeadVacant = (n: OrgTreeNodeDto) => n.managerPositionId == null || !n.managerName

/** What a vacant seat says: who acts on it, or that it is vacant. */
export const vacantLabel = (t: TFunction, acting: string | null, until: string | null) =>
  !acting ? t('orgView.vacant') : until ? t('orgView.actingUntil', { name: acting, until }) : t('orgView.acting', { name: acting })

/** Units expanded by default: the top two levels. */
export function defaultExpanded(all: OrgNode[]): Set<number> {
  return new Set(all.filter((n) => n.depth < 1).map((n) => n.id))
}

/** Every unit that has children (for "expand all"). */
export const allBranches = (all: OrgNode[]) => new Set(all.filter((n) => n.children.length > 0).map((n) => n.id))

export function totals(all: OrgNode[]) {
  return all.reduce((t, n) => ({
    units: t.units + 1,
    seats: t.seats + n.seats,
    vacantSeats: t.vacantSeats + n.vacantSeats,
    vacantHeads: t.vacantHeads + (isHeadVacant(n) ? 1 : 0),
    employees: t.employees + n.employees,
  }), { units: 0, seats: 0, vacantSeats: 0, vacantHeads: 0, employees: 0 })
}
