import { Fragment, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Undo2, Wrench } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError } from '../../lib/hr'
import { day } from '../../lib/hrHooks'
import { supply, type AssetDto } from '../../lib/supply'
import { useWarehouses } from '../../lib/supplyHooks'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'
import { AssetStatusPill, AssetValue } from './supplyShared'

/** Custody list: the «العهدة» tab of the personnel file (§8.2), read-only, and «عهدتي» in self-service, where a piece can be returned. */
export default function CustodyTable({ employeeId }: { employeeId: number | 'me' }) {
  const { t } = useTranslation()
  const [returning, setReturning] = useState<number | null>(null)
  const { data, isLoading, isError } = useQuery({
    queryKey: ['supply', 'custodyOf', employeeId],
    queryFn: () => (employeeId === 'me' ? supply.myCustody() : supply.employeeCustody(employeeId)),
    retry: false,
  })
  // Choosing the warehouse needs its list, which comes with asking for supplies.
  const mine = employeeId === 'me' && auth.hasPermission('SelfService.Create') && auth.hasPermission('SupplyRequests.Create')
  const columns = mine ? 7 : 6
  return (
    <div className="table-scroll">
      <table className="reg-table">
        <thead><tr><th>{t('sup.asset.number')}</th><th>{t('sup.item.item')}</th><th>{t('sup.asset.serial')}</th><th>{t('hr.common.status')}</th>
          <th className="num">{t('sup.asset.value')}</th><th>{t('sup.asset.lastCounted')}</th>{mine && <th aria-label={t('hr.common.actions')} />}</tr></thead>
        <tbody>
          {isLoading && <tr><td colSpan={columns} className="reg-empty">{t('hr.common.loading')}</td></tr>}
          {isError && <tr><td colSpan={columns} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
          {data?.length === 0 && <tr><td colSpan={columns} className="reg-empty">{t('sup.custody.none')}</td></tr>}
          {data?.map((a) => (
            <Fragment key={a.id}>
              <tr>
                <td dir="ltr" className="mono">{a.assetNumber}</td><td>{a.itemName}</td><td dir="ltr">{a.serialNumber ?? '—'}</td>
                <td><AssetStatusPill status={a.status} /></td><td className="num"><AssetValue value={a.value} /></td><td dir="ltr">{day(a.lastCountedDate)}</td>
                {mine && (
                  <td>
                    {a.pendingReturn ? <span className="muted">{t('sup.custody.returnPending', { number: a.pendingReturn })}</span>
                      : a.status === 'InCustody' && returning !== a.id && (
                        <span className="row-actions">
                          <button className="btn btn-ghost btn-sm" onClick={() => setReturning(a.id)}><Undo2 size={14} aria-hidden /> {t('sup.custody.return')}</button>
                          {auth.hasPermission('SupplyMaintenance.Create') && (
                            <Link className="btn btn-ghost btn-sm" to={`/app/supply-maintenance?asset=${a.id}`}><Wrench size={14} aria-hidden /> {t('sup.wo.report')}</Link>
                          )}
                        </span>
                      )}
                  </td>
                )}
              </tr>
              {mine && returning === a.id && <tr><td colSpan={columns}><ReturnForm asset={a} onDone={() => setReturning(null)} /></td></tr>}
            </Fragment>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/** The piece stays in the employee's custody until the keeper of the warehouse says it arrived. */
function ReturnForm({ asset, onDone }: { asset: AssetDto; onDone: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const warehouses = useWarehouses().filter((w) => w.isActive && w.kind !== 'Maintenance')
  const [warehouseId, setWarehouseId] = useState(0)
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const to = warehouseId || warehouses[0]?.id || 0

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      const number = await supply.returnMine({ assetIds: [asset.id], warehouseId: to, note: note || null })
      toast.success(t('sup.custody.returned', { number }))
      onDone()
      await qc.invalidateQueries({ queryKey: ['supply', 'custodyOf'] })
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  return (
    <form className="form-grid" onSubmit={submit}>
      <LabeledSelect label={t('sup.doc.toWarehouse')} required value={to || ''} onChange={(e) => setWarehouseId(Number(e.target.value))}>
        {warehouses.map((w) => <option key={w.id} value={w.id}>{w.name}</option>)}
      </LabeledSelect>
      <LabeledInput label={t('hr.common.notes')} maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} />
      <p className="muted field--wide" style={{ margin: 0 }}>{t('sup.custody.returnHint')}</p>
      <div className="form-actions">
        <button className="btn btn-primary btn-sm" disabled={busy || !to}>{t('sup.custody.send')}</button>
        <button type="button" className="btn btn-ghost btn-sm" onClick={onDone}>{t('hr.common.cancel')}</button>
      </div>
    </form>
  )
}
