import { useTranslation } from 'react-i18next'
import { day } from '../../lib/hrHooks'
import { money, punchTime } from '../../lib/hrTime'
import type { DepositStatus, ShiftStatus } from '../../lib/finance'
import '../documents/documents.css'
import '../supply/supply.css'
import './finance.css'

/* Pieces shared by the cash desk screens. */

const SHIFT_PILL: Record<ShiftStatus, string> = { Open: 's-inprogress', Closed: 's-onhold', Counted: 's-assigned', Reconciled: 's-closed' }
const DEPOSIT_PILL: Record<DepositStatus, string> = { AwaitingSlip: 's-overdue', AwaitingMatch: 's-assigned', Matched: 's-closed', Cancelled: 's-archived' }

export function ShiftStatusPill({ status }: { status: ShiftStatus }) {
  const { t } = useTranslation()
  return <span className={`status-pill ${SHIFT_PILL[status]}`}>{t(`fin.shiftStatus.${status}`)}</span>
}

export function DepositStatusPill({ status }: { status: DepositStatus }) {
  const { t } = useTranslation()
  return <span className={`status-pill ${DEPOSIT_PILL[status]}`}>{t(`fin.depositStatus.${status}`)}</span>
}

/** Day and time on the Palestine clock. */
export const At = ({ value }: { value: string | null }) => <span dir="ltr">{value ? `${day(value)} ${punchTime(value)}` : '—'}</span>

export const Shekels = ({ value }: { value: number | null }) => <span dir="ltr">{value == null ? '—' : `${money(value)} ₪`}</span>

/** A difference: none reads calm, any other stands out. */
export function Difference({ value }: { value: number | null }) {
  if (value == null) return <>—</>
  return (
    <span dir="ltr" style={value === 0 ? { color: 'var(--ok)' } : { color: 'var(--seal)', fontWeight: 700 }}>
      {value > 0 ? '+' : ''}{money(value)} ₪
    </span>
  )
}
