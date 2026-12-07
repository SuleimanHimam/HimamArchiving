import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { RotateCw, Send } from 'lucide-react'
import { auth } from '../lib/auth'
import { apiError } from '../lib/hr'
import { emailApi, EMAIL_STATES, type EmailStatus, type EmailTopic, type UserEmail } from '../lib/email'
import { LabeledInput, LabeledSelect } from './ui/labeled-input'
import EmailLogTable from './EmailLogTable'
import { useToast } from './toast'
import '../pages/documents/documents.css'
import '../pages/settings/settings.css'

const PAGE_SIZE = 25

/** البريد الإلكتروني: which notifications are e-mailed, each person's address, and what happened to each message. */
export default function EmailSettings() {
  const { t } = useTranslation()
  const status = useQuery({ queryKey: ['email', 'status'], queryFn: emailApi.status })
  const canEdit = auth.hasPermission('Settings.Edit')

  if (status.isLoading) return <p className="muted">{t('hr.common.loading')}</p>
  if (!status.data) return <p className="muted">{t('hr.common.loadFailed')}</p>
  return (
    <div style={{ display: 'grid', gap: '1rem' }}>
      <ServerCard status={status.data} canEdit={canEdit} />
      <Addresses canEdit={canEdit} />
      <Log canEdit={canEdit} />
    </div>
  )
}

function ServerCard({ status, canEdit }: { status: EmailStatus; canEdit: boolean }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const [busy, setBusy] = useState(false)

  async function run(action: () => Promise<string>) {
    setBusy(true)
    try { toast.success(await action()) }
    catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  const toggle = (key: EmailTopic, on: boolean) => run(async () => {
    const enabled = status.topics.filter((x) => (x.key === key ? on : x.enabled)).map((x) => x.key)
    qc.setQueryData(['email', 'status'], await emailApi.saveTopics(enabled))
    return t('hr.common.saved')
  })

  return (
    <section className="doc-card">
      <h3 className="detail-h3">{t('email.title')}</h3>
      <p>
        <span className={`status-pill ${status.mode === 'Smtp' && status.ready ? 's-closed' : status.mode === 'Off' ? 's-archived' : 's-onhold'}`}>
          {t(`email.mode.${status.mode}`)}
        </span>{' '}
        <span className="muted">{t(status.mode === 'Smtp' && !status.ready ? 'email.notReady' : `email.modeHint.${status.mode}`)}</span>
      </p>
      {status.mode === 'Smtp' && status.host && (
        <p className="muted">{t('email.server')}: <bdi dir="ltr">{status.host}:{status.port}</bdi> · {t('email.from')}: <bdi dir="ltr">{status.from ?? '—'}</bdi></p>
      )}
      {!status.hasLinks && status.mode !== 'Off' && <p className="muted">{t('email.noLinks')}</p>}
      {canEdit && status.mode === 'Smtp' && (
        <button type="button" className="btn btn-ghost btn-sm" disabled={busy || !status.ready}
          onClick={() => run(async () => t('email.testSent', { to: (await emailApi.test()).to }))}>
          <Send size={14} aria-hidden /> {t('email.test')}
        </button>
      )}

      <h4 className="detail-h3">{t('email.topics')}</h4>
      <p className="muted">{t('email.topicsHint')}</p>
      <ul className="nav-toggle-list">
        {status.topics.map((x) => (
          <li key={x.key}>
            <label className="nav-toggle">
              <input type="checkbox" checked={x.enabled} disabled={busy || !canEdit} onChange={(e) => void toggle(x.key, e.target.checked)} />
              <span>{t(`email.topic.${x.key}`)}</span>
            </label>
          </li>
        ))}
      </ul>
    </section>
  )
}

function Addresses({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation()
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const { data, isLoading, isError } = useQuery({
    queryKey: ['email', 'users', search, page],
    queryFn: () => emailApi.users({ search: search || undefined, page, pageSize: PAGE_SIZE }),
    placeholderData: keepPreviousData,
  })
  return (
    <section className="doc-card">
      <h3 className="detail-h3">{t('email.addresses')}</h3>
      <p className="muted">{t('email.addressesHint')}</p>
      <LabeledInput label={t('hr.common.search')} value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
      <div className="table-scroll">
        <table className="reg-table">
          <thead><tr><th>{t('email.person')}</th><th>{t('email.login')}</th><th>{t('email.official')}</th><th>{t('email.muted')}</th><th aria-label={t('hr.common.actions')} /></tr></thead>
          <tbody>
            {isLoading && <tr><td colSpan={5} className="reg-empty">{t('hr.common.loading')}</td></tr>}
            {isError && <tr><td colSpan={5} className="reg-empty">{t('hr.common.loadFailed')}</td></tr>}
            {data?.items.length === 0 && <tr><td colSpan={5} className="reg-empty">{t('hr.common.empty')}</td></tr>}
            {/* Keyed on the stored values, so a row saved elsewhere starts again from what the server holds. */}
            {data?.items.map((u) => <AddressRow key={`${u.userId}|${u.notificationEmail ?? ''}|${u.muted}`} user={u} canEdit={canEdit} />)}
          </tbody>
        </table>
      </div>
      <Pages page={page} total={data?.totalPages ?? 1} onPage={setPage} />
    </section>
  )
}

function AddressRow({ user, canEdit }: { user: UserEmail; canEdit: boolean }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const [email, setEmail] = useState(user.notificationEmail ?? '')
  const [muted, setMuted] = useState(user.muted)
  const [busy, setBusy] = useState(false)
  const dirty = email.trim() !== (user.notificationEmail ?? '') || muted !== user.muted
  const form = `email-${user.userId}`

  async function save(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    try {
      await emailApi.saveUser(user.userId, { email: email.trim() || null, muted })
      toast.success(t('hr.common.saved'))
      await qc.invalidateQueries({ queryKey: ['email'] })
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
    finally { setBusy(false) }
  }

  return (
    <tr className="reg-row">
      <td>{user.fullName}</td>
      <td><bdi dir="ltr" className="muted">{user.loginEmail}</bdi></td>
      <td>
        <form id={form} onSubmit={save}>
          <input type="email" dir="ltr" maxLength={254} value={email} disabled={!canEdit || busy}
            className="w-full rounded-lg border border-input bg-background px-3 py-1.5 text-sm text-foreground" style={{ minInlineSize: '14rem' }}
            aria-label={`${t('email.official')}: ${user.fullName}`} onChange={(e) => setEmail(e.target.value)} />
        </form>
      </td>
      <td>
        <input type="checkbox" checked={muted} disabled={!canEdit || busy} aria-label={`${t('email.muted')}: ${user.fullName}`} onChange={(e) => setMuted(e.target.checked)} />
      </td>
      <td>
        {canEdit && dirty && <button form={form} className="btn btn-primary btn-sm" disabled={busy}>{t('hr.common.save')}</button>}
      </td>
    </tr>
  )
}

function Log({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const [state, setState] = useState('')
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const { data, isLoading, isError, refetch } = useQuery({
    queryKey: ['email', 'log', state, search, page],
    queryFn: () => emailApi.log({ state: state || undefined, search: search || undefined, page, pageSize: PAGE_SIZE }),
    placeholderData: keepPreviousData,
    staleTime: 0,
  })

  async function retry(id: number) {
    try {
      await emailApi.retry(id)
      toast.success(t('email.retried'))
      await qc.invalidateQueries({ queryKey: ['email', 'log'] })
    } catch (err) { toast.error(apiError(err, t('hr.common.saveFailed'))) }
  }

  return (
    <section className="doc-card">
      <h3 className="detail-h3">{t('email.log')}</h3>
      <div className="form-grid">
        <LabeledInput label={t('hr.common.search')} value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
        <LabeledSelect label={t('hr.common.status')} value={state} onChange={(e) => { setState(e.target.value); setPage(1) }}>
          <option value="">{t('email.allStates')}</option>
          {EMAIL_STATES.map((s) => <option key={s} value={s}>{t(`email.state.${s}`)}</option>)}
        </LabeledSelect>
        <div className="form-actions">
          <button type="button" className="btn btn-ghost" onClick={() => void refetch()}><RotateCw size={14} aria-hidden /> {t('email.refresh')}</button>
        </div>
      </div>
      <EmailLogTable rows={data?.items} loading={isLoading} failed={isError} showRecipient onRetry={canEdit ? retry : undefined} />
      <Pages page={page} total={data?.totalPages ?? 1} onPage={setPage} />
    </section>
  )
}

function Pages({ page, total, onPage }: { page: number; total: number; onPage: (p: number) => void }) {
  const { t } = useTranslation()
  if (total <= 1) return null
  return (
    <div className="row-actions" style={{ marginTop: '.75rem' }}>
      <button type="button" className="btn btn-ghost btn-sm" disabled={page <= 1} onClick={() => onPage(page - 1)}>{t('hr.common.prev')}</button>
      <span className="muted" dir="ltr">{page} / {total}</span>
      <button type="button" className="btn btn-ghost btn-sm" disabled={page >= total} onClick={() => onPage(page + 1)}>{t('hr.common.next')}</button>
    </div>
  )
}
