import { useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import { useEmployeeOptions } from '../../lib/hrtUtils'
import { LabeledSelect } from '../../components/ui/labeled-input'

/* Small pieces shared by the leave, shifts, attendance and payroll screens. */

export function EmployeeSelect({ label, value, onChange, required, allowEmpty = true, exclude, options }: {
  label: string; value: number | null; onChange: (v: number | null) => void; required?: boolean; allowEmpty?: boolean; exclude?: number | null
  /** The employees to choose from; left out, those in the caller's HR scope. */
  options?: { id: number; employeeNumber: string; fullName: string; /** Said after the name, and found by the search. */ about?: string }[]
}) {
  const { t } = useTranslation()
  const inScope = useEmployeeOptions(!options)
  const employees = options ?? inScope
  return (
    <LabeledSelect label={label} required={required} value={value ?? ''} onChange={(e) => onChange(e.target.value ? Number(e.target.value) : null)}>
      {allowEmpty && <option value="">{t('hrt.common.pickEmployee')}</option>}
      {employees.filter((x) => x.id !== exclude).map((x) => <option key={x.id} value={x.id}>{`${x.employeeNumber} · ${x.fullName}${'about' in x && x.about ? ` — ${x.about}` : ''}`}</option>)}
    </LabeledSelect>
  )
}

/** Month + year as two selects. The native `<input type="month">` follows the browser's locale, not the
 * app's language, so it showed "December 2026" with its icon on the wrong side in the Arabic UI. */
export function MonthPicker({ year, month, onChange }: { year: number; month: number; onChange: (y: number, m: number) => void }) {
  const { t, i18n } = useTranslation()
  const locale = i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en-GB'
  const months = useMemo(() => {
    const fmt = new Intl.DateTimeFormat(locale, { month: 'long' })
    return Array.from({ length: 12 }, (_, i) => fmt.format(new Date(2024, i, 1)))
  }, [locale])
  const now = new Date().getFullYear()
  const years = [...new Set([...Array.from({ length: 7 }, (_, i) => now - 5 + i), year])].sort((a, b) => b - a)
  return (
    <div className="grid grid-cols-2 gap-2">
      <LabeledSelect label={t('hrt.common.month')} required searchable={false} value={month}
        onChange={(e) => onChange(year, Number(e.target.value))}>
        {months.map((name, i) => <option key={i} value={i + 1}>{name}</option>)}
      </LabeledSelect>
      <LabeledSelect label={t('hrt.common.year')} required searchable={false} value={year}
        onChange={(e) => onChange(Number(e.target.value), month)}>
        {years.map((y) => <option key={y} value={y}>{y}</option>)}
      </LabeledSelect>
    </div>
  )
}

interface AppliesTo { appliesToMilitary: boolean; appliesToCivil: boolean; appliesToContract: boolean; appliesToDailyWage: boolean }

export function CategoryChecks({ value, onChange }: {
  value: AppliesTo
  onChange: (v: Partial<AppliesTo>) => void
}) {
  const { t } = useTranslation()
  const items = [
    ['appliesToMilitary', 'Military'], ['appliesToCivil', 'Civil'], ['appliesToContract', 'Contract'], ['appliesToDailyWage', 'DailyWage'],
  ] as const
  return (
    <fieldset className="field--wide" style={{ display: 'flex', gap: '1rem', alignItems: 'center', border: 0, padding: 0 }}>
      <legend className="muted" style={{ fontSize: '.8rem' }}>{t('hrt.common.categories')}</legend>
      {items.map(([key, cat]) => (
        <label key={key} style={{ display: 'flex', gap: '.35rem', alignItems: 'center' }}>
          <input type="checkbox" checked={value[key]} onChange={(e) => onChange({ [key]: e.target.checked })} />
          {t(`hr.category.${cat}`)}
        </label>
      ))}
    </fieldset>
  )
}

export function Check({ label, checked, onChange }: { label: string; checked: boolean; onChange: (v: boolean) => void }) {
  return (
    <label style={{ display: 'flex', gap: '.4rem', alignItems: 'center' }}>
      <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} />
      {label}
    </label>
  )
}
