import { useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Upload } from 'lucide-react'
import { AxiosError } from 'axios'
import { organization, type OrgImportNode, type OrgImportResult } from '../lib/organization'
import { useToast } from './toast'

const MAX_FILE_BYTES = 2_000_000

/**
 * Builds the structure from the approved structure file. The file stays outside the repository (it is
 * confidential); only its content is sent, once, to the server. Two steps: a dry run shows what would
 * be added, then the administrator confirms. Running it again adds only what is new.
 */
export default function OrgStructureImport({ onImported }: { onImported: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const input = useRef<HTMLInputElement>(null)
  const [root, setRoot] = useState<OrgImportNode | null>(null)
  const [fileName, setFileName] = useState('')
  const [preview, setPreview] = useState<OrgImportResult | null>(null)
  const [busy, setBusy] = useState(false)

  const errorOf = (e: unknown) => (e as AxiosError<{ error?: string }>).response?.data?.error ?? t('orgImport.failed')

  async function pick(file: File | undefined) {
    if (!file) return
    setPreview(null); setRoot(null); setFileName(file.name)
    if (file.size > MAX_FILE_BYTES) { toast.error(t('orgImport.tooLarge')); return }
    let parsed: { root?: OrgImportNode }
    try { parsed = JSON.parse(await file.text()) } catch { toast.error(t('orgImport.notJson')); return }
    if (!parsed?.root?.name) { toast.error(t('orgImport.noRoot')); return }
    setBusy(true)
    try {
      setPreview(await organization.importStructure(parsed.root, true))
      setRoot(parsed.root)
    } catch (e) { toast.error(errorOf(e)) } finally {
      setBusy(false)
      if (input.current) input.current.value = ''
    }
  }

  async function apply() {
    if (!root) return
    setBusy(true)
    try {
      const done = await organization.importStructure(root, false)
      toast.success(t('orgImport.done', { units: done.unitsCreated, seats: done.seatsCreated }))
      setRoot(null); setPreview(null); setFileName('')
      onImported()
    } catch (e) { toast.error(errorOf(e)) } finally { setBusy(false) }
  }

  return (
    <section className="doc-card" style={{ marginTop: '1rem' }}>
      <h4 className="detail-h3" style={{ margin: 0 }}>{t('orgImport.title')}</h4>
      <p className="muted">{t('orgImport.hint')}</p>
      <input ref={input} type="file" accept="application/json,.json" hidden onChange={(e) => pick(e.target.files?.[0])} />
      <div className="row-actions" style={{ flexWrap: 'wrap' }}>
        <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => input.current?.click()}>
          <Upload size={14} aria-hidden /> {t('orgImport.choose')}
        </button>
        {fileName && <span className="muted" dir="ltr">{fileName}</span>}
      </div>
      {preview && (
        <div style={{ marginTop: '.75rem' }} role="status">
          <p style={{ margin: 0 }}>
            {t('orgImport.preview', { created: preview.unitsCreated, existing: preview.unitsExisting, seats: preview.seatsCreated })}
          </p>
          {preview.warnings.length > 0 && (
            <ul className="muted" style={{ margin: '.4rem 0 0', paddingInlineStart: '1.2rem' }}>
              {preview.warnings.slice(0, 20).map((w) => <li key={w}>{w}</li>)}
            </ul>
          )}
          <div className="row-actions" style={{ marginTop: '.6rem' }}>
            <button type="button" className="btn btn-primary" disabled={busy || preview.unitsCreated + preview.seatsCreated === 0} onClick={apply}>
              {t('orgImport.apply')}
            </button>
            <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => { setPreview(null); setRoot(null); setFileName('') }}>
              {t('orgImport.cancel')}
            </button>
          </div>
        </div>
      )}
    </section>
  )
}
