import { useEffect, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { DoorOpen, Fingerprint, MapPin, Undo2 } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError } from '../../lib/hr'
import { hrTime, punchTime, type MyPunchDto, type MyPunchStatusDto, type PunchKind } from '../../lib/hrTime'
import { currentFix, FixError, locationBlocked, deviceId } from '../../lib/geo'
import { duration, minutesBetween, minutesLeft, nowHebron, punchLabel } from '../../lib/departures'
import { todayHebron } from '../../lib/hrtUtils'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { useToast } from '../../components/toast'
import { Check } from './hrtShared'

const MY_PUNCH = ['hr', 'me', 'punch'] as const

/** The punch from this device: one button for the working day, one for going out during it. The server decides, from where the
    device says it is and from the punches before it, devices at the gate included, whether it can be. */
export default function LocationPunch() {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const { confirm, choose } = useConfirmDialog()
  const status = useQuery({ queryKey: MY_PUNCH, queryFn: hrTime.myPunch, retry: false })
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const [leaving, setLeaving] = useState(false)
  const s = status.data
  if (!s) return null
  // Switched off at the authority (meeting 28/12: attendance comes from the devices), so nothing is offered.
  if (!s.enabled) return null

  const placed = s.sites.filter((x) => x.hasLocation)
  const blocked = locationBlocked()
  const stuck = busy || placed.length === 0 || !!blocked

  async function punch(kind: PunchKind, note: string | null = null): Promise<MyPunchDto | null> {
    setBusy(true)
    setProblem(null)
    try {
      const fix = await currentFix()
      const done = await hrTime.punch({ latitude: fix.latitude, longitude: fix.longitude, accuracy: fix.accuracy, deviceId: deviceId(), kind, note })
      toast.success(t('hrt.punch.doneKind', { kind: t(`hrt.punch.kind.${kind}`), time: punchTime(done.at), site: done.siteName }))
      setLeaving(false)
      return done
    } catch (err) {
      // The server's own words say how far, how rough the fix was, or what is out of order.
      setProblem(err instanceof FixError ? t(`geo.${err.reason}`) : apiError(err, t('hrt.punch.failed')))
      return null
    } finally {
      await qc.invalidateQueries({ queryKey: MY_PUNCH })
      await qc.invalidateQueries({ queryKey: ['hr', 'me', 'attendance'] })
      await qc.invalidateQueries({ queryKey: ['hr', 'me', 'departures'] })
      setBusy(false)
    }
  }

  async function goOut(st: MyPunchStatusDto) {
    // A punch at the device reaches us later, so this is asked and not refused.
    if (st.state === 'None' && !await confirm({ title: t('hrt.punch.kind.Departure'), message: t('hrt.punch.noEntry'), confirmText: t('hrt.punch.goOn') })) return
    // The server lists only those whose time is not over.
    if (st.departures?.length) await punch('Departure')
    else setLeaving(true)
  }

  async function leave(st: MyPunchStatusDto) {
    const left = st.shiftStart && st.shiftEnd ? minutesLeft(nowHebron(), st.shiftStart, st.shiftEnd) : 0
    if (st.state === 'Away') {
      if (!await confirm({ title: t('hrt.punch.kind.Out'), message: t('hrt.punch.outWhileAway'), confirmText: t('hrt.punch.kind.Out') })) return
    } else if (left > 10) {
      const pick = await choose({
        title: t('hrt.punch.early', { left: duration(t, left) }),
        options: [
          { key: 'Departure', label: t('hrt.punch.kind.Departure'), description: t('hrt.punch.earlyDeparture') },
          { key: 'Out', label: t('hrt.punch.kind.Out'), description: t('hrt.punch.earlyOut') },
        ],
      })
      if (pick === 'Departure') return goOut(st)
      if (pick !== 'Out') return
    }
    await punch('Out')
  }

  return (
    <div style={{ display: 'grid', gap: '.6rem' }}>
    <div className="row-actions" style={{ flexWrap: 'wrap', alignItems: 'center', justifyContent: 'flex-start', gap: '.75rem' }}>
      {s.state === 'Away' && (
        <button type="button" className="btn btn-primary" disabled={stuck} onClick={() => void punch('Return')}>
          <Undo2 size={16} aria-hidden /> {t('hrt.punch.kind.Return')}
        </button>
      )}
      {s.state === 'None' && (
        <button type="button" className="btn btn-primary" disabled={stuck} onClick={() => void punch('In')}>
          <Fingerprint size={16} aria-hidden /> {t('hrt.punch.kind.In')}
        </button>
      )}
      {s.state === 'Left' && (
        <button type="button" className="btn btn-ghost" disabled={stuck} onClick={() => void punch('In')}>
          <Undo2 size={16} aria-hidden /> {t('hrt.punch.backToWork')}
        </button>
      )}
      {(s.state === 'In' || s.state === 'Away') && (
        <button type="button" className={s.state === 'In' ? 'btn btn-primary' : 'btn btn-ghost'} disabled={stuck} onClick={() => void leave(s)}>
          <Fingerprint size={16} aria-hidden /> {t('hrt.punch.kind.Out')}
        </button>
      )}
      {(s.state === 'In' || s.state === 'None') && (
        <button type="button" className="btn btn-ghost" disabled={stuck || leaving} onClick={() => void goOut(s)}>
          <DoorOpen size={16} aria-hidden /> {t('hrt.punch.kind.Departure')}
        </button>
      )}
      {busy && <span className="muted" role="status">{t('hrt.punch.locating')}</span>}
      <span className="muted">
        {placed.length === 0
          ? t('hrt.punch.noPlace')
          : placed.map((x) => <span key={x.id}><MapPin size={13} aria-hidden /> {t('hrt.punch.within', { site: x.name, meters: x.radiusMeters })} </span>)}
      </span>
    </div>
      {s.awaySince && <AwaySince since={s.awaySince} />}
      {leaving && <Departure status={s} busy={busy} onPunch={(note) => punch('Departure', note)} onCancel={() => setLeaving(false)} />}
      {blocked && <p role="alert" style={{ margin: 0, color: 'var(--seal)' }}>{t(`geo.${blocked}`)}</p>}
      {problem && <p role="alert" style={{ margin: 0, color: 'var(--seal)' }}>{problem}</p>}
      <span className="muted">
        {s.today.length === 0 ? t('hrt.punch.noneToday') : t('hrt.punch.today', { list: s.today.map((p) => punchLabel(t, p)).join('، ') })}
      </span>
      <span className="muted" style={{ fontSize: '.8rem' }}>{t('hrt.punch.kept')}</span>
    </div>
  )
}

function AwaySince({ since }: { since: string }) {
  const { t } = useTranslation()
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 30_000)
    return () => clearInterval(timer)
  }, [])
  const out = Math.max(0, Math.floor((now - new Date(since).getTime()) / 60_000))
  return <strong role="status">{t('hrt.punch.awaySince', { time: punchTime(since), for: duration(t, out) })}</strong>
}

/** Going out with no request for it: why, and, unless it is sent without one, until when, so that the manager can decide. */
function Departure({ status: s, busy, onPunch, onCancel }: {
  status: MyPunchStatusDto; busy: boolean; onPunch: (note: string) => Promise<MyPunchDto | null>; onCancel: () => void
}) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const types = (useQuery({ queryKey: ['hr', 'leaveTypes', 'active'], queryFn: () => hrTime.leaveTypes(true) }).data ?? []).filter((x) => x.kind === 'Departure')
  const [f, setF] = useState({ reason: '', back: '', type: '' })
  const [ask, setAsk] = useState(true)
  const asks = ask && types.length > 0 && auth.hasPermission('SelfService.Create')
  const type = types.find((x) => String(x.id) === f.type) ?? types[0]
  const usage = s.month?.find((u) => u.leaveTypeId === type?.id)
  const wanted = f.back ? minutesBetween(nowHebron(), f.back) / 60 : 0
  const over = asks && usage ? Math.max(0, wanted - usage.remaining) : 0

  async function submit(e: FormEvent) {
    e.preventDefault()
    const done = await onPunch(f.reason.trim())
    if (!done || !asks || !type) return
    // The way out is recorded whatever becomes of the request.
    try {
      const from = punchTime(done.at)
      const made = await hrTime.createLeave({ employeeId: null, leaveTypeId: type.id, fromDate: todayHebron(), toDate: todayHebron(), fromTime: from, toTime: f.back, substituteEmployeeId: null, reason: f.reason.trim() })
      await hrTime.submitLeave(made.id)
      toast.success(t('hrt.punch.requestSent'))
    } catch (err) { toast.error(t('hrt.punch.requestFailed', { why: apiError(err, t('hr.common.saveFailed')) })) }
    await qc.invalidateQueries({ queryKey: ['hr', 'me'] })
  }

  return (
    <form className="form-grid" onSubmit={submit}>
      {s.month?.map((u) => (
        <p key={u.leaveTypeId} className="field--wide" style={{ margin: 0 }}>
          {t('hrt.punch.monthUsed', { type: u.leaveTypeName, used: u.used + u.pending + u.unasked, limit: u.limitHours, left: u.remaining })}
        </p>
      ))}
      <LabeledInput label={t('hrt.punch.reason')} required maxLength={500} value={f.reason} onChange={(e) => setF({ ...f, reason: e.target.value })} containerClassName="field--wide" />
      {types.length > 0 && auth.hasPermission('SelfService.Create') && <div className="field--wide"><Check label={t('hrt.punch.askManager')} checked={ask} onChange={setAsk} /></div>}
      {asks && (
        <>
          <LabeledSelect label={t('hrt.leave.type')} value={String(type?.id ?? '')} onChange={(e) => setF({ ...f, type: e.target.value })}>
            {types.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
          </LabeledSelect>
          <LabeledInput label={t('hrt.punch.backAt')} type="time" dir="ltr" required min={nowHebron()} value={f.back} onChange={(e) => setF({ ...f, back: e.target.value })} />
        </>
      )}
      {over > 0 && <p className="field--wide" role="status" style={{ margin: 0, color: 'var(--seal)' }}>{t('hrt.punch.willExceed', { over: duration(t, Math.round(over * 60)) })}</p>}
      {!asks && <p className="muted field--wide" style={{ margin: 0 }}>{t('hrt.punch.unasked')}</p>}
      <div className="form-actions">
        <button className="btn btn-primary" disabled={busy}><DoorOpen size={16} aria-hidden /> {t(asks ? 'hrt.punch.goAndAsk' : 'hrt.punch.go')}</button>
        <button type="button" className="btn btn-ghost" onClick={onCancel}>{t('hr.common.cancel')}</button>
      </div>
    </form>
  )
}
