/* Time out of work during the day: shared by the punch, the month and HR's daily view. */

import type { MyPunchDto } from './hrTime'

type Translate = (key: string, options?: Record<string, unknown>) => string

const clock = (at: string | Date) =>
  new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Hebron', hour: '2-digit', minute: '2-digit', hour12: false }).format(new Date(at))

/** Now on the Asia/Hebron clock, HH:mm. */
export const nowHebron = () => clock(new Date())

/** Minutes from one HH:mm to a later one of the same day; 0 when it is not later. */
export function minutesBetween(from: string, to: string) {
  const at = (s: string) => Number(s.slice(0, 2)) * 60 + Number(s.slice(3, 5))
  return Math.max(0, at(to) - at(from))
}

/** Minutes left of a shift; one that ends after midnight included. */
export function minutesLeft(now: string, start: string, end: string) {
  if (end > start) return minutesBetween(now, end)
  return now >= start ? minutesBetween(now, '24:00') + minutesBetween('00:00', end) : minutesBetween(now, end)
}

/** «1 س 40 د», «40 د». */
export function duration(t: Translate, minutes: number) {
  const [h, m] = [Math.floor(minutes / 60), minutes % 60]
  return [h > 0 && t('hrt.punch.hours', { n: h }), (m > 0 || h === 0) && t('hrt.punch.minutes', { n: m })].filter(Boolean).join(' ')
}

export interface DepartureSpanDto {
  from: string; to: string | null; minutes: number; approved: number; over: number
  requestNumber: string | null; typeName: string | null; inferred: boolean; open: boolean
}

/** «10:00–11:40 · 1 س 40 د، منها 40 د دون طلب». */
export function spanText(t: Translate, s: DepartureSpanDto) {
  const parts = [`${s.from}–${s.to ?? '…'}`, duration(t, s.minutes)]
  if (s.over > 0 && !s.open) parts.push(t(s.over === s.minutes ? 'hrt.punch.noRequest' : 'hrt.punch.overRequest', { over: duration(t, s.over) }))
  if (s.requestNumber) parts.push(s.requestNumber)
  if (s.inferred) parts.push(t('hrt.punch.inferred'))
  return parts.join(' · ')
}

/** «10:00 خروج لمغادرة (جهاز البصمة)». */
export function punchLabel(t: Translate, p: MyPunchDto) {
  const notes = [p.source !== 'Mobile' && t(`hrt.source.${p.source}`, { defaultValue: p.source }), p.rejected && t('hrt.punch.rejected'), !p.counted && !p.rejected && t('hrt.punch.notCounted')]
    .filter(Boolean).join('، ')
  return `${clock(p.at)}${p.kind && p.counted ? ` ${t(`hrt.punch.kind.${p.kind}`)}` : ''}${notes ? ` (${notes})` : ''}`
}
