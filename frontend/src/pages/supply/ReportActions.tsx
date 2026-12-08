import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { FileSpreadsheet, Printer } from 'lucide-react'
import { todayHebron } from '../../lib/hrtUtils'
import { openFile } from '../../lib/openFile'
import { blobError, printPdf } from '../../lib/printPdf'
import { supply, type ReportName } from '../../lib/supply'
import { useToast } from '../../components/toast'

/** Prints a report as an official page, or opens it in Excel: both made by the server from what is asked for here. */
export default function ReportActions({ report, params, disabled }: {
  report: ReportName; params: Record<string, string | number | undefined>; disabled?: boolean
}) {
  const { t } = useTranslation()
  const toast = useToast()
  const [busy, setBusy] = useState(false)

  async function make(format: 'pdf' | 'xlsx') {
    setBusy(true)
    try {
      const file = await supply.reportFile(report, format, params)
      if (format === 'pdf') printPdf(file)
      else openFile(file, `${report}-${params.to ?? todayHebron()}.xlsx`)
    } catch (err) { toast.error(await blobError(err, t('hrt.print.failed'))) }
    finally { setBusy(false) }
  }

  return (
    <div className="row-actions">
      <button type="button" className="btn btn-ghost" disabled={disabled || busy} onClick={() => void make('pdf')}><Printer size={15} aria-hidden /> {t('sup.common.print')}</button>
      <button type="button" className="btn btn-ghost" disabled={disabled || busy} onClick={() => void make('xlsx')}><FileSpreadsheet size={15} aria-hidden /> {t('sup.common.excel')}</button>
    </div>
  )
}
