import { useRef, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { DoorOpen, Search, X } from 'lucide-react'
import { useAct } from '../../lib/financeHooks'
import { apiError } from '../../lib/hr'
import { MAX_PASSENGERS, taxi, type GatePermitDto } from '../../lib/taxi'
import { LabeledInput } from '../../components/ui/labeled-input'
import { PageHead } from '../hr/hrShared'
import { At } from '../finance/financeShared'
import { PermitStatusPill, Plate } from './taxiShared'

/** البوابة: find the permit (a scanner types its number and sends Enter), count the passengers, let the vehicle out.
 *  No amounts: the gate has nothing to do with money. */
export default function GatePage() {
  const { t } = useTranslation()
  const box = useRef<HTMLFormElement>(null)
  const [typed, setTyped] = useState('')
  const [search, setSearch] = useState('')
  const { data, isLoading, isError, error, refetch } = useQuery({
    queryKey: ['taxi', 'gate', search], queryFn: () => taxi.gate(search), refetchInterval: 15_000, placeholderData: keepPreviousData,
  })

  function find(e: FormEvent) {
    e.preventDefault()
    if (typed.trim() === search) void refetch()
    else setSearch(typed.trim())
  }
  function clear() {
    setTyped('')
    setSearch('')
    box.current?.querySelector('input')?.focus()   // ready for the next paper
  }

  return (
    <div>
      <PageHead title={t('taxi.gate.title')} />
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('taxi.gate.subtitle')}</p>
      <form className="doc-card sup-scan" onSubmit={find} ref={box}>
        <LabeledInput label={t('taxi.gate.search')} data-scan autoFocus dir="ltr" autoComplete="off" value={typed} containerClassName="grow" onChange={(e) => setTyped(e.target.value)} />
        <button className="btn btn-primary"><Search size={16} aria-hidden /> {t('hr.common.search')}</button>
        {search && <button type="button" className="btn btn-ghost" onClick={clear}><X size={16} aria-hidden /> {t('taxi.gate.all')}</button>}
      </form>
      {isLoading && <p className="muted">{t('hr.common.loading')}</p>}
      {isError && <p role="alert" className="taxi-warning" style={{ marginTop: '1rem' }}>{apiError(error, t('hr.common.loadFailed'))}</p>}
      {data?.length === 0 && <p className="muted" style={{ marginTop: '1rem' }}>{t(search ? 'taxi.gate.notFound' : 'taxi.gate.none')}</p>}
      <div className="taxi-gate">{data?.map((p) => <GateCard key={p.id} permit={p} onDone={clear} />)}</div>
    </div>
  )
}

function GateCard({ permit: p, onDone }: { permit: GatePermitDto; onDone: () => void }) {
  const { t } = useTranslation()
  const { busy, act } = useAct()
  const [count, setCount] = useState('')

  async function confirm(e: FormEvent) {
    e.preventDefault()
    if (count !== '' && await act(() => taxi.confirm(p.id, Number(count)), () => t('taxi.gate.done', { plate: p.plateNumber }))) onDone()
  }

  return (
    <article className={`taxi-gate__card${p.isLate ? ' is-late' : ''}`}>
      <div className="row-actions" style={{ justifyContent: 'space-between' }}>
        <span className="taxi-gate__plate"><Plate value={p.plateNumber} /></span><PermitStatusPill status={p.status} late={p.isLate} />
      </div>
      <dl className="sup-facts">
        <dt>{t('fin.receipt.number')}</dt><dd><Plate value={p.number} /></dd>
        <dt>{t('fin.receipt.issuedAt')}</dt><dd><At value={p.issuedAt} /></dd>
        <dt>{t('taxi.driver')}</dt><dd>{p.driverName}</dd>
        <dt>{t('taxi.driverPermit')}</dt><dd><Plate value={p.driverPermitNumber} /></dd>
        <dt>{t('taxi.kind')}</dt><dd>{t(`taxi.kindName.${p.kind}`)}</dd>
        <dt>{t('taxi.movementLabel')}</dt><dd>{t(`taxi.movement.${p.movement}`)}</dd>
        <dt>{t('taxi.passengers')}</dt><dd><strong>{p.passengerCount}</strong></dd>
        {p.departedAt && <><dt>{t('taxi.departedAt')}</dt><dd><At value={p.departedAt} /></dd></>}
      </dl>
      {p.refusal ? <p role="alert" className="taxi-warning">{p.refusal}</p> : (
        <form onSubmit={confirm}>
          <LabeledInput label={t('taxi.gate.count')} required type="number" inputMode="numeric" min={0} max={MAX_PASSENGERS} step={1} dir="ltr" containerClassName="grow"
            value={count} onChange={(e) => setCount(e.target.value)} />
          <button className="btn btn-success" disabled={busy || count === ''}><DoorOpen size={17} aria-hidden /> {t('taxi.gate.confirm')}</button>
        </form>
      )}
    </article>
  )
}
