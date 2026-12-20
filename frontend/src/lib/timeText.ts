/** What is typed into a time field, as `HH:MM` in the making: Arabic digits read, the colon put in after two digits. */
export function timeText(typed: string): string {
  const latin = typed.replace(/[٠-٩]/g, (c) => String(c.charCodeAt(0) - 0x0660))
  const [hours, minutes] = latin.split(/[:.]/)
  if (minutes !== undefined) return `${hours.replace(/\D/g, '').slice(0, 2)}:${minutes.replace(/\D/g, '').slice(0, 2)}`
  const digits = latin.replace(/\D/g, '').slice(0, 4)
  return digits.length > 2 ? `${digits.slice(0, 2)}:${digits.slice(2)}` : digits
}

/** Completed when the field is left: 8 → 08:00, 9:5 → 09:05, 930 (shown as 93:0) → 09:30. */
export function fullTime(text: string): string {
  if (!text) return ''
  const digits = text.replace(/\D/g, '')
  const [h, m = ''] = text.includes(':') && !(digits.length === 3 && Number(digits.slice(0, 2)) > 23)
    ? text.split(':') : digits.length === 3 ? [digits.slice(0, 1), digits.slice(1)] : [digits]
  return `${h.padStart(2, '0')}:${m.padStart(2, '0')}`
}
