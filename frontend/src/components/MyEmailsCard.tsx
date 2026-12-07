import { useTranslation } from 'react-i18next'
import { useQuery } from '@tanstack/react-query'
import { auth } from '../lib/auth'
import { emailApi } from '../lib/email'
import EmailLogTable from './EmailLogTable'

/** بريدي: the address my notifications go to and the e-mails sent to me. Nobody else's are ever listed here. */
export default function MyEmailsCard() {
  const { t } = useTranslation()
  const allowed = auth.hasPermission('SelfService.View')
  const { data, isLoading, isError } = useQuery({ queryKey: ['email', 'mine'], queryFn: emailApi.mine, enabled: allowed, staleTime: 0 })
  if (!allowed || data?.mode === 'Off') return null
  return (
    <section className="doc-card">
      <h3 className="detail-h3">{t('email.mine')}</h3>
      {data && (
        <p className="muted">
          {data.muted ? t('email.mineMuted') : data.address
            ? <>{t('email.mineTo')} <bdi dir="ltr">{data.address}</bdi></>
            : t('email.mineNoAddress')}
          {data.mode === 'Test' && <> · {t('email.modeHint.Test')}</>}
        </p>
      )}
      <EmailLogTable rows={data?.recent} loading={isLoading} failed={isError} />
    </section>
  )
}
