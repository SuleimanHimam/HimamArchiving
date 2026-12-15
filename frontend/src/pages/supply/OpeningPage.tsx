import { useState, type ChangeEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Download, Lock, Upload } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError } from '../../lib/hr'
import { day, useUnitOptions } from '../../lib/hrHooks'
import { supply, type OpeningImportDto } from '../../lib/supply'
import { LabeledSelect } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { PageHead } from '../hr/hrShared'
import { DocStatusPill } from './supplyShared'

const STEPS = ['template', 'upload', 'errors', 'document', 'lock'] as const

/** استيراد الأرصدة الافتتاحية (screen 20, §5.3): five steps, may run in stages, then locked for good. */
export default function OpeningPage() {
  const { t } = useTranslation()
  const toast = useToast()
  const navigate = useNavigate()
  const qc = useQueryClient()
  const { confirm } = useConfirmDialog()
  // The warehouse's keeper uploads, the supply manager approves and locks (management's decision, 2026-12-15).
  const canUpload = auth.hasPermission('SupplyOpening.Create')
  const canLock = auth.hasPermission('SupplyOpening.Edit')
  const { data } = useQuery({ queryKey: ['supply', 'opening'], queryFn: supply.opening })
  const warehouses = data?.warehouses ?? []
  const open = warehouses.filter((w) => !w.lockedOn)
  const [chosen, setChosen] = useState<number | null>(null)
  const warehouseId = chosen ?? (open.length === 1 ? open[0].id : null)
  // Which department this file covers, when the warehouse comes in parts. Chosen, not typed: it names the document.
  const [stage, setStage] = useState('')
  const units = useUnitOptions()
  const [last, setLast] = useState<OpeningImportDto | null>(null)
  const [busy, setBusy] = useState(false)

  const allLocked = warehouses.length > 0 && open.length === 0
  const step = allLocked ? 5 : !last ? (warehouseId ? 1 : 0) : last.status === 'Failed' ? 2 : 3
  const refresh = () => qc.invalidateQueries({ queryKey: ['supply'] })

  async function download() {
    const blob = await supply.openingTemplate()
    const url = URL.createObjectURL(blob)
    const a = document.createElement('a')
    a.href = url
    a.download = 'opening_balances.csv'
    a.click()
    URL.revokeObjectURL(url)
  }

  async function upload(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0]
    e.target.value = ''
    if (!file || !warehouseId) return
    setBusy(true)
    try {
      const r = await supply.uploadOpening({ fileName: file.name, warehouseId, stage: stage || null, content: await file.text() })
      setLast(r)
      toast[r.status === 'Failed' ? 'error' : 'success'](t(r.status === 'Failed' ? 'sup.open.hasErrors' : 'sup.open.valid'))
      await refresh()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  async function lock(w: { id: number; name: string }) {
    if (!await confirm({ message: t('sup.open.confirmLock', { name: w.name }), destructive: true })) return
    try {
      await supply.lockOpening(w.id)
      toast.success(t('sup.open.locked'))
      await refresh()
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  return (
    <div>
      <PageHead title={t('sup.open.title')} />
      <p className="muted" style={{ marginTop: '-.5rem' }}>{t('sup.open.subtitle')}</p>
      <section className="doc-card" style={{ marginBottom: '1rem' }}>
        <ol className="sup-steps">
          {STEPS.map((s, i) => <li key={s} className={i < step ? 'is-done' : i === step ? 'is-current' : ''}>{t(`sup.open.step.${s}`)}</li>)}
        </ol>
        {data && warehouses.length === 0 && <p className="muted">{t('sup.open.noWarehouse')}</p>}
        {warehouses.length > 0 && !allLocked && (
          <div style={{ display: 'grid', gap: '.8rem' }}>
            <p style={{ margin: 0 }}>{t('sup.open.help')}</p>
            <div className="row-actions">
              <button className="btn btn-primary" onClick={download}><Download size={15} aria-hidden /> {t('sup.open.download')}</button>
            </div>
            {canUpload && (
              <div className="sup-toolbar">
                <LabeledSelect label={t('sup.req.warehouse')} required value={warehouseId ?? ''} onChange={(e) => setChosen(Number(e.target.value) || null)} containerClassName="grow">
                  <option value="" />
                  {open.map((w) => <option key={w.id} value={w.id}>{w.name}</option>)}
                </LabeledSelect>
                <LabeledSelect label={t('sup.open.stage')} value={stage} onChange={(e) => setStage(e.target.value)} containerClassName="grow">
                  <option value="" />
                  {units.map((u) => <option key={`u${u.id}`} value={u.name}>{u.label}</option>)}
                </LabeledSelect>
                <label className={`btn btn-ghost${!warehouseId || busy ? ' is-disabled' : ''}`} aria-disabled={!warehouseId || busy}>
                  <Upload size={15} aria-hidden /> {t('sup.open.upload')}
                  <input type="file" accept=".csv,text/csv" hidden disabled={!warehouseId || busy} onChange={upload} />
                </label>
              </div>
            )}
            {last && last.errors.length > 0 && (
              <div className="table-scroll">
                <table className="reg-table">
                  <thead><tr><th>{t('sup.open.line')}</th><th>{t('sup.open.error')}</th></tr></thead>
                  <tbody>{last.errors.map((e, i) => <tr key={i}><td dir="ltr">{e.line || '—'}</td><td>{e.message}</td></tr>)}</tbody>
                </table>
              </div>
            )}
            {last?.documentId && (
              <p>{t('sup.open.docCreated')} <button className="btn btn-ghost btn-sm" onClick={() => navigate(`/app/supply-documents?open=${last.documentId}`)}>{t('sup.open.openDoc')}</button></p>
            )}
          </div>
        )}
        {warehouses.length > 0 && (
          <div className="table-scroll" style={{ marginTop: '.8rem' }}>
            <table className="reg-table">
              <thead><tr><th>{t('sup.req.warehouse')}</th><th>{t('sup.open.lock')}</th></tr></thead>
              <tbody>
                {warehouses.map((w) => (
                  <tr key={w.id}><td>{w.name}</td>
                    <td>{w.lockedOn ? <><Lock size={14} aria-hidden /> {t('sup.open.lockedOn', { date: day(w.lockedOn) })}</>
                      : canLock ? <button className="btn btn-seal btn-sm" onClick={() => void lock(w)}><Lock size={14} aria-hidden /> {t('sup.open.lock')}</button>
                      : <span className="muted">{t('sup.open.stillOpen')}</span>}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
      <section className="doc-card">
        <h3 className="detail-h3" style={{ marginTop: 0 }}>{t('sup.open.history')}</h3>
        <div className="table-scroll">
          <table className="reg-table">
            <thead><tr><th>{t('sup.doc.date')}</th><th>{t('sup.open.part')}</th><th>{t('sup.open.file')}</th><th className="num">{t('sup.open.rows')}</th><th>{t('sup.open.result')}</th><th>{t('sup.doc.number')}</th></tr></thead>
            <tbody>
              {data?.imports.length === 0 && <tr><td colSpan={6} className="reg-empty">{t('hr.common.empty')}</td></tr>}
              {data?.imports.map((i) => (
                <tr key={i.id} className="reg-row" onClick={() => setLast(i)}>
                  <td dir="ltr">{day(i.createdAt)}</td><td>{i.stage}</td><td dir="ltr">{i.fileName}</td><td className="num">{i.rowCount}</td>
                  <td>{i.status === 'Failed' ? <span className="status-pill s-overdue">{t('sup.open.failed', { count: i.errors.length })}</span>
                    : i.documentStatus ? <DocStatusPill status={i.documentStatus} /> : '—'}</td>
                  <td dir="ltr" className="mono">{i.documentNumber ?? '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  )
}
