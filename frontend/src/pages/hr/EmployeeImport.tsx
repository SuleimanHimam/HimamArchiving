import { useRef, useState, type ChangeEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Download, KeyRound, Upload } from 'lucide-react'
import { auth } from '../../lib/auth'
import { apiError, hrApi, type EmployeeImportResult } from '../../lib/hr'
import { hrTime } from '../../lib/hrTime'
import { LabeledSelect } from '../../components/ui/labeled-input'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'

/** Staff already in service, from the template the Authority fills in: check the file, read what is wrong, then bring it in. */
export default function EmployeeImport({ onDone }: { onDone: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const { confirm } = useConfirmDialog()
  const picker = useRef<HTMLInputElement>(null)
  const canBalances = auth.hasPermission('HrLeave.Edit')
  const types = useQuery({ queryKey: ['hr', 'leaveTypes', 'active'], queryFn: () => hrTime.leaveTypes(true), enabled: canBalances })
    .data?.filter((x) => x.deductsBalance && x.unit === 'Days') ?? []

  const [annual, setAnnual] = useState('')
  const [casual, setCasual] = useState('')
  const canAccounts = auth.hasPermission('Users.Create')
  const [accounts, setAccounts] = useState(canAccounts)
  // The one-time passwords, kept in this page only until it is left: the server holds hashes and cannot show them again.
  const [slips, setSlips] = useState<string | null>(null)
  const [file, setFile] = useState<File | null>(null)
  const [result, setResult] = useState<EmployeeImportResult | null>(null)
  const [busy, setBusy] = useState(false)

  async function template() {
    try {
      const url = URL.createObjectURL(await hrApi.employeeTemplate())
      const a = document.createElement('a')
      a.href = url
      a.download = `${t('hr.import.fileName')}.xlsx`
      a.click()
      URL.revokeObjectURL(url)
    } catch (err) { toast.error(apiError(err, t('hr.common.loadFailed'))) }
  }

  async function send(f: File, dryRun: boolean) {
    setBusy(true)
    try {
      const r = await hrApi.importEmployees(f, { annualLeaveTypeId: annual, casualLeaveTypeId: casual, dryRun, createAccounts: accounts && canAccounts })
      setResult(r)
      if (r.credentialsPdf) setSlips(r.credentialsPdf)
      if (!dryRun) {
        toast.success(t('hr.import.done', { added: r.added, completed: r.completed }))
        await qc.invalidateQueries({ queryKey: ['hr'] })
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

  function downloadSlips() {
    if (!slips) return
    const bytes = Uint8Array.from(atob(slips), (c) => c.charCodeAt(0))
    const url = URL.createObjectURL(new Blob([bytes], { type: 'application/pdf' }))
    const a = document.createElement('a')
    a.href = url
    a.download = `${t('hr.import.slipsFile')}.pdf`
    a.click()
    URL.revokeObjectURL(url)
  }

  async function write() {
    if (!file || !result) return
    const message = t('hr.import.confirm', { added: result.added, completed: result.completed })
      + (result.accounts > 0 ? ` ${t('hr.import.confirmAccounts', { n: result.accounts })}` : '')
      + (result.failed > 0 ? ` ${t('hr.import.confirmFailed', { failed: result.failed })}` : '')
    if (await confirm({ message })) await send(file, false)
  }

  // The balances belong to the check: another type means the check is out of date.
  const chooseType = (set: (v: string) => void) => (e: ChangeEvent<HTMLSelectElement>) => { set(e.target.value); setResult(null) }
  const ready = result?.dryRun && result.added + result.completed > 0

  return (
    <section className="doc-card">
      <h3 className="detail-h3">{t('hr.import.title')}</h3>
      <p className="muted">{t('hr.import.hint')}</p>
      {canBalances && (
        <div className="form-grid">
          <LabeledSelect label={t('hr.import.annual')} hint={t('hr.import.typeHint')} value={annual} onChange={chooseType(setAnnual)}>
            <option value="">{t('hr.import.noBalance')}</option>
            {types.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
          </LabeledSelect>
          <LabeledSelect label={t('hr.import.casual')} hint={t('hr.import.typeHint')} value={casual} onChange={chooseType(setCasual)}>
            <option value="">{t('hr.import.noBalance')}</option>
            {types.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
          </LabeledSelect>
        </div>
      )}
      {canAccounts && (
        <label style={{ display: 'flex', gap: '.5rem', alignItems: 'flex-start', marginBlock: '.5rem' }}>
          <input type="checkbox" checked={accounts} onChange={(e) => { setAccounts(e.target.checked); setResult(null) }} />
          <span>{t('hr.import.accounts')}<br /><span className="muted">{t('hr.import.accountsHint')}</span></span>
        </label>
      )}
      <div className="form-actions">
        <button type="button" className="btn btn-ghost" onClick={template}><Download size={15} aria-hidden /> {t('hr.import.template')}</button>
        <button type="button" className={ready ? 'btn btn-ghost' : 'btn btn-primary'} disabled={busy} onClick={() => picker.current?.click()}>
          <Upload size={15} aria-hidden /> {t(file ? 'hr.import.again' : 'hr.import.choose')}
        </button>
        {file && !result && !busy && (
          <button type="button" className="btn btn-primary" onClick={() => send(file, true)}>{t('hr.import.check')}</button>
        )}
        {ready && (
          <button type="button" className="btn btn-primary" disabled={busy} onClick={write}>
            {t('hr.import.write', { n: result.added + result.completed })}
          </button>
        )}
        <button type="button" className="btn btn-ghost" onClick={onDone}>{t('hr.import.close')}</button>
        <input ref={picker} type="file" accept=".xlsx" hidden onChange={pick} aria-label={t('hr.import.choose')} />
      </div>

      {slips && (
        <div role="alert" className="doc-card" style={{ borderInlineStart: '4px solid var(--seal)', marginBlock: '.75rem' }}>
          <strong>{t('hr.import.slipsTitle')}</strong>
          <p className="muted" style={{ margin: '.35rem 0 .6rem' }}>{t('hr.import.slipsHint')}</p>
          <button type="button" className="btn btn-primary" onClick={downloadSlips}><KeyRound size={15} aria-hidden /> {t('hr.import.slipsDownload')}</button>
        </div>
      )}
      {busy && <p className="muted" role="status">{t('hr.import.working')}</p>}
      {result && !busy && <Outcome result={result} fileName={file?.name ?? ''} />}
    </section>
  )
}

function Outcome({ result: r, fileName }: { result: EmployeeImportResult; fileName: string }) {
  const { t } = useTranslation()
  const counts = [['added', r.added], ['completed', r.completed], ['unchanged', r.unchanged], ['failed', r.failed], ['accounts', r.accounts]] as const
  return (
    <>
      <p role="status">
        <strong>{t(r.dryRun ? 'hr.import.checked' : 'hr.import.written')}</strong> <bdi>{fileName}</bdi> · {t('hr.import.rows', { n: r.rows })}
      </p>
      <div className="row-actions" style={{ justifyContent: 'flex-start', flexWrap: 'wrap', marginBottom: '.75rem' }}>
        {counts.map(([k, n]) => (
          <span key={k} className={`status-pill ${k === 'failed' && n > 0 ? 's-overdue' : k === 'unchanged' ? 's-archived' : 's-active'}`}>
            {t(`hr.import.count.${k}`)}: {n}
          </span>
        ))}
      </div>
      {r.notStored.length > 0 && <p className="muted">{t('hr.import.notStored', { list: r.notStored.join('، ') })}</p>}
      {r.issues.length > 0 && (
        <div className="table-scroll">
          <table className="reg-table">
            <thead><tr><th>{t('hr.import.row')}</th><th>{t('hr.employees.number')}</th><th>{t('hr.import.kind')}</th><th>{t('hr.import.message')}</th></tr></thead>
            <tbody>
              {r.issues.map((i, n) => (
                <tr key={n}>
                  <td>{i.row}</td>
                  <td><bdi>{i.employeeNumber || '—'}</bdi></td>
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
