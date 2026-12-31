import { useState, type FormEvent } from 'react'
import { Navigate, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { KeyRound, LogOut } from 'lucide-react'
import { auth } from '../lib/auth'
import { login } from '../lib/api'
import { account } from '../lib/account'
import { endSession } from '../lib/session'
import { isStrongPassword } from '../lib/passwordStrength'
import { LabeledPassword } from '../components/ui/labeled-input'
import PasswordStrengthMeter from '../components/PasswordStrengthMeter'
import BrandMark from '../components/BrandMark'
import '../styles/forms.css'
import './login.css'

/**
 * The only screen open to someone signed in with a password an administrator chose (new account or
 * reset). The server refuses every other call until the password is replaced, so this sits outside the
 * app shell, which would otherwise start fetching on its own.
 *
 * Changing the password ends every session, this one included, so the page signs straight back in with
 * the new password rather than sending the person to the login screen to type it again.
 */
export default function ForcePasswordChangePage() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const user = auth.getUser()
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [confirmPw, setConfirmPw] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  if (!auth.isAuthenticated() || !user) return <Navigate to="/login" replace />
  if (!user.mustChangePassword) return <Navigate to="/app" replace />

  const match = next.length > 0 && next === confirmPw

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError('')
    if (!current) { setError(t('account.pw.currentRequired')); return }
    if (!isStrongPassword(next)) { setError(t('account.pw.weak')); return }
    if (!match) { setError(t('account.pw.mismatch')); return }
    setBusy(true)
    try {
      await account.changePassword(current, next)
    } catch (err) {
      const ax = err as { response?: { data?: { error?: string } } }
      setError(ax.response?.data?.error ?? t('account.pw.failed'))
      setBusy(false)
      return
    }
    try {
      await login(user!.accountNumber || user!.email, next)
      navigate('/app', { replace: true })
    } catch {
      // The password did change; only the automatic sign-in failed.
      auth.clear()
      navigate('/login', { replace: true })
    }
  }

  function signOut() {
    endSession('manual')
    navigate('/login', { replace: true })
  }

  return (
    <div className="login">
      <div className="login__bg" aria-hidden />
      <div className="login__card">
        <div className="login__head">
          <BrandMark size={46} />
          <h2 className="login__title">{t('auth.forceChange.title')}</h2>
          <p className="login__sub">{t('auth.forceChange.hint')}</p>
        </div>

        <form onSubmit={submit} noValidate className="login__form">
          <LabeledPassword label={t('auth.forceChange.current')} value={current}
            onChange={(e) => setCurrent(e.target.value)} autoComplete="current-password" />
          <LabeledPassword label={t('account.pw.new')} value={next}
            onChange={(e) => setNext(e.target.value)} autoComplete="new-password">
            <PasswordStrengthMeter password={next} />
          </LabeledPassword>
          <LabeledPassword label={t('account.pw.confirm')} value={confirmPw}
            onChange={(e) => setConfirmPw(e.target.value)} autoComplete="new-password">
            {confirmPw.length > 0 && (
              <span className={`pw-match-bar__label ${match ? 'pw-match--ok' : 'pw-match--err'}`}>
                {match ? t('account.pw.matches') : t('account.pw.mismatch')}
              </span>
            )}
          </LabeledPassword>

          {error && <p className="login__error" role="alert">{error}</p>}

          <div className="form-actions">
            <button type="submit" className="btn btn-primary" disabled={busy}>
              <KeyRound size={14} className="ms-1" />
              {t('auth.forceChange.submit')}
            </button>
            <button type="button" className="btn btn-ghost login__ghost" onClick={signOut} disabled={busy}>
              <LogOut size={14} className="ms-1" />
              {t('auth.forceChange.signOut')}
            </button>
          </div>
        </form>
      </div>
    </div>
  )
}
