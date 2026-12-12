import { Fragment, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { LocateFixed, MapPin, Pencil, Plus, Trash2 } from 'lucide-react'
import { auth } from '../lib/auth'
import { apiError } from '../lib/hr'
import {
  sitesApi, SITE_LOCATION_KINDS, type SaveSite, type SaveSiteLocation, type SiteDto, type SiteLocationDto,
} from '../lib/sites'
import { LabeledInput, LabeledSelect } from './ui/labeled-input'
import { useExpandedRow, ExpandCell, ExpandHeadCell, ExpandedRow } from './ui/expandable-row'
import { useToast } from './toast'
import { useConfirmDialog } from './ui/confirm-dialog'
import { currentFix, FixError } from '../lib/geo'

const SITES_KEY = ['core', 'sites'] as const

/**
 * المعابر ومواقع العمل (QA report 34): the places an employee works at and a unit belongs to.
 * The API existed with no screen, so every "place of work" list was empty.
 */
export default function SitesSettings() {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const { confirm } = useConfirmDialog()
  const { toggle, isExpanded } = useExpandedRow<number>()
  const can = { create: auth.hasPermission('Sites.Create'), edit: auth.hasPermission('Sites.Edit'), remove: auth.hasPermission('Sites.Delete') }
  const { data, isLoading, isError } = useQuery({ queryKey: SITES_KEY, queryFn: sitesApi.list })
  const [form, setForm] = useState<SiteDto | 'new' | null>(null)

  // The HR and unit pickers cache sites under their own key.
  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: SITES_KEY }), qc.invalidateQueries({ queryKey: ['hr', 'sites'] })])

  async function remove(s: SiteDto) {
    if (!(await confirm({ message: t('sites.confirmDelete', { name: s.name }), destructive: true }))) return
    try {
      await sitesApi.remove(s.id)
      toast.success(t('sites.deleted'))
      await refresh()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  return (
    <section className="doc-card">
      <header className="row-actions" style={{ justifyContent: 'space-between', marginBottom: '.75rem' }}>
        <p className="muted" style={{ margin: 0 }}>{t('sites.hint')}</p>
        {can.create && !form && (
          <button type="button" className="btn btn-primary btn-sm" onClick={() => setForm('new')}>
            <Plus size={14} aria-hidden /> {t('sites.new')}
          </button>
        )}
      </header>

      {form && (
        <SiteForm key={form === 'new' ? 'new' : form.id} existing={form === 'new' ? null : form}
          onDone={async () => { setForm(null); await refresh() }} onCancel={() => setForm(null)} />
      )}

      <div className="table-scroll">
        <table className="reg-table">
          <thead>
            <tr>
              <ExpandHeadCell />
              <th>{t('sites.code')}</th><th>{t('sites.name')}</th><th>{t('sites.nameEn')}</th><th>{t('sites.place')}</th><th>{t('hr.common.status')}</th>
              <th aria-label={t('hr.common.actions')} />
            </tr>
          </thead>
          <tbody>
            {isLoading && <tr><td colSpan={7} className="reg-empty">{t('hr.common.loading')}</td></tr>}
            {isError && <tr><td colSpan={7} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
            {data?.length === 0 && <tr><td colSpan={7} className="reg-empty">{t('sites.empty')}</td></tr>}
            {data?.map((s) => (
              <Fragment key={s.id}>
                <tr className="reg-row">
                  <ExpandCell expanded={isExpanded(s.id)} onToggle={() => toggle(s.id)} />
                  <td dir="ltr">{s.code}</td><td>{s.name}</td><td dir="ltr">{s.nameEn ?? '—'}</td>
                  <td>{s.latitude != null
                    ? <span title={`${s.latitude}, ${s.longitude}`}><MapPin size={13} aria-hidden /> {t('sites.placeSet', { radius: s.punchRadiusMeters ?? t('sites.generalRadius') })}</span>
                    : <span className="muted">{t('sites.placeUnset')}</span>}</td>
                  <td>{t(s.isActive ? 'hr.common.active' : 'sites.inactive')}</td>
                  <td className="row-actions">
                    {can.edit && (
                      <button type="button" className="btn btn-ghost btn-sm" title={t('hr.common.edit')} aria-label={t('hr.common.edit')} onClick={() => setForm(s)}>
                        <Pencil size={14} aria-hidden /></button>
                    )}
                    {can.remove && (
                      <button type="button" className="btn btn-ghost btn-sm" title={t('sites.delete')} aria-label={t('sites.delete')} onClick={() => void remove(s)}>
                        <Trash2 size={14} aria-hidden /></button>
                    )}
                  </td>
                </tr>
                <ExpandedRow colSpan={7} expanded={isExpanded(s.id)}>
                  {isExpanded(s.id) && <Locations site={s} can={can} />}
                </ExpandedRow>
              </Fragment>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  )
}

function SiteForm({ existing, onDone, onCancel }: { existing: SiteDto | null; onDone: () => Promise<unknown>; onCancel: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const [f, setF] = useState<SaveSite>(existing
    ? { name: existing.name, nameEn: existing.nameEn, code: existing.code, isActive: existing.isActive, rowVersion: existing.rowVersion,
        latitude: existing.latitude, longitude: existing.longitude, punchRadiusMeters: existing.punchRadiusMeters }
    : { name: '', nameEn: null, code: '', isActive: true, latitude: null, longitude: null, punchRadiusMeters: null })
  const [busy, setBusy] = useState(false)
  const [locating, setLocating] = useState(false)
  const num = (v: string) => (v.trim() === '' ? null : Number(v))

  // Standing at the site, the administrator takes its coordinates from their own device.
  async function here() {
    setLocating(true)
    try {
      const fix = await currentFix()
      setF((x) => ({ ...x, latitude: Number(fix.latitude.toFixed(6)), longitude: Number(fix.longitude.toFixed(6)) }))
      toast.success(t('sites.locatedHere', { accuracy: Math.round(fix.accuracy) }))
    } catch (err) { toast.error(t(`geo.${err instanceof FixError ? err.reason : 'unavailable'}`)) }
    finally { setLocating(false) }
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      await sitesApi.save(existing?.id ?? null, { ...f, nameEn: f.nameEn?.trim() || null })
      toast.success(t('hr.common.saved'))
      await onDone()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  return (
    <form className="form-grid" onSubmit={submit} style={{ marginBottom: '1rem' }}>
      <h4 className="detail-h3" style={{ gridColumn: '1 / -1', margin: 0 }}>{existing ? t('hr.common.edit') : t('sites.new')}</h4>
      <LabeledInput label={t('sites.code')} required dir="ltr" maxLength={32} value={f.code} onChange={(e) => setF((x) => ({ ...x, code: e.target.value }))} />
      <LabeledInput label={t('sites.name')} required maxLength={200} value={f.name} onChange={(e) => setF((x) => ({ ...x, name: e.target.value }))} />
      <LabeledInput label={t('sites.nameEn')} dir="ltr" maxLength={200} value={f.nameEn ?? ''} onChange={(e) => setF((x) => ({ ...x, nameEn: e.target.value }))} />
      <ActiveCheck checked={f.isActive} onChange={(v) => setF((x) => ({ ...x, isActive: v }))} />
      <LabeledInput label={t('sites.latitude')} type="number" dir="ltr" step="0.000001" min={-90} max={90} value={f.latitude ?? ''}
        onChange={(e) => setF((x) => ({ ...x, latitude: num(e.target.value) }))} />
      <LabeledInput label={t('sites.longitude')} type="number" dir="ltr" step="0.000001" min={-180} max={180} value={f.longitude ?? ''}
        onChange={(e) => setF((x) => ({ ...x, longitude: num(e.target.value) }))} />
      <LabeledInput label={t('sites.punchRadius')} type="number" dir="ltr" min={10} max={5000} value={f.punchRadiusMeters ?? ''}
        placeholder={t('sites.punchRadiusDefault')} onChange={(e) => setF((x) => ({ ...x, punchRadiusMeters: num(e.target.value) }))} />
      <div className="row-actions">
        <button type="button" className="btn btn-ghost btn-sm" disabled={locating} onClick={() => void here()}>
          <LocateFixed size={14} aria-hidden /> {t(locating ? 'sites.locating' : 'sites.useHere')}</button>
      </div>
      <p className="muted field--wide" style={{ margin: 0 }}>{t('sites.placeHint')}</p>
      <div className="form-actions">
        <button className="btn btn-primary" disabled={busy}>{t('hr.common.save')}</button>
        <button type="button" className="btn btn-ghost" onClick={onCancel}>{t('hr.common.cancel')}</button>
      </div>
    </form>
  )
}

function Locations({ site, can }: { site: SiteDto; can: { create: boolean; edit: boolean; remove: boolean } }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const { confirm } = useConfirmDialog()
  const key = ['core', 'sites', site.id, 'locations']
  const { data, isLoading, isError } = useQuery({ queryKey: key, queryFn: () => sitesApi.locations(site.id) })
  const [form, setForm] = useState<SiteLocationDto | 'new' | null>(null)
  const refresh = () => qc.invalidateQueries({ queryKey: key })

  async function remove(l: SiteLocationDto) {
    if (!(await confirm({ message: t('sites.confirmDeleteLocation', { name: l.name }), destructive: true }))) return
    try {
      await sitesApi.removeLocation(l.id)
      toast.success(t('sites.deleted'))
      await refresh()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  return (
    <div style={{ display: 'grid', gap: '.5rem' }}>
      <div className="row-actions" style={{ justifyContent: 'space-between' }}>
        <h4 className="detail-h3" style={{ margin: 0 }}>{t('sites.locations', { site: site.name })}</h4>
        {can.create && !form && (
          <button type="button" className="btn btn-ghost btn-sm" onClick={() => setForm('new')}>
            <Plus size={14} aria-hidden /> {t('sites.newLocation')}
          </button>
        )}
      </div>
      {form && (
        <LocationForm key={form === 'new' ? 'new' : form.id} siteId={site.id} existing={form === 'new' ? null : form}
          onDone={async () => { setForm(null); await refresh() }} onCancel={() => setForm(null)} />
      )}
      <table className="reg-table">
        <thead><tr><th>{t('sites.code')}</th><th>{t('sites.name')}</th><th>{t('sites.kind')}</th><th>{t('hr.common.status')}</th><th aria-label={t('hr.common.actions')} /></tr></thead>
        <tbody>
          {isLoading && <tr><td colSpan={5} className="reg-empty">{t('hr.common.loading')}</td></tr>}
          {isError && <tr><td colSpan={5} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
          {data?.length === 0 && <tr><td colSpan={5} className="reg-empty">{t('sites.noLocations')}</td></tr>}
          {data?.map((l) => (
            <tr key={l.id} className="reg-row">
              <td dir="ltr">{l.code}</td><td>{l.name}</td><td>{t(`sites.kinds.${l.kind}`)}</td>
              <td>{t(l.isActive ? 'hr.common.active' : 'sites.inactive')}</td>
              <td className="row-actions">
                {can.edit && (
                  <button type="button" className="btn btn-ghost btn-sm" title={t('hr.common.edit')} aria-label={t('hr.common.edit')} onClick={() => setForm(l)}>
                    <Pencil size={14} aria-hidden /></button>
                )}
                {can.remove && (
                  <button type="button" className="btn btn-ghost btn-sm" title={t('sites.delete')} aria-label={t('sites.delete')} onClick={() => void remove(l)}>
                    <Trash2 size={14} aria-hidden /></button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function LocationForm({ siteId, existing, onDone, onCancel }: {
  siteId: number; existing: SiteLocationDto | null; onDone: () => Promise<unknown>; onCancel: () => void
}) {
  const { t } = useTranslation()
  const toast = useToast()
  const [f, setF] = useState<SaveSiteLocation>(existing
    ? { name: existing.name, nameEn: existing.nameEn, code: existing.code, kind: existing.kind, isActive: existing.isActive, rowVersion: existing.rowVersion }
    : { name: '', nameEn: null, code: '', kind: 'Office', isActive: true })
  const [busy, setBusy] = useState(false)

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      await sitesApi.saveLocation(siteId, existing?.id ?? null, { ...f, nameEn: f.nameEn?.trim() || null })
      toast.success(t('hr.common.saved'))
      await onDone()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  return (
    <form className="form-grid" onSubmit={submit}>
      <LabeledInput label={t('sites.code')} required dir="ltr" maxLength={32} value={f.code} onChange={(e) => setF((x) => ({ ...x, code: e.target.value }))} />
      <LabeledInput label={t('sites.name')} required maxLength={200} value={f.name} onChange={(e) => setF((x) => ({ ...x, name: e.target.value }))} />
      <LabeledInput label={t('sites.nameEn')} dir="ltr" maxLength={200} value={f.nameEn ?? ''} onChange={(e) => setF((x) => ({ ...x, nameEn: e.target.value }))} />
      <LabeledSelect label={t('sites.kind')} required value={f.kind} onChange={(e) => setF((x) => ({ ...x, kind: e.target.value as SaveSiteLocation['kind'] }))}>
        {SITE_LOCATION_KINDS.map((k) => <option key={k} value={k}>{t(`sites.kinds.${k}`)}</option>)}
      </LabeledSelect>
      <ActiveCheck checked={f.isActive} onChange={(v) => setF((x) => ({ ...x, isActive: v }))} />
      <div className="form-actions">
        <button className="btn btn-primary" disabled={busy}>{t('hr.common.save')}</button>
        <button type="button" className="btn btn-ghost" onClick={onCancel}>{t('hr.common.cancel')}</button>
      </div>
    </form>
  )
}

function ActiveCheck({ checked, onChange }: { checked: boolean; onChange: (v: boolean) => void }) {
  const { t } = useTranslation()
  return (
    <label style={{ display: 'flex', gap: '.4rem', alignItems: 'center' }}>
      <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} />
      {t('hr.common.active')}
    </label>
  )
}
