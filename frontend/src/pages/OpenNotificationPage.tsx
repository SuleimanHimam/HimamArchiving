import { useEffect } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { useQueryClient } from '@tanstack/react-query'
import { auth } from '../lib/auth'
import { notifications } from '../lib/notifications'
import { notificationRoute } from '../lib/notificationRoutes'
import { NOTIFICATIONS_KEY } from '../lib/useNotifications'

/**
 * Where the link in an e-mail lands: marks that notification read and goes to what it is about. The list is
 * the signed-in user's own, so somebody else's link opens nothing.
 */
export default function OpenNotificationPage() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const qc = useQueryClient()
  const id = Number(useParams().id)

  useEffect(() => {
    let live = true
    notifications.list()
      .then(({ items }) => {
        const n = items.find((x) => x.id === id)
        if (n && !n.isRead) void notifications.markRead(n.id).then(() => qc.invalidateQueries({ queryKey: NOTIFICATIONS_KEY })).catch(() => {})
        return n ? notificationRoute(n, auth.hasPermission) : null
      })
      .catch(() => null)
      .then((route) => { if (live) navigate(route ?? '/app', { replace: true }) })
    return () => { live = false }
  }, [id, navigate, qc])

  return <p className="muted">{t('hr.common.loading')}</p>
}
