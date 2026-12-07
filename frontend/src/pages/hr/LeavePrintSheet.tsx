import { useEffect, useSyncExternalStore } from 'react'
import { createPortal } from 'react-dom'
import { useTranslation } from 'react-i18next'
import type { LeavePrintDto } from '../../lib/hrTime'
import { getBranding, subscribeBranding } from '../../lib/branding'
import { day } from '../../lib/hrHooks'
import './leaveprint.css'

/**
 * The paper form of one leave request, with who approved it and when. Interim until the authority hands over
 * its own form. Rendered beside the app rather than inside it, so printing shows this sheet alone; it prints
 * itself on appearing and reports back when the print dialog closes.
 */
export default function LeavePrintSheet({ form, onDone }: { form: LeavePrintDto; onDone: () => void }) {
  const { t, i18n } = useTranslation()
  const branding = useSyncExternalStore(subscribeBranding, getBranding)
  const r = form.request
  const period = r.fromDate === r.toDate ? day(r.fromDate) : `${day(r.fromDate)} – ${day(r.toDate)}`

  useEffect(() => {
    window.addEventListener('afterprint', onDone)
    // A frame later, so the sheet is laid out before the dialog takes its picture.
    const frame = requestAnimationFrame(() => window.print())
    return () => { cancelAnimationFrame(frame); window.removeEventListener('afterprint', onDone) }
  }, [onDone])

  const facts: [string, React.ReactNode][] = [
    [t('hrt.common.employee'), r.employeeName ?? '—'],
    [t('hrt.print.employeeNumber'), <bdi key="n">{form.employeeNumber}</bdi>],
    [t('hrt.print.jobTitle'), form.jobTitle || '—'],
    [t('hrt.print.unit'), form.orgUnitName ?? '—'],
    [t('hrt.leave.type'), r.leaveTypeName],
    [t('hrt.leave.period'), <bdi key="p">{period}{r.fromTime ? ` ${r.fromTime}–${r.toTime}` : ''}</bdi>],
    [t('hrt.leave.quantity'), `${r.quantity} ${t(`hrt.unit.${r.unit}`)}`],
    [t('hrt.leave.substitute'), r.substituteName ?? '—'],
    [t('hrt.leave.reason'), r.reason || '—'],
  ]

  return createPortal(
    <article className="leave-print" dir={i18n.language === 'ar' ? 'rtl' : 'ltr'}>
      <header>
        {branding.logoBase64 && <img src={branding.logoBase64} alt="" />}
        <div><strong>{branding.nameAr || t('app.name')}</strong><h1>{t(`hrt.print.title.${r.kind}`)}</h1></div>
        <div className="leave-print__no"><bdi>{r.number ?? r.requestNumber ?? '—'}</bdi><span>{t(`hrt.leaveStatus.${r.status}`)}</span></div>
      </header>
      {r.status !== 'Approved' && <p className="leave-print__warn">{t('hrt.print.notApproved')}</p>}

      <table><tbody>{facts.map(([k, v]) => <tr key={k}><th scope="row">{k}</th><td>{v}</td></tr>)}</tbody></table>

      <h2>{t('hrProgress.title')}</h2>
      <table>
        <thead><tr><th>{t('hrt.print.stage')}</th><th>{t('hrt.print.approver')}</th><th>{t('hrt.print.decision')}</th><th>{t('hrt.common.at')}</th><th>{t('hrt.print.signature')}</th></tr></thead>
        <tbody>
          {form.trail.steps.map((s, i) => (
            <tr key={i}>
              <td>{s.stageName || '—'}</td><td>{s.actorName ?? '—'}</td>
              <td>{t(`hrProgress.steps.${s.action}`, { defaultValue: s.action })}{s.note && <div>{s.note}</div>}</td>
              <td><bdi>{day(s.at)}</bdi></td><td />
            </tr>
          ))}
          {form.trail.waitingStage && <tr><td>{form.trail.waitingStage}</td><td>{form.trail.waitingWith ?? '—'}</td><td>{t('hrProgress.waiting')}</td><td /><td /></tr>}
        </tbody>
      </table>

      <footer>{t('hrt.print.footer', { name: form.printedBy ?? '—', date: `\u2066${day(form.printedAt)}\u2069` })} · {t('hrt.print.interim')}</footer>
    </article>,
    document.body,
  )
}
