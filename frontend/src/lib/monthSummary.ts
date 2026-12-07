import type { AttendanceDayDto, LeaveRequestDto } from './hrTime'

export interface MonthOf { year: number; month: number }

/** What a month of attendance comes to. Hourly departures count once approved, in the month they fall in. */
export function monthSummary(days: Pick<AttendanceDayDto, 'state' | 'firstIn' | 'exceptions'>[],
  leaves: Pick<LeaveRequestDto, 'kind' | 'unit' | 'status' | 'fromDate' | 'quantity'>[], { year, month }: MonthOf) {
  const prefix = `${year}-${String(month).padStart(2, '0')}-`
  const exceptions = days.flatMap((d) => d.exceptions)
  return {
    worked: days.filter((d) => d.firstIn != null).length,
    leave: days.filter((d) => d.state === 'Leave').length,
    absent: exceptions.filter((x) => x.kind === 'Absent').length,
    lateMinutes: exceptions.filter((x) => x.kind === 'Late').reduce((n, x) => n + (x.minutes ?? 0), 0),
    departureHours: leaves.filter((l) => l.kind === 'Departure' && l.unit === 'Hours' && l.status === 'Approved' && l.fromDate.startsWith(prefix))
      .reduce((n, l) => n + l.quantity, 0),
  }
}
