/**
 * "Unit ← parent ← grandparent" labels for unit pickers. Names repeat across the structure (every
 * crossing has its own HR section — QA report 32), so a bare name cannot tell them apart.
 * Dependency-free so it runs under the node test runner.
 */
export interface UnitNode { id: number; parentId: number | null; name: string }

export const UNIT_PATH_SEPARATOR = ' ← '

/** Up to `depth` names from the unit upwards; a cycle or a missing parent ends the path. */
export function unitPathLabels(units: readonly UnitNode[], depth = 4): Map<number, string> {
  const byId = new Map(units.map((u) => [u.id, u]))
  const labels = new Map<number, string>()
  for (const u of units) {
    const names: string[] = []
    const seen = new Set<number>()
    for (let cur: UnitNode | undefined = u; cur && !seen.has(cur.id) && names.length < depth;
      cur = cur.parentId != null ? byId.get(cur.parentId) : undefined) {
      seen.add(cur.id)
      names.push(cur.name)
    }
    labels.set(u.id, names.join(UNIT_PATH_SEPARATOR))
  }
  return labels
}

/** Units with their path label, sorted by it so each crossing's sections sit together. */
export function withUnitPaths<T extends UnitNode>(units: readonly T[], depth = 4): (T & { label: string })[] {
  const labels = unitPathLabels(units, depth)
  return units
    .map((u) => ({ ...u, label: labels.get(u.id) ?? u.name }))
    .sort((a, b) => a.label.localeCompare(b.label, 'ar'))
}
