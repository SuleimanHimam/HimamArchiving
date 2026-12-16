import type { AttendanceDayDto, LeaveRequestDto } from './hrTime'

export interface MonthOf { year: number; month: number }

/** What a month of attendance comes to. Departures count by the time really out, where the punches show it; an approved one they do
    not show counts as it was asked for, in the month it falls in. */
export function monthSummary(days: (Pick<AttendanceDayDto, 'state' | 'firstIn' | 'exceptions'> & Partial<Pick<AttendanceDayDto, 'departures'>>)[],
  leaves: (Pick<LeaveRequestDto, 'kind' | 'unit' | 'status' | 'fromDate' | 'quantity'> & Partial<Pick<LeaveRequestDto, 'number'>>)[], { year, month }: MonthOf) {
  const prefix = `${year}-${String(month).padStart(2, '0')}-`
  const exceptions = days.flatMap((d) => d.exceptions)
  const out = days.flatMap((d) => d.departures ?? [])
  const seen = new Set(out.map((x) => x.requestNumber).filter(Boolean))
  return {
    worked: days.filter((d) => d.firstIn != null).length,
    leave: days.filter((d) => d.state === 'Leave').length,
    absent: exceptions.filter((x) => x.kind === 'Absent').length,
    lateMinutes: exceptions.filter((x) => x.kind === 'Late').reduce((n, x) => n + (x.minutes ?? 0), 0),
    departureHours: leaves.filter((l) => l.kind === 'Departure' && l.unit === 'Hours' && l.status === 'Approved' && l.fromDate.startsWith(prefix) && !seen.has(l.number ?? null))
      .reduce((n, l) => n + l.quantity, Math.round(out.reduce((n, x) => n + x.minutes, 0) / 0.6) / 100),
  }
}
