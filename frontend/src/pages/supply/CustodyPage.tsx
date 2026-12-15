import { useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { ArrowRight } from 'lucide-react'
import { day } from '../../lib/hrHooks'
import { apiError } from '../../lib/hr'
import { supply, money, num } from '../../lib/supply'
import { LabeledInput } from '../../components/ui/labeled-input'
import { PageHead } from '../hr/hrShared'
import ReportActions from './ReportActions'
import { AssetValue, AssetStatusPill, BlindNote, Folders } from './supplyShared'

type Mode = 'employee' | 'unit'

/** العهدة (screen 17): an employee's custody, or a department's — its assets, its staff's, and this month's consumption. */
export default function CustodyPage() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const holders = useQuery({ queryKey: ['supply', 'custody', 'holders'], queryFn: supply.custodyHolders })
  const [search, setSearch] = useState('')
  const preset = Number(params.get('employee')) || null
  const [mode, setMode] = useState<Mode>(preset ? 'employee' : 'unit')
  const [employeeId, setEmployeeId] = useState<number | null>(preset)
  const [unitId, setUnitId] = useState<number | null>(null)
  const query = mode === 'employee' ? { employeeId: employeeId ?? undefined } : { orgUnitId: unitId ?? undefined, includeStaff: true }
  const enabled = mode === 'employee' ? !!employeeId : !!unitId
  const { data, isLoading, isError, error } = useQuery({ queryKey: ['supply', 'custody', mode, employeeId, unitId], queryFn: () => supply.custody(query), enabled })

  // Those with something in their custody, not everybody there is. A department's is its own and its staff's, as its sheet is.
  const rows = useMemo(() => {
    const list = holders.data ?? []
    const all = mode === 'employee'
      ? list.filter((h) => h.employeeId !== null).map((h) => ({ id: h.employeeId!, name: h.employeeName ?? '', detail: `${h.employeeNumber} · ${h.orgUnitName}`, count: h.assetCount, value: h.totalValue }))
      : [...list.reduce((m, h) => {
          const u = m.get(h.orgUnitId) ?? { id: h.orgUnitId, name: h.orgUnitName, detail: '', count: 0, value: 0 }
          return m.set(h.orgUnitId, { ...u, count: u.count + h.assetCount, value: u.value + h.totalValue })
        }, new Map<number, { id: number; name: string; detail: string; count: number; value: number }>()).values()]
    const q = search.trim()
    return all.filter((r) => !q || r.name.includes(q) || r.detail.includes(q))
  }, [holders.data, mode, search])
  const pick = (id: number | null) => (mode === 'employee' ? setEmployeeId(id) : setUnitId(id))
  const chosen = rows.find((r) => r.id === (mode === 'employee' ? employeeId : unitId))

  return (
    <div>
      <PageHead title={t('sup.custody.title')}>
        <ReportActions report="custody" disabled={!data} params={mode === 'employee' ? { employeeId: employeeId ?? undefined } : { orgUnitId: unitId ?? undefined }} />
      </PageHead>
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('sup.custody.subtitle')}</p>
      <section className="doc-card" style={{ marginBottom: '1rem' }}>
        <Folders<Mode> value={mode} onChange={setMode} items={[{ key: 'employee', label: t('sup.custody.employee') }, { key: 'unit', label: t('sup.custody.unit') }]} />
        <div className="sup-toolbar">
          {enabled
            ? <><button className="btn btn-ghost btn-sm" onClick={() => pick(null)}><ArrowRight size={14} className="icon-dir" aria-hidden /> {t('sup.custody.backToList')}</button><strong>{chosen?.name}</strong></>
            : <LabeledInput label={t('hr.common.search')} value={search} onChange={(e) => setSearch(e.target.value)} containerClassName="grow" />}
          {data && (
            <span className="muted grow" style={{ textAlign: 'end' }}>
              {t('sup.custody.summary', { count: data.assetCount, value: money(data.totalValue) })}
              {mode === 'unit' && ` — ${t('sup.custody.consumption', { qty: num(data.consumptionThisMonth) })}`}
            </span>
          )}
        </div>
      </section>
      <BlindNote />
      {!enabled && (
        <section className="doc-card">
          <div className="table-scroll">
            <table className="reg-table">
              <thead><tr><th>{t(mode === 'employee' ? 'hrt.common.employee' : 'sup.req.unit')}</th>{mode === 'employee' && <th>{t('sup.custody.numberAndUnit')}</th>}
                <th className="num">{t('sup.custody.assets')}</th><th className="num">{t('sup.asset.value')}</th></tr></thead>
              <tbody>
                {holders.isLoading && <tr><td colSpan={4} className="reg-empty">{t('hr.common.loading')}</td></tr>}
                {holders.isError && <tr><td colSpan={4} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
                {holders.data && rows.length === 0 && <tr><td colSpan={4} className="reg-empty">{t('sup.custody.none')}</td></tr>}
                {rows.map((r) => (
                  <tr key={r.id} className="reg-row" onClick={() => pick(r.id)}>
                    <td><button type="button" className="btn btn-ghost btn-sm" onClick={() => pick(r.id)}>{r.name}</button></td>{mode === 'employee' && <td>{r.detail}</td>}
                    <td className="num">{r.count}</td><td className="num">{money(r.value)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}
      {enabled && (
        <section className="doc-card">
          <div className="table-scroll">
            <table className="reg-table">
              <thead>
                <tr><th>{t('sup.asset.number')}</th><th>{t('sup.item.item')}</th><th>{t('sup.asset.serial')}</th><th>{t('sup.asset.holder')}</th>
                  <th>{t('hr.common.status')}</th><th className="num">{t('sup.asset.value')}</th><th>{t('sup.asset.lastCounted')}</th></tr>
              </thead>
              <tbody>
                {isLoading && <tr><td colSpan={7} className="reg-empty">{t('hr.common.loading')}</td></tr>}
                {isError && <tr><td colSpan={7} className="reg-empty">{apiError(error, t('hr.common.loadFailed'))}</td></tr>}
                {data?.assets.length === 0 && <tr><td colSpan={7} className="reg-empty">{t('sup.custody.none')}</td></tr>}
                {data?.assets.map((a) => (
                  <tr key={a.id} className="reg-row" onClick={() => navigate(`/app/supply-assets/${a.id}`)}>
                    <td dir="ltr" className="mono">{a.assetNumber}</td><td>{a.itemName}</td><td dir="ltr">{a.serialNumber ?? '—'}</td>
                    <td>{a.holderName}</td><td><AssetStatusPill status={a.status} /></td><td className="num"><AssetValue value={a.value} /></td><td dir="ltr">{day(a.lastCountedDate)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}
    </div>
  )
}
