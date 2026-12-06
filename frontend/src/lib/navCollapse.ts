/**
 * Which sidebar groups a user has folded (QA report 38). Kept per user in this browser: it is a
 * view preference, not institution configuration, so it does not go to the server.
 */
const PREFIX = 'sanad.navCollapsed.'

export const navCollapseKey = (userId: number | null | undefined) => `${PREFIX}${userId ?? 'anon'}`

/** The stored list, or none when absent or unreadable (a corrupt value must not break the shell). */
export function readCollapsed(storage: Pick<Storage, 'getItem'>, key: string): string[] {
  try {
    const parsed: unknown = JSON.parse(storage.getItem(key) ?? '[]')
    return Array.isArray(parsed) ? parsed.filter((g): g is string => typeof g === 'string') : []
  } catch {
    return []
  }
}

export function toggleCollapsed(groups: readonly string[], group: string): string[] {
  return groups.includes(group) ? groups.filter((g) => g !== group) : [...groups, group]
}

/** Whether a sidebar link matches the current path, as NavLink decides it. */
export function isNavActive(pathname: string, to: string, end = false): boolean {
  return end ? pathname === to : pathname === to || pathname.startsWith(`${to}/`)
}
