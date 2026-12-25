import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery } from '@tanstack/react-query'
import { Plus } from 'lucide-react'
import { auth } from '../../lib/auth'
import { useAct } from '../../lib/financeHooks'
import { parking, type LotSettingDto, type VehicleTypeDto } from '../../lib/parking'
import { LabeledInput } from '../../components/ui/labeled-input'
import { PageHead } from '../hr/hrShared'
import '../documents/documents.css'
import '../supply/supply.css'
import '../finance/finance.css'
import './parking.css'

/** المواقف: how many cars each holds and how many are in it now, and the list of vehicle types. */
export default function LotsPage() {
  const { t } = useTranslation()
  const mayEdit = auth.hasPermission('ParkingLots.Edit')
  const { data, isLoading, isError } = useQuery({ queryKey: ['parking', 'lots'], queryFn: parking.lots })
  const cols = mayEdit ? 6 : 5
  return (
    <div>
      <PageHead title={t('park.lots.title')} />
      {mayEdit && <p className="muted" style={{ marginTop: '-.5rem' }}>{t('park.lots.hint')}</p>}
      <section className="doc-card" style={{ marginBottom: '1rem' }}>
        <div className="table-scroll">
          <table className="reg-table fin-table">
            <thead><tr><th>{t('fin.common.site')}</th><th>{t('park.lot')}</th><th className="num">{t('park.lots.present')}</th><th className="num">{t('park.lots.capacity')}</th><th>{t('park.lots.vip')}</th>{mayEdit && <th>{t('hr.common.actions')}</th>}</tr></thead>
            <tbody>
              {isLoading && <tr><td colSpan={cols} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={cols} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data?.length === 0 && <tr><td colSpan={cols} className="reg-empty">{t('park.lots.none')}</td></tr>}
              {data?.map((l) => <LotRow key={`${l.locationId}:${l.capacity}:${l.isVip}`} lot={l} mayEdit={mayEdit} />)}
            </tbody>
          </table>
        </div>
      </section>
      <VehicleTypes mayEdit={mayEdit} />
    </div>
  )
}

function LotRow({ lot: l, mayEdit }: { lot: LotSettingDto; mayEdit: boolean }) {
  const { t } = useTranslation()
  const { busy, act } = useAct()
  const [capacity, setCapacity] = useState(l.capacity == null ? '' : `${l.capacity}`)
  const [isVip, setVip] = useState(l.isVip)
  const changed = capacity !== `${l.capacity ?? ''}` || isVip !== l.isVip
  const full = l.capacity != null && l.present >= l.capacity
  return (
    <tr>
      <td>{l.siteName}</td><td>{l.name}</td><td className={`num${full ? ' is-low-num' : ''}`}>{l.present}</td>
      {mayEdit ? (
        <>
          <td className="num"><input type="number" className="input" inputMode="numeric" min={1} max={10000} dir="ltr" style={{ inlineSize: '6rem' }} aria-label={`${t('park.lots.capacity')} ${l.name}`} value={capacity} onChange={(e) => setCapacity(e.target.value)} /></td>
          <td><input type="checkbox" aria-label={`${t('park.lots.vip')} ${l.name}`} checked={isVip} onChange={(e) => setVip(e.target.checked)} /></td>
          <td><button type="button" className="btn btn-primary btn-sm" disabled={busy || !changed || !(Number(capacity) > 0)} onClick={() => void act(() => parking.saveLot(l.locationId, { capacity: Number(capacity), isVip }), () => t('hr.common.saved'))}>{t('hr.common.save')}</button></td>
        </>
      ) : <><td className="num">{l.capacity ?? t('park.lots.unset')}</td><td>{t(l.isVip ? 'hr.common.yes' : 'hr.common.no')}</td></>}
    </tr>
  )
}

function VehicleTypes({ mayEdit }: { mayEdit: boolean }) {
  const { t } = useTranslation()
  const { busy, act } = useAct()
  const [name, setName] = useState('')
  const { data, isError } = useQuery({ queryKey: ['parking', 'types'], queryFn: parking.vehicleTypes })
  return (
    <section className="doc-card" style={{ display: 'grid', gap: '.8rem' }}>
      <h3 className="detail-h3" style={{ margin: 0 }}>{t('park.types.title')}</h3>
      {isError && <p className="muted">{t('hr.common.loadFailed')}</p>}
      {data?.length === 0 && <p className="muted">{t('park.types.none')}</p>}
      {data?.map((x) => mayEdit ? <TypeRow key={`${x.id}:${x.name}:${x.isActive}`} type={x} /> : <span key={x.id}>{x.name}{!x.isActive && ` (${t('hr.common.inactive')})`}</span>)}
      {mayEdit && (
        <form className="parking-type" onSubmit={(e) => {
          e.preventDefault()
          void act(() => parking.saveVehicleType(null, { name, isActive: true }), () => t('hr.common.saved')).then((ok) => { if (ok) setName('') })
        }}>
          <LabeledInput label={t('park.types.add')} containerClassName="grow" maxLength={100} value={name} onChange={(e) => setName(e.target.value)} />
          <button className="btn btn-success" disabled={busy || !name.trim()}><Plus size={16} aria-hidden /> {t('hr.common.add')}</button>
        </form>
      )}
    </section>
  )
}

function TypeRow({ type: x }: { type: VehicleTypeDto }) {
  const { t } = useTranslation()
  const { busy, act } = useAct()
  const [name, setName] = useState(x.name)
  const save = (b: { name: string; isActive: boolean }) => void act(() => parking.saveVehicleType(x.id, b), () => t('hr.common.saved'))
  return (
    <div className="parking-type">
      <LabeledInput label={t('park.types.name')} containerClassName="grow" maxLength={100} value={name} onChange={(e) => setName(e.target.value)} />
      <label className="row-actions"><input type="checkbox" checked={x.isActive} disabled={busy} onChange={(e) => save({ name: x.name, isActive: e.target.checked })} /> {t('hr.common.active')}</label>
      <button type="button" className="btn btn-primary btn-sm" disabled={busy || !name.trim() || name === x.name} onClick={() => save({ name, isActive: x.isActive })}>{t('hr.common.save')}</button>
    </div>
  )
}
