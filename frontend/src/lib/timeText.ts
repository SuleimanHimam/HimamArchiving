/** A 24-hour `HH:MM` as it is read on a 12-hour clock: 00:30 → 12:30 am, 13:05 → 1:05 pm. Null when it is not a time. */
export function to12(hhmm: string): { hour: number; minute: number; pm: boolean } | null {
  const m = /^([01]\d|2[0-3]):([0-5]\d)$/.exec(hhmm)
  if (!m) return null
  const h = Number(m[1])
  return { hour: h % 12 === 0 ? 12 : h % 12, minute: Number(m[2]), pm: h >= 12 }
}

/** Back to `HH:MM`: 12 am is 00, 12 pm is 12. */
export function from12(hour: number, minute: number, pm: boolean): string {
  const h = (hour % 12) + (pm ? 12 : 0)
  return `${String(h).padStart(2, '0')}:${String(minute).padStart(2, '0')}`
}
