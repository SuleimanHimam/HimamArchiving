import { useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { ChevronLeft, ChevronRight } from 'lucide-react'
import './rangecalendar.css'

const pad = (n: number) => String(n).padStart(2, '0')
const iso = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
const parse = (s: string | null | undefined) => {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(s ?? '')
  return m ? new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3])) : null
}

export interface CalendarMark { from: string; to: string; label: string; tone?: 'approved' | 'pending' }

/**
 * Month grid for picking a from–to range by clicking the first and last day (the way booking sites do):
 * first click starts a range, second click closes it (either order), a third click starts again.
 * Holidays and existing requests are shown in the cells so overlap is visible before submitting.
 * Values are `YYYY-MM-DD`; the server still decides working days, balance and overlap.
 */
export default function RangeCalendar({ from, to, onChange, holidays = [], marks = [] }: {
  from: string
  to: string
  onChange: (from: string, to: string) => void
  holidays?: { date: string; name: string }[]
  marks?: CalendarMark[]
}) {
  const { t, i18n } = useTranslation()
  const locale = i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en-GB'
  const [view, setView] = useState(() => { const d = parse(from) ?? new Date(); return new Date(d.getFullYear(), d.getMonth(), 1) })
  // True after the first click: the next click closes the range.
  const [picking, setPicking] = useState(false)
  const [hover, setHover] = useState<string | null>(null)

  const weekdays = useMemo(() => {
    const fmt = new Intl.DateTimeFormat(locale, { weekday: 'long' })
    return Array.from({ length: 7 }, (_, i) => fmt.format(new Date(2024, 8, 1 + i))) // 2024-09-01 is a Sunday
  }, [locale])
  const title = new Intl.DateTimeFormat(locale, { month: 'long', year: 'numeric' }).format(view)

  const cells = useMemo(() => {
    const start = new Date(view.getFullYear(), view.getMonth(), 1)
    start.setDate(1 - start.getDay())
    return Array.from({ length: 42 }, (_, i) => {
      const d = new Date(start); d.setDate(start.getDate() + i)
      return { key: iso(d), day: d.getDate(), outside: d.getMonth() !== view.getMonth() }
    })
  }, [view])

  const holidayBy = useMemo(() => new Map(holidays.map((h) => [h.date.slice(0, 10), h.name])), [holidays])
  const today = iso(new Date())
  // While picking, the hovered day previews the end of the range.
  const end = picking && hover ? hover : to
  const [lo, hi] = from <= end ? [from, end] : [end, from]
  const days = Math.round(((parse(hi)?.getTime() ?? 0) - (parse(lo)?.getTime() ?? 0)) / 86_400_000) + 1

  function pick(key: string) {
    if (!picking) { onChange(key, key); setPicking(true); return }
    onChange(key < from ? key : from, key < from ? from : key)
    setPicking(false)
  }
  const shift = (n: number) => setView((v) => new Date(v.getFullYear(), v.getMonth() + n, 1))
  const fmtDay = (s: string) => { const d = parse(s); return d ? `${pad(d.getDate())}/${pad(d.getMonth() + 1)}/${d.getFullYear()}` : '' }

  return (
    <div className="rcal">
      <div className="rcal__bar">
        <div className="rcal__nav">
          <button type="button" className="rcal__btn" aria-label={t('datePicker.prevMonth')} onClick={() => shift(-1)}>
            <ChevronRight size={16} className="rcal__flip" aria-hidden />
          </button>
          <strong className="rcal__title">{title}</strong>
          <button type="button" className="rcal__btn" aria-label={t('datePicker.nextMonth')} onClick={() => shift(1)}>
            <ChevronLeft size={16} className="rcal__flip" aria-hidden />
          </button>
          <button type="button" className="rcal__today" onClick={() => { const n = new Date(); setView(new Date(n.getFullYear(), n.getMonth(), 1)) }}>
            {t('datePicker.today')}
          </button>
        </div>
        <div className="rcal__summary" aria-live="polite">
          {picking
            ? <span className="rcal__hint">{t('rangeCalendar.pickEnd')}</span>
            : <>
                <span>{t('rangeCalendar.from')} <b dir="ltr">{fmtDay(lo)}</b></span>
                <span>{t('rangeCalendar.to')} <b dir="ltr">{fmtDay(hi)}</b></span>
                <span className="rcal__count">{t('rangeCalendar.days', { count: days })}</span>
              </>}
        </div>
      </div>

      <div className="rcal__grid" role="grid" onMouseLeave={() => setHover(null)}>
        {weekdays.map((w) => <div key={w} className="rcal__wd" role="columnheader">{w}</div>)}
        {cells.map((c) => {
          const inRange = c.key >= lo && c.key <= hi
          const edge = c.key === lo || c.key === hi
          const holiday = holidayBy.get(c.key)
          const hits = marks.filter((m) => c.key >= m.from.slice(0, 10) && c.key <= m.to.slice(0, 10))
          return (
            <button
              key={c.key} type="button" role="gridcell" aria-selected={inRange}
              aria-label={`${fmtDay(c.key)}${holiday ? ` · ${holiday}` : ''}${hits.map((m) => ` · ${m.label}`).join('')}`}
              className={['rcal__cell', c.outside && 'is-out', inRange && 'is-range', edge && 'is-edge', holiday && 'is-holiday']
                .filter(Boolean).join(' ')}
              onClick={() => pick(c.key)} onMouseEnter={() => setHover(c.key)}
            >
              <span className={`rcal__num ${c.key === today ? 'is-today' : ''}`}>{c.day}</span>
              {holiday && <span className="rcal__tag rcal__tag--holiday" title={holiday}>{holiday}</span>}
              {hits.map((m, i) => <span key={i} className={`rcal__tag rcal__tag--${m.tone ?? 'pending'}`} title={m.label}>{m.label}</span>)}
            </button>
          )
        })}
      </div>
    </div>
  )
}
