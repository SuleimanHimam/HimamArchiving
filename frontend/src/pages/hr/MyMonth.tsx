import { useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery } from '@tanstack/react-query'
import { hrTime, type AttendanceDayDto, type LeaveRequestDto } from '../../lib/hrTime'
import { day } from '../../lib/hrHooks'
import { num } from '../../lib/supply'
import { todayHebron } from '../../lib/hrtUtils'
import { MonthPicker } from './hrtShared'
import { punchLabel, spanText } from '../../lib/departures'
import { monthSummary, type MonthOf } from '../../lib/monthSummary'
import '../../components/rangecalendar.css'

const TONE: Record<string, string> = { Present: 'present', Exception: 'exception', Leave: 'leave', Mission: 'mission', Rest: 'holiday', Holiday: 'holiday', Planned: 'plan', Unprocessed: 'plan' }
const LEGEND = ['present', 'plan', 'leave', 'pending', 'mission', 'holiday', 'exception'] as const

/** دوامي: the month as a calendar, its past days as worked and its coming ones as planned; or the same as a list. */
export default function MyMonth({ month, onMonth, days, leaves }: {
  month: MonthOf; onMonth: (m: MonthOf) => void; days: AttendanceDayDto[] | undefined; leaves: LeaveRequestDto[] | undefined
}) {
  const { t, i18n } = useTranslation()
  const [list, setList] = useState(false)
  const [picked, setPicked] = useState<string | null>(null)
  const holidays = useQuery({ queryKey: ['hr', 'holidays', month.year], queryFn: () => hrTime.holidays(month.year), staleTime: 10 * 60_000 }).data
  const weekdays = useMemo(() => {
    const fmt = new Intl.DateTimeFormat(i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en-GB', { weekday: 'long' })
    return Array.from({ length: 7 }, (_, i) => fmt.format(new Date(2024, 8, 1 + i)))   // 2024-09-01 is a Sunday
  }, [i18n.language])
  const requests = (leaves ?? []).filter((l) => l.status === 'Approved' || l.status === 'Submitted')
  const on = (date: string) => requests.filter((l) => l.fromDate <= date && date <= l.toDate)
  const holiday = (date: string) => holidays?.find((h) => h.date.slice(0, 10) === date)?.name
  const sum = monthSummary(days ?? [], leaves ?? [], month)
  const today = todayHebron()
  const state = (d: AttendanceDayDto) => `${t(`hrt.dayState.${d.state}`)}${d.exceptions.map((x) => ` · ${t(`hrt.exKind.${x.kind}`)}`).join('')}`

  function tags(d: AttendanceDayDto) {
    // A day off inside an approved leave was not taken from the balance, so it shows as the day off it is.
    const off = d.state === 'Rest' || d.state === 'Holiday'
    const all = on(d.date).filter((l) => !(off && l.status === 'Approved' && l.kind !== 'Departure')).map((l) => ({ tone: l.status === 'Submitted' ? 'pending' : l.kind === 'Mission' ? 'mission' : 'leave', text: l.leaveTypeName }))
    // Leave says which leave; the bare word is for a leave with no request behind it.
    const covered = (d.state === 'Leave' || d.state === 'Mission') && all.length > 0
    if (!covered && TONE[d.state]) all.unshift({ tone: TONE[d.state], text: d.state === 'Holiday' ? holiday(d.date) ?? state(d) : d.state === 'Planned' ? d.shiftName ?? state(d) : state(d) })
    // Punched on a day with no shift set, off or on leave: the day's state says nothing of it.
    const counted = d.punches?.filter((p) => !p.rejected).length ?? 0
    if (counted > 0 && d.state !== 'Present' && d.state !== 'Exception') all.push({ tone: 'present', text: t('hrt.punch.mark', { n: counted }) })
    return all
  }

  const shown = days?.find((d) => d.date === picked)
  return (
    <>
      <div className="form-grid"><MonthPicker year={month.year} month={month.month} onChange={(y, m) => { onMonth({ year: y, month: m }); setPicked(null) }} /></div>
      <div className="row-actions" style={{ justifyContent: 'space-between', margin: '.6rem 0', flexWrap: 'wrap' }}>
        <div className="rcal__legend">
          {!list && LEGEND.map((k) => <span key={k} className={`rcal__tag rcal__tag--${k}`}>{t(`hrt.month.legend.${k}`)}</span>)}
        </div>
        <button type="button" className="btn btn-ghost btn-sm" onClick={() => setList(!list)}>{t(list ? 'hrt.month.calendar' : 'hrt.month.list')}</button>
      </div>
      {list ? (
        <div className="table-scroll">
          <table className="reg-table">
            <thead><tr><th>{t('hrt.att.date')}</th><th>{t('hrt.att.shift')}</th><th>{t('hrt.att.in')}</th><th>{t('hrt.att.out')}</th><th>{t('hr.common.status')}</th></tr></thead>
            <tbody>
              {days?.length === 0 && <tr><td colSpan={5} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {days?.map((d) => (
                <tr key={d.date} className={d.state === 'Exception' ? 'reg-row is-overdue' : 'reg-row'}>
                  <td dir="ltr">{day(d.date)}</td><td>{d.shiftName ?? '—'}</td><td dir="ltr">{d.firstIn ?? '—'}</td><td dir="ltr">{d.lastOut ?? '—'}</td>
                  <td>{state(d)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <div className="rcal"><div className="rcal__grid" role="grid">
          {weekdays.map((w) => <div key={w} className="rcal__wd" role="columnheader">{w}</div>)}
          {Array.from({ length: new Date(month.year, month.month - 1, 1).getDay() }, (_, i) => <div key={`b${i}`} className="rcal__cell is-blank" />)}
          {days?.map((d) => {
            const marks = tags(d)
            return (
              <button key={d.date} type="button" role="gridcell" aria-selected={picked === d.date}
                aria-label={`${day(d.date)}${marks.map((m) => ` · ${m.text}`).join('')}`}
                className={['rcal__cell', (d.state === 'Rest' || d.state === 'Holiday') && 'is-holiday', picked === d.date && 'is-range'].filter(Boolean).join(' ')}
                onClick={() => setPicked(picked === d.date ? null : d.date)}>
                <span className={`rcal__num ${d.date === today ? 'is-today' : ''}`}>{Number(d.date.slice(8, 10))}</span>
                {marks.map((m, i) => <span key={i} className={`rcal__tag rcal__tag--${m.tone}`} title={m.text}>{m.text}</span>)}
              </button>
            )
          })}
        </div></div>
      )}
      {!list && shown && (
        <dl className="sup-facts" style={{ marginTop: '.75rem' }}>
          <dt>{t('hrt.att.date')}</dt><dd dir="ltr">{day(shown.date)}</dd>
          <dt>{t('hr.common.status')}</dt><dd>{holiday(shown.date) ?? state(shown)}</dd>
          {shown.shiftName && <><dt>{t('hrt.att.shift')}</dt><dd>{shown.shiftName}</dd></>}
          {shown.firstIn && <><dt>{t('hrt.att.in')}</dt><dd dir="ltr">{shown.firstIn}</dd></>}
          {shown.lastOut && <><dt>{t('hrt.att.out')}</dt><dd dir="ltr">{shown.lastOut}</dd></>}
          {!!shown.punches?.length && (
            <>
              <dt>{t('hrt.punch.all', { n: shown.punches.length })}</dt>
              <dd>
                {shown.punches.map((p, i) => (
                  <div key={`${p.at}-${i}`}>
                    {punchLabel(t, p)}
                    {p.siteName && <> · {p.distanceMeters == null ? p.siteName : t('hrt.punch.at', { site: p.siteName, meters: p.distanceMeters })}</>}
                    {p.rejected && p.decisionNote && <span style={{ color: 'var(--seal)' }}> · {p.decisionNote}</span>}
                  </div>
                ))}
              </dd>
            </>
          )}
          {!!shown.departures?.length && <><dt>{t('hrt.att.departures')}</dt><dd>{shown.departures.map((x, i) => <div key={i}>{spanText(t, x)}</div>)}</dd></>}
          {on(shown.date).map((l) => (
            <span key={l.id} style={{ display: 'contents' }}>
              <dt>{l.leaveTypeName}</dt>
              <dd>{t(`hrt.leaveStatus.${l.status}`)}{(l.number ?? l.requestNumber) && <> · <span className="mono" dir="ltr">{l.number ?? l.requestNumber}</span></>}
                {l.fromTime && l.toTime && <> · <span dir="ltr">{l.fromTime.slice(0, 5)}–{l.toTime.slice(0, 5)}</span></>}</dd>
            </span>
          ))}
        </dl>
      )}
      <p className="muted" style={{ marginBottom: 0 }}>
        {t('hrt.month.worked', { n: sum.worked })} · {t('hrt.month.leave', { n: sum.leave })} · {t('hrt.month.absent', { n: sum.absent })}
        {' · '}{t('hrt.month.late', { n: sum.lateMinutes })} · {t('hrt.month.departure', { n: num(sum.departureHours) })}
      </p>
    </>
  )
}
