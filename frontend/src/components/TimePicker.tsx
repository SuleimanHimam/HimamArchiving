import { Clock, X } from 'lucide-react'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { from12, to12 } from '@/lib/timeText'
import './datepicker.css'

const pad = (n: number) => String(n).padStart(2, '0')
const HOURS = [12, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]
const MINUTES = Array.from({ length: 60 }, (_, i) => i)
const nowHebron = () =>
  new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Hebron', hour: '2-digit', minute: '2-digit', hour12: false }).format(new Date())

/** A time of day picked, not typed: hour, minute and morning/evening columns, like the date field's calendar.
 * Shown on a 12-hour clock in the UI's language; emits `HH:MM` (24 h), or "" when cleared, as `<input type="time">` does. */
export default function TimePicker({
  value, onChange, ariaLabel, disabled, clearable = true, id, inputClassName, required, min, max,
}: {
  value: string
  onChange: (hhmm: string) => void
  ariaLabel?: string
  disabled?: boolean
  clearable?: boolean
  id?: string
  inputClassName?: string
  required?: boolean
  /** `HH:MM` bounds, checked like the native field's: the form refuses to submit outside them. */
  min?: string
  max?: string
}) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(false)
  const boxRef = useRef<HTMLDivElement>(null)
  const popRef = useRef<HTMLDivElement>(null)
  const cur = to12(value)
  // What is picked before there is a whole time (a minute or a period before the hour); morning by default.
  // Once there is a time, it is read from the value itself.
  const [draft, setDraft] = useState<{ minute: number | null; pm: boolean }>({ minute: cur?.minute ?? null, pm: cur?.pm ?? false })
  const minute = cur?.minute ?? draft.minute
  const pm = cur?.pm ?? draft.pm

  useEffect(() => {
    if (!open) return
    const onDoc = (e: MouseEvent) => { if (boxRef.current && !boxRef.current.contains(e.target as Node)) setOpen(false) }
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false) }
    document.addEventListener('mousedown', onDoc)
    document.addEventListener('keydown', onKey)
    return () => { document.removeEventListener('mousedown', onDoc); document.removeEventListener('keydown', onKey) }
  }, [open])

  // Opened on a time: each column starts scrolled to its choice.
  useLayoutEffect(() => {
    if (!open) return
    popRef.current?.querySelectorAll<HTMLElement>('.is-selected').forEach((el) => {
      const col = el.parentElement
      if (col) col.scrollTop = el.offsetTop - col.clientHeight / 2 + el.clientHeight / 2
    })
  }, [open])

  const period = (isPm: boolean) => t(isPm ? 'timePicker.pm' : 'timePicker.am')
  const display = cur ? `${cur.hour}:${pad(cur.minute)} ${period(cur.pm)}` : ''
  const outOfRange = !!value && ((!!min && value < min) || (!!max && value > max))
  const rangeText = [min && `${t('timePicker.notBefore')} ${show(min)}`, max && `${t('timePicker.notAfter')} ${show(max)}`].filter(Boolean).join('، ')

  function show(hhmm: string) {
    const r = to12(hhmm)
    return r ? `${r.hour}:${pad(r.minute)} ${period(r.pm)}` : hhmm
  }

  const column = <T,>(label: string, items: T[], isSel: (x: T) => boolean, text: (x: T) => string, pick: (x: T) => void) => (
    <div className="tpk__group">
      <span className="tpk__head" aria-hidden>{label}</span>
      <div className="tpk__col" role="listbox" aria-label={label}>
        {items.map((x) => (
          <button key={String(x)} type="button" role="option" aria-selected={isSel(x)}
            className={`tpk__opt ${isSel(x) ? 'is-selected' : ''}`} onClick={() => pick(x)}>{text(x)}</button>
        ))}
      </div>
    </div>
  )

  return (
    <div className="dpk" ref={boxRef}>
      <div className="dpk__field">
        <input
          id={id} className={`dpk__input ${inputClassName ?? ''}`} readOnly disabled={disabled} value={display}
          aria-label={ariaLabel} aria-required={required} aria-haspopup="dialog" aria-expanded={open} placeholder=" "
          onClick={() => !disabled && setOpen((o) => !o)}
          onKeyDown={(e) => { if (!disabled && (e.key === 'Enter' || e.key === ' ' || e.key === 'ArrowDown')) { e.preventDefault(); setOpen(true) } }}
        />
        {(required || min || max) && (
          <input className="dpk__req" tabIndex={-1} aria-hidden required={required} disabled={disabled} value={value}
            placeholder=" " onChange={() => {}}
            // The value changes without an input event, so the message is re-set from it each render.
            ref={(el) => el?.setCustomValidity(required && !value ? t('timePicker.required') : outOfRange ? rangeText : '')} />
        )}
        {clearable && display && !disabled && (
          <button type="button" className="dpk__clear" aria-label={t('timePicker.clear')} onClick={() => onChange('')}>
            <X size={13} aria-hidden /></button>
        )}
        <button type="button" className="dpk__btn" disabled={disabled} aria-haspopup="dialog" aria-expanded={open}
          aria-label={ariaLabel ?? t('timePicker.open')} onClick={() => setOpen((o) => !o)}><Clock size={15} aria-hidden /></button>
      </div>

      {open && !disabled && (
        <div className="dpk__pop tpk__pop" role="dialog" aria-label={ariaLabel} ref={popRef}>
          <div className="tpk__cols" dir="ltr">
            {column(t('timePicker.hour'), HOURS, (h) => cur?.hour === h, String, (h) => onChange(from12(h, minute ?? 0, pm)))}
            {column(t('timePicker.minute'), MINUTES, (m) => minute === m, pad,
              (m) => (cur ? onChange(from12(cur.hour, m, cur.pm)) : setDraft((d) => ({ ...d, minute: m }))))}
            {column(t('timePicker.period'), [false, true], (p) => pm === p, period,
              (p) => (cur ? onChange(from12(cur.hour, cur.minute, p)) : setDraft((d) => ({ ...d, pm: p }))))}
          </div>
          {outOfRange && <p className="tpk__warn" role="alert">{rangeText}</p>}
          <div className="dpk__foot tpk__foot">
            <button type="button" className="dpk__todaybtn" onClick={() => onChange(nowHebron())}>{t('timePicker.now')}</button>
            <button type="button" className="dpk__todaybtn" onClick={() => setOpen(false)}>{t('timePicker.done')}</button>
          </div>
        </div>
      )}
    </div>
  )
}
