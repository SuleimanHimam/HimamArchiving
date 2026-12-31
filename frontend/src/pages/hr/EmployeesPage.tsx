import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { FileSpreadsheet, FolderOpen, MapPin, UserPlus } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError, EMPLOYEE_CATEGORIES, hrApi, type EmployeeCategory, type SaveEmployee } from '../../lib/hr'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'
import { EmployeeStatusPill, PageHead } from './hrShared'
import EmployeeImport from './EmployeeImport'
import EmployeeSites from './EmployeeSites'
import { day, useAccounts, useSites, useUnitOptions } from '../../lib/hrHooks'
import { organization } from '../../lib/organization'

const PAGE_SIZE = 25

/** قائمة الموظفين: the core register, scoped by the server to the caller's units. */
export default function EmployeesPage() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [status, setStatus] = useState('')
  const [page, setPage] = useState(1)
  const [open, setOpen] = useState<'add' | 'import' | 'sites' | null>(null)
  const toggle = (panel: 'add' | 'import' | 'sites') => setOpen((o) => (o === panel ? null : panel))

  const { data, isLoading, isError } = useQuery({
    queryKey: ['hr', 'employees', search, status, page],
    queryFn: () => hrApi.employees({ search: search || undefined, status: status || undefined, page, pageSize: PAGE_SIZE }),
    placeholderData: keepPreviousData,
  })

  return (
    <div>
      <PageHead title={t('hr.employees.title')}>
        {auth.hasPermission('HrActions.Create') && (
          <button className="btn btn-primary" onClick={() => navigate('/app/hr-actions?new=Hire')}>
            <UserPlus size={15} aria-hidden /> {t('hr.employees.newHire')}
          </button>
        )}
        {auth.hasPermission('Employees.Create') && (
          <button className="btn btn-ghost" onClick={() => toggle('add')}>{t('hr.employees.addExisting')}</button>
        )}
        {auth.hasPermission('Employees.Create') && auth.hasPermission('HrProfile.Edit') && (
          <button className="btn btn-ghost" onClick={() => toggle('import')}>
            <FileSpreadsheet size={15} aria-hidden /> {t('hr.import.open')}
          </button>
        )}
        {auth.hasPermission('Employees.Edit') && (
          <button className="btn btn-ghost" onClick={() => toggle('sites')}>
            <MapPin size={15} aria-hidden /> {t('hr.sites.open')}
          </button>
        )}
      </PageHead>

      {open === 'sites' && <EmployeeSites onDone={() => setOpen(null)} />}
      {open === 'add' && <AddExistingForm onDone={() => setOpen(null)} />}
      {open === 'import' && <EmployeeImport onDone={() => setOpen(null)} />}

      <section className="doc-card">
        <div className="form-grid">
          <LabeledInput label={t('hr.common.search')} placeholder={t('hr.employees.searchPlaceholder')} value={search}
            onChange={(e) => { setSearch(e.target.value); setPage(1) }} containerClassName="field--wide" />
          <LabeledSelect label={t('hr.common.status')} value={status} onChange={(e) => { setStatus(e.target.value); setPage(1) }}>
            <option value="">{t('hr.common.all')}</option>
            {(['Active', 'Suspended', 'Terminated'] as const).map((s) => <option key={s} value={s}>{t(`hr.employeeStatus.${s}`)}</option>)}
          </LabeledSelect>
        </div>

        <div className="table-scroll">
          <table className="reg-table">
            <thead>
              <tr>
                <th>{t('hr.employees.number')}</th><th>{t('hr.employees.name')}</th><th>{t('hr.employees.category')}</th>
                <th>{t('hr.employees.unit')}</th><th>{t('hr.employees.jobTitle')}</th><th>{t('hr.employees.hireDate')}</th>
                <th>{t('hr.common.status')}</th><th aria-label={t('hr.common.actions')} />
              </tr>
            </thead>
            <tbody>
              {isLoading && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loading')}</td></tr>}
              {isError && <tr><td colSpan={8} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
              {data && data.items.length === 0 && <tr><td colSpan={8} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {data?.items.map((e) => (
                <tr key={e.id} className="reg-row" onDoubleClick={() => navigate(`/app/hr-employees/${e.id}`)}>
                  <td>{e.employeeNumber}</td>
                  <td>{e.fullName}</td>
                  <td>{t(`hr.category.${e.category}`)}</td>
                  <td>{e.orgUnitName ?? '—'}</td>
                  <td>{e.jobTitle}</td>
                  <td>{day(e.hireDate)}</td>
                  <td><EmployeeStatusPill status={e.status} /></td>
                  <td className="row-actions">
                    {auth.hasPermission('HrProfile.View') && (
                      <button className="btn btn-ghost btn-sm" title={t('hr.employees.openFile')} aria-label={t('hr.employees.openFile')}
                        onClick={() => navigate(`/app/hr-employees/${e.id}`)}>
                        <FolderOpen size={14} aria-hidden />
                      </button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        {data && (
          <div className="row-actions" style={{ justifyContent: 'space-between', marginTop: '.75rem' }}>
            <span className="muted">{t('hr.common.count', { count: data.totalCount })}</span>
            <span className="row-actions">
              <button className="btn btn-ghost btn-sm" disabled={page <= 1} onClick={() => setPage((p) => p - 1)}>{t('hr.common.prev')}</button>
              <span className="muted">{page} / {Math.max(1, data.totalPages)}</span>
              <button className="btn btn-ghost btn-sm" disabled={page >= data.totalPages} onClick={() => setPage((p) => p + 1)}>{t('hr.common.next')}</button>
            </span>
          </div>
        )}
      </section>
    </div>
  )
}

/** Launch data only: current staff entered once at go-live. New staff come through a hire action. */
function AddExistingForm({ onDone }: { onDone: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const unitOptions = useUnitOptions()
  const sites = useSites()
  const accounts = useAccounts()
  const [busy, setBusy] = useState(false)
  const [f, setF] = useState<SaveEmployee>({
    employeeNumber: '', fullName: '', fullNameEn: null, category: 'Civil', orgUnitId: 0, positionId: null,
    jobTitle: '', siteId: null, hireDate: null, userId: null,
  })
  const set = <K extends keyof SaveEmployee>(k: K, v: SaveEmployee[K]) => setF((x) => ({ ...x, [k]: v }))
  // Seats of the chosen unit; one held by someone else is shown but cannot be picked (the server re-checks).
  const seats = useQuery({
    queryKey: ['hr', 'positions', f.orgUnitId],
    queryFn: () => organization.positions(f.orgUnitId),
    enabled: f.orgUnitId > 0,
  }).data ?? []

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      await hrApi.createEmployee({ ...f, fullNameEn: f.fullNameEn || null })
      toast.success(t('hr.common.saved'))
      await qc.invalidateQueries({ queryKey: ['hr', 'employees'] })
      onDone()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  return (
    <section className="doc-card">
      <p className="muted">{t('hr.employees.addExistingHint')}</p>
      <form className="form-grid" onSubmit={submit}>
        <LabeledInput label={t('hr.employees.number')} required value={f.employeeNumber} onChange={(e) => set('employeeNumber', e.target.value)} />
        <LabeledInput label={t('hr.employees.name')} required value={f.fullName} onChange={(e) => set('fullName', e.target.value)} containerClassName="field--wide" />
        <LabeledInput label={t('hr.employees.nameEn')} value={f.fullNameEn ?? ''} onChange={(e) => set('fullNameEn', e.target.value)} dir="ltr" />
        <LabeledSelect label={t('hr.employees.category')} value={f.category} onChange={(e) => set('category', e.target.value as EmployeeCategory)}>
          {/* No military staff at the authority today (meeting 28/12): not offered for a new record. */}
          {EMPLOYEE_CATEGORIES.filter((c) => c !== 'Military').map((c) => <option key={c} value={c}>{t(`hr.category.${c}`)}</option>)}
        </LabeledSelect>
        <LabeledSelect label={t('hr.employees.unit')} required value={f.orgUnitId || ''} onChange={(e) => setF((x) => ({ ...x, orgUnitId: Number(e.target.value), positionId: null }))}>
          <option value="" />
          {unitOptions.map((u) => <option key={u.id} value={u.id}>{u.label}</option>)}
        </LabeledSelect>
        <LabeledSelect label={t('hr.file.seat')} value={f.positionId ?? ''} disabled={!f.orgUnitId}
          onChange={(e) => {
            const seat = seats.find((s) => s.id === Number(e.target.value))
            // The seat's title is the natural job title; it stays editable.
            setF((x) => ({ ...x, positionId: seat?.id ?? null, jobTitle: x.jobTitle || seat?.title || '' }))
          }}>
          <option value="">{t('hr.common.none')}</option>
          {seats.filter((s) => s.isActive).map((s) => (
            <option key={s.id} value={s.id} disabled={s.currentOccupantUserId != null}>
              {s.title}{s.currentOccupantName ? ` — ${s.currentOccupantName}` : ''}
            </option>
          ))}
        </LabeledSelect>
        <LabeledInput label={t('hr.employees.jobTitle')} required value={f.jobTitle} onChange={(e) => set('jobTitle', e.target.value)} />
        <LabeledSelect label={t('hr.employees.site')} required value={f.siteId ?? ''} onChange={(e) => set('siteId', e.target.value ? Number(e.target.value) : null)}>
          <option value="" />
          {sites.filter((s) => s.isActive).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
        </LabeledSelect>
        <LabeledInput label={t('hr.employees.hireDate')} type="date" required value={f.hireDate ?? ''} onChange={(e) => set('hireDate', e.target.value || null)} />
        <LabeledSelect label={t('hr.account.label')} value={f.userId ?? ''} onChange={(e) => set('userId', e.target.value ? Number(e.target.value) : null)}>
          <option value="">{t('hr.account.none')}</option>
          {accounts.map((a) => <option key={a.id} value={a.id}>{a.fullName} · {a.email}</option>)}
        </LabeledSelect>
        <div className="form-actions">
          <button className="btn btn-primary" disabled={busy}>{t('hr.common.add')}</button>
          <button type="button" className="btn btn-ghost" onClick={onDone}>{t('hr.common.cancel')}</button>
        </div>
      </form>
    </section>
  )
}
