import { useRef, useState, type ChangeEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQueryClient } from '@tanstack/react-query'
import { Download, Upload } from 'lucide-react'
import { apiError } from '../../lib/hr'
import { ITEM_KINDS, supply, type ItemImportResult, type ItemKind } from '../../lib/supply'
import { LabeledSelect } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { Check } from '../hr/hrtShared'
import { KindPill } from './supplyShared'

/** The catalogue from the warehouses' own list: check the file, read what is wrong, then bring it in. */
export default function ItemImport({ onDone }: { onDone: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const { confirm } = useConfirmDialog()
  const picker = useRef<HTMLInputElement>(null)
  const [kind, setKind] = useState<ItemKind | ''>('')
  const [update, setUpdate] = useState(false)
  const [file, setFile] = useState<File | null>(null)
  const [result, setResult] = useState<ItemImportResult | null>(null)
  const [busy, setBusy] = useState(false)

  async function template() {
    try {
      const url = URL.createObjectURL(await supply.itemTemplate())
      const a = document.createElement('a')
      a.href = url
      a.download = `${t('sup.item.import.fileName')}.xlsx`
      a.click()
      URL.revokeObjectURL(url)
    } catch (err) { toast.error(apiError(err, t('hr.common.loadFailed'))) }
  }

  async function send(f: File, dryRun: boolean) {
    setBusy(true)
    try {
      const r = await supply.importItems(f, { kind: kind || undefined, update, dryRun })
      setResult(r)
      if (!dryRun) {
        toast.success(t('sup.item.import.done', { added: r.added, updated: r.updated }))
        await qc.invalidateQueries({ queryKey: ['supply'] })
      }
    } catch (err) {
      setResult(null)
      toast.error(apiError(err, t('hr.import.failed')))
    } finally { setBusy(false) }
  }

  function pick(e: ChangeEvent<HTMLInputElement>) {
    const f = e.target.files?.[0]
    e.target.value = ''
    if (!f) return
    setFile(f)
    void send(f, true)
  }

  async function write() {
    if (!file || !result) return
    const message = t('sup.item.import.confirm', { added: result.added, updated: result.updated })
      + (result.failed > 0 ? ` ${t('hr.import.confirmFailed', { failed: result.failed })}` : '')
    if (await confirm({ message })) await send(file, false)
  }

  const n = result ? result.added + result.updated : 0
  const ready = !!result?.dryRun && n > 0

  return (
    <section className="doc-card" style={{ marginBottom: '1rem' }}>
      <h3 className="detail-h3">{t('sup.item.import.title')}</h3>
      <p className="muted">{t('sup.item.import.hint')}</p>
      {/* Both choices belong to the check: after a change the check is out of date. */}
      <div className="form-grid">
        <LabeledSelect label={t('sup.item.import.fileKind')} value={kind} disabled={busy}
          onChange={(e) => { setKind(e.target.value as ItemKind | ''); setResult(null) }}>
          <option value="">{t('sup.item.import.noKind')}</option>
          {ITEM_KINDS.map((k) => <option key={k} value={k}>{t(`sup.kind.${k}`)}</option>)}
        </LabeledSelect>
        <div>
          <Check label={t('sup.item.import.update')} checked={update} onChange={(v) => { setUpdate(v); setResult(null) }} />
          <p className="muted" style={{ margin: 0 }}>{t('sup.item.import.updateHint')}</p>
        </div>
      </div>
      <div className="form-actions">
        <button type="button" className="btn btn-ghost" onClick={template}><Download size={15} aria-hidden /> {t('hr.import.template')}</button>
        <button type="button" className={ready ? 'btn btn-ghost' : 'btn btn-primary'} disabled={busy} onClick={() => picker.current?.click()}>
          <Upload size={15} aria-hidden /> {t(file ? 'hr.import.again' : 'hr.import.choose')}
        </button>
        {file && !result && !busy && (
          <button type="button" className="btn btn-primary" onClick={() => send(file, true)}>{t('hr.import.check')}</button>
        )}
        {ready && <button type="button" className="btn btn-primary" disabled={busy} onClick={write}>{t('hr.import.write', { n })}</button>}
        <button type="button" className="btn btn-ghost" disabled={busy} onClick={onDone}>{t('hr.import.close')}</button>
        <input ref={picker} type="file" accept=".xlsx" hidden onChange={pick} aria-label={t('hr.import.choose')} />
      </div>

      {busy && <p className="muted" role="status">{t('hr.import.working')}</p>}
      {result && !busy && <Outcome result={result} fileName={file?.name ?? ''} />}
    </section>
  )
}

function Outcome({ result: r, fileName }: { result: ItemImportResult; fileName: string }) {
  const { t } = useTranslation()
  const counts = [
    [t('hr.import.count.added'), r.added, 's-active'], [t('sup.item.import.updated'), r.updated, 's-active'],
    [t('hr.import.count.unchanged'), r.unchanged, 's-archived'], [t('hr.import.count.failed'), r.failed, r.failed > 0 ? 's-overdue' : 's-active'],
  ] as const
  const manySheets = new Set(r.issues.map((i) => i.sheet)).size > 1
  return (
    <>
      <p role="status">
        <strong>{t(r.dryRun ? 'hr.import.checked' : 'hr.import.written')}</strong> <bdi>{fileName}</bdi> · {t('hr.import.rows', { n: r.rows })}
      </p>
      <div className="row-actions" style={{ justifyContent: 'flex-start', flexWrap: 'wrap', marginBottom: '.75rem' }}>
        {counts.map(([label, n, tone]) => <span key={label} className={`status-pill ${tone}`}>{label}: {n}</span>)}
      </div>
      {r.newCategories.length > 0 && (
        <>
          <p style={{ marginBottom: '.25rem' }}>{t(r.dryRun ? 'sup.item.import.newCategories' : 'sup.item.import.addedCategories')}</p>
          <ul style={{ marginTop: 0 }}>
            {r.newCategories.map((c) => <li key={`${c.kind}-${c.name}`}><bdi>{c.name}</bdi> ({c.items}) <KindPill kind={c.kind} /></li>)}
          </ul>
        </>
      )}
      {r.notStored.length > 0 && <p className="muted">{t('sup.item.import.notStored', { list: r.notStored.join('، ') })}</p>}
      {r.issues.length > 0 && (
        <div className="table-scroll" style={{ maxHeight: '28rem', overflowY: 'auto' }}>
          <table className="reg-table">
            <thead>
              <tr>
                {manySheets && <th>{t('sup.item.import.sheet')}</th>}
                <th>{t('hr.import.row')}</th><th>{t('sup.item.code')}</th><th>{t('hr.import.kind')}</th><th>{t('hr.import.message')}</th>
              </tr>
            </thead>
            <tbody>
              {r.issues.map((i, n) => (
                <tr key={n}>
                  {manySheets && <td>{i.sheet}</td>}
                  <td>{i.row}</td>
                  <td className="mono"><bdi>{i.code || '—'}</bdi></td>
                  <td><span className={`status-pill ${i.isError ? 's-overdue' : 's-pending'}`}>{t(i.isError ? 'hr.import.error' : 'hr.import.warning')}</span></td>
                  <td style={{ whiteSpace: 'normal' }}>{i.message}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  )
}
