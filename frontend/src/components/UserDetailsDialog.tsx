import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { auth } from '../lib/auth'
import { apiError } from '../lib/hr'
import { usersApi, type AdminUser } from '../lib/users'
import { useToast } from './toast'
import { Dialog, DialogContent, DialogTitle } from './ui/dialog'
import { LabeledInput } from './ui/labeled-input'

/** An account's name, account number, e-mail and job title. Accounts made before the name was split carry it whole: its first and
 *  last words are offered, and whoever saves sees them. */
export default function UserDetailsDialog({ user, onClose, onSaved }: { user: AdminUser; onClose: () => void; onSaved: () => void }) {
  const { t } = useTranslation()
  const toast = useToast()
  const [busy, setBusy] = useState(false)
  const [f, setF] = useState(() => {
    const words = user.fullName.trim().split(/\s+/)
    const split = !!(user.firstName || user.familyName)
    return {
      firstName: split ? user.firstName ?? '' : words[0], secondName: split ? user.secondName ?? '' : words.length > 2 ? words.slice(1, -1).join(' ') : '',
      thirdName: user.thirdName ?? '', familyName: split ? user.familyName ?? '' : words.length > 1 ? words[words.length - 1] : '',
      accountNumber: user.accountNumber ?? '', email: user.email, jobTitle: user.jobTitle,
    }
  })
  const field = (key: keyof typeof f) => ({ value: f[key], autoComplete: 'off', onChange: (e: { target: { value: string } }) => setF({ ...f, [key]: e.target.value }) })
  const mayChangeEmail = auth.isSystemAdmin()

  async function save(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      await usersApi.update(user.id, {
        firstName: f.firstName.trim() || null, secondName: f.secondName.trim() || null, thirdName: f.thirdName.trim() || null,
        familyName: f.familyName.trim() || null, email: f.email.trim(), jobTitle: f.jobTitle.trim() || null,
        // Untouched → null, so an account that still signs in by e-mail is not forced to get a number here.
        accountNumber: f.accountNumber.trim() === (user.accountNumber ?? '') ? null : f.accountNumber.trim(),
      })
      toast.success(t('users.details.saved'))
      onSaved()
    } catch (err) { toast.error(apiError(err, t('users.details.failed'))) } finally { setBusy(false) }
  }

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent aria-describedby={undefined}>
        <DialogTitle className="ps-10">{t('users.details.title')}</DialogTitle>
        <form className="form-grid" onSubmit={save}>
          <LabeledInput label={t('users.details.firstName')} required maxLength={60} {...field('firstName')} />
          <LabeledInput label={t('users.details.secondName')} maxLength={60} {...field('secondName')} />
          <LabeledInput label={t('users.details.thirdName')} maxLength={60} {...field('thirdName')} />
          <LabeledInput label={t('users.details.familyName')} required maxLength={60} {...field('familyName')} />
          <LabeledInput label={t('users.details.jobTitle')} maxLength={150} {...field('jobTitle')} />
          <LabeledInput label={t('users.details.accountNumber')} dir="ltr" maxLength={30} readOnly={!mayChangeEmail}
            hint={t(mayChangeEmail ? 'users.details.accountNumberHint' : 'users.details.emailLocked')} {...field('accountNumber')} />
          <LabeledInput label={t('users.details.emailOptional')} type="email" dir="ltr" maxLength={200} readOnly={!mayChangeEmail}
            hint={mayChangeEmail ? undefined : t('users.details.emailLocked')} {...field('email')} />
          <div className="form-actions">
            <button className="btn btn-primary" disabled={busy}>{t('hr.common.save')}</button>
            <button type="button" className="btn btn-ghost" onClick={onClose}>{t('hr.common.cancel')}</button>
          </div>
        </form>
      </DialogContent>
    </Dialog>
  )
}
