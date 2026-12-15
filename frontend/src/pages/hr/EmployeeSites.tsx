import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { apiError, hrApi } from '../../lib/hr'
import { useSites, useUnitOptions } from '../../lib/hrHooks'
import { LabeledSelect } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'

/** The most the server takes in one go. */
const BATCH = 200

/** The place of work of employees registered without one, for several at once. Whoever has one keeps it: it changes by a transfer only. */
export default function EmployeeSites({ onDone }: { onDone: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const sites = useSites()
  const units = useUnitOptions()
  const [orgUnitId, setOrgUnitId] = useState('')
  const [siteId, setSiteId] = useState('')
  const [picked, setPicked] = useState<number[]>([])
  const [busy, setBusy] = useState(false)
  const { data, isLoading, isError } = useQuery({
    queryKey: ['hr', 'employees', 'without-site', orgUnitId],
    queryFn: () => hrApi.employees({ withoutSite: true, orgUnitId: orgUnitId ? Number(orgUnitId) : undefined, pageSize: BATCH }),
  })
  const rows = data?.items ?? []
  const all = rows.length > 0 && picked.length === rows.length

  async function save() {
    setBusy(true)
    try {
      const r = await hrApi.fillSites(Number(siteId), picked)
      toast.success(t('hr.sites.saved', r))
      setPicked([])
      await qc.invalidateQueries({ queryKey: ['hr', 'employees'] })
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  return (
    <section className="doc-card">
      <p className="muted">{t('hr.sites.hint')}</p>
      <div className="form-grid">
        <LabeledSelect label={t('hr.employees.unit')} value={orgUnitId} onChange={(e) => { setOrgUnitId(e.target.value); setPicked([]) }}>
          <option value="">{t('hr.common.all')}</option>
          {units.map((u) => <option key={u.id} value={u.id}>{u.label}</option>)}
        </LabeledSelect>
        <LabeledSelect label={t('hr.employees.site')} value={siteId} onChange={(e) => setSiteId(e.target.value)}>
          <option value="" />
          {sites.filter((s) => s.isActive).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
        </LabeledSelect>
      </div>
      <div className="table-scroll" style={{ maxBlockSize: '22rem' }}>
        <table className="reg-table">
          <thead>
            <tr>
              <th><input type="checkbox" aria-label={t('hr.sites.all')} checked={all} disabled={rows.length === 0}
                onChange={(e) => setPicked(e.target.checked ? rows.map((r) => r.id) : [])} /></th>
              <th>{t('hr.employees.number')}</th><th>{t('hr.employees.name')}</th><th>{t('hr.employees.unit')}</th><th>{t('hr.employees.jobTitle')}</th>
            </tr>
          </thead>
          <tbody>
            {isLoading && <tr><td colSpan={5} className="reg-empty">{t('hr.common.loading')}</td></tr>}
            {isError && <tr><td colSpan={5} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
            {data && rows.length === 0 && <tr><td colSpan={5} className="reg-empty">{t('hr.sites.none')}</td></tr>}
            {rows.map((r) => (
              <tr key={r.id}>
                <td><input type="checkbox" aria-label={r.fullName} checked={picked.includes(r.id)}
                  onChange={(e) => setPicked((p) => (e.target.checked ? [...p, r.id] : p.filter((x) => x !== r.id)))} /></td>
                <td>{r.employeeNumber}</td><td>{r.fullName}</td><td>{r.orgUnitName ?? '—'}</td><td>{r.jobTitle}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {data && data.totalCount > rows.length && <p className="muted">{t('hr.sites.more', { shown: rows.length, total: data.totalCount })}</p>}
      <div className="form-actions">
        <button className="btn btn-primary" disabled={busy || !siteId || picked.length === 0} onClick={() => void save()}>{t('hr.sites.save', { n: picked.length })}</button>
        <button type="button" className="btn btn-ghost" onClick={onDone}>{t('hr.common.cancel')}</button>
      </div>
    </section>
  )
}
