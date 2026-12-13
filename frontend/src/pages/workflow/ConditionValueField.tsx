import { useQuery } from '@tanstack/react-query'
import { useTranslation } from 'react-i18next'
import { LabeledInput, LabeledSelect } from '../../components/ui/labeled-input'
import { organization } from '../../lib/organization'
import { ACTION_EFFECTS, EMPLOYEE_CATEGORIES, hrApi, type LookupCategory } from '../../lib/hr'
import { APPROVAL_REQUEST_TYPES } from '../../lib/workflow'

interface Option { value: string; label: string }

const LOOKUP_OF: Record<string, LookupCategory> = { 'hr.gradeId': 'grade', 'hr.appointmentTypeId': 'appointment_type' }

/**
 * The value a stage condition compares against. Fields with a known set of values (unit, grade,
 * action type, …) are picked from a list holding exactly what the engine will compare — ids and
 * codes, shown by name (QA: "there is no list of fields to use"). Anything else is typed.
 */
export default function ConditionValueField({ field, value, onChange }: {
  field: string; value: string; onChange: (v: string) => void
}) {
  const { t } = useTranslation()
  const lookup = LOOKUP_OF[field]
  // Each list loads only for its own field. A list the caller may not read (403) falls back to typing.
  const units = useQuery({ queryKey: ['hr', 'orgUnits'], queryFn: () => organization.orgUnits(), enabled: field === 'hr.orgUnitId', staleTime: 300_000 })
  const sites = useQuery({ queryKey: ['hr', 'sites'], queryFn: () => hrApi.sites(), enabled: field === 'hr.siteId', staleTime: 300_000 })
  const types = useQuery({ queryKey: ['hr', 'actionTypes', 'all'], queryFn: () => hrApi.actionTypes(false), enabled: field === 'hr.actionType', staleTime: 300_000 })
  const lookups = useQuery({ queryKey: ['hr', 'lookups', lookup], queryFn: () => hrApi.lookups(lookup, true), enabled: !!lookup, staleTime: 300_000 })

  const options: Option[] | null = (() => {
    switch (field) {
      case 'action': return ['Approve', 'Forward'].map((v) => ({ value: v, label: t(`wfd.cond.actions.${v}`) }))
      case 'requestType': return APPROVAL_REQUEST_TYPES.map((v) => ({ value: v, label: t(`wfd.cond.requestTypes.${v}`) }))
      case 'hr.effect': return ACTION_EFFECTS.map((v) => ({ value: v, label: t(`hr.effect.${v}`) }))
      case 'hr.category': return EMPLOYEE_CATEGORIES.map((v) => ({ value: v, label: t(`hr.category.${v}`) }))
      case 'hr.orgUnitId': return units.data?.map((u) => ({ value: String(u.id), label: u.name })) ?? null
      case 'hr.siteId': return sites.data?.map((s) => ({ value: String(s.id), label: s.name })) ?? null
      case 'hr.actionType': return types.data?.map((x) => ({ value: x.code, label: x.name })) ?? null
      default: return lookup ? lookups.data?.map((l) => ({ value: String(l.id), label: l.name })) ?? null : null
    }
  })()

  if (!options) return <LabeledInput label={t('wfd.cond.value')} required value={value} onChange={(e) => onChange(e.target.value)} />
  // A value saved before the list existed (or since removed) stays visible instead of silently blank.
  const orphan = value !== '' && !options.some((o) => o.value.toLowerCase() === value.toLowerCase())
  return (
    <LabeledSelect label={t('wfd.cond.value')} required value={orphan ? value : options.find((o) => o.value.toLowerCase() === value.toLowerCase())?.value ?? ''}
      onChange={(e) => onChange(e.target.value)}>
      <option value="">{t('wfd.cond.pick')}</option>
      {options.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
      {orphan && <option value={value}>{value}</option>}
    </LabeledSelect>
  )
}
