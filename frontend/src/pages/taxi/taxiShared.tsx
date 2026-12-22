import { useRef, type KeyboardEvent, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import type { PermitStatus } from '../../lib/taxi'
import '../documents/documents.css'
import '../supply/supply.css'
import '../finance/finance.css'
import './taxi.css'

/* Pieces shared by the taxi screens. */

const PILL: Record<PermitStatus, string> = { Issued: 's-inprogress', Departed: 's-closed', Cancelled: 's-archived' }

export function PermitStatusPill({ status, late }: { status: PermitStatus; late?: boolean }) {
  const { t } = useTranslation()
  return <span className={`status-pill ${late ? 's-overdue' : PILL[status]}`}>{t(late ? 'taxi.late' : `taxi.status.${status}`)}</span>
}

/** One of a few, as big buttons: what a tablet in the yard is pressed with. Arrow keys move between them. */
export function Choices<K extends string>({ label, required, options, value, onChange, width }: {
  label: string; required?: boolean; options: { key: K; text: ReactNode; hint?: ReactNode; disabled?: boolean }[]; value: K | null; onChange: (k: K) => void; width?: string
}) {
  const box = useRef<HTMLDivElement>(null)
  const open = options.filter((o) => !o.disabled)
  const focusable = open.some((o) => o.key === value) ? value : open[0]?.key

  function move(e: KeyboardEvent) {
    const rtl = getComputedStyle(e.currentTarget).direction === 'rtl'
    const step = e.key === 'ArrowDown' || e.key === (rtl ? 'ArrowLeft' : 'ArrowRight') ? 1 : e.key === 'ArrowUp' || e.key === (rtl ? 'ArrowRight' : 'ArrowLeft') ? -1 : 0
    if (!step || open.length === 0) return
    e.preventDefault()
    const next = open[(open.findIndex((o) => o.key === focusable) + step + open.length) % open.length].key
    onChange(next)
    box.current?.querySelector<HTMLButtonElement>(`[data-key="${next}"]`)?.focus()
  }

  return (
    <fieldset className="taxi-choices" style={width ? { ['--choice' as string]: width } : undefined}>
      <legend>{label}{required && <span className="taxi-required" aria-hidden> *</span>}</legend>
      <div ref={box} role="radiogroup" aria-label={label} aria-required={required} onKeyDown={move}>
        {options.map((o) => (
          <button key={o.key} type="button" role="radio" data-key={o.key} aria-checked={value === o.key} disabled={o.disabled}
            tabIndex={o.key === focusable ? 0 : -1} onClick={() => onChange(o.key)}>
            <span>{o.text}</span>{o.hint && <small>{o.hint}</small>}
          </button>
        ))}
      </div>
    </fieldset>
  )
}

export const Plate = ({ value }: { value: string }) => <span dir="ltr" className="mono">{value}</span>
