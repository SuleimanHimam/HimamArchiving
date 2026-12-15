import { useState, useRef, useEffect } from 'react'
import { useNavigate } from 'react-router-dom'
import { AnimatePresence, motion } from 'motion/react'
import { useTranslation } from 'react-i18next'
import { useQueryClient } from '@tanstack/react-query'
import { BellDot } from 'lucide-react'
import { type NotificationDto } from '../lib/notifications'
import {
  useNotifications, useUnreadCount, useMarkRead, useMarkAllRead,
  NOTIFICATIONS_KEY,
} from '../lib/useNotifications'
import { notificationRoute } from '../lib/notificationRoutes'
import { auth } from '../lib/auth'
import './notificationbell.css'

export default function NotificationBell() {
  const { t, i18n } = useTranslation()
  const navigate = useNavigate()
  const qc = useQueryClient()
  const [open, setOpen] = useState(false)
  const ref = useRef<HTMLDivElement>(null)

  const { data: unread = 0 } = useUnreadCount()
  const { data: list } = useNotifications(false)
  const markRead = useMarkRead()
  const markAll = useMarkAllRead()

  // A new notification is news about something that may be open: a document approved while its page is showing.
  const seen = useRef(unread)
  useEffect(() => {
    if (unread > seen.current) {
      qc.invalidateQueries({ queryKey: ['supply'] })
      qc.invalidateQueries({ queryKey: ['hr', 'me'] })
    }
    seen.current = unread
  }, [unread, qc])

  const items = list?.items ?? []
  const locale = i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en'

  // Refetch full list whenever panel opens.
  function toggle() {
    const next = !open
    setOpen(next)
    if (next) qc.invalidateQueries({ queryKey: NOTIFICATIONS_KEY })
  }

  useEffect(() => {
    function onClick(e: MouseEvent) {
      if (ref.current && !ref.current.contains(e.target as Node)) setOpen(false)
    }
    document.addEventListener('mousedown', onClick)
    return () => document.removeEventListener('mousedown', onClick)
  }, [])

  async function onItem(n: NotificationDto) {
    if (!n.isRead) markRead.mutate(n.id)
    const route = notificationRoute(n, auth.hasPermission)
    setOpen(false)
    if (!route) return
    // It says that something changed: the screen it opens must not show what was read minutes ago. The approvals inbox opened
    // empty beside the very request it was told about (QA 89).
    void qc.invalidateQueries()
    navigate(route)
  }

  return (
    <div className="bell" ref={ref}>
      <button className="bell__btn" onClick={toggle} title={t('notifications.title')} aria-label={t('notifications.title')}>
        {/* strokeWidth 2, matching the other lucide icons in the header — at 1.75
            the bell rendered visibly lighter than everything beside it. */}
        <span className="bell__icon"><BellDot size={18} strokeWidth={2} /></span>
        {unread > 0 && <span className="bell__badge">{unread > 99 ? '99+' : unread}</span>}
      </button>

      <AnimatePresence>
        {open && (
          <motion.div
            className="bell__panel"
            initial={{ opacity: 0, y: -8 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -8 }}
          >
            <div className="bell__head">
              <span>{t('notifications.title')}</span>
              {unread > 0 && (
                <button className="bell__markall" onClick={() => markAll.mutate()}>
                  {t('notifications.markAllRead')}
                </button>
              )}
            </div>
            <ul className="bell__list">
              {items.length === 0 && <li className="bell__empty">{t('notifications.empty')}</li>}
              {items.map((n) => (
                <li
                  key={n.id}
                  className={`bell__item ${n.isRead ? '' : 'is-unread'} ${n.isEscalation ? 'is-escalation' : ''}`}
                  onClick={() => onItem(n)}
                >
                  <div className="bell__title">{n.title}</div>
                  {n.body && <div className="bell__body">{n.body}</div>}
                  <div className="bell__time mono">{new Date(n.createdAt).toLocaleString(locale)}</div>
                </li>
              ))}
            </ul>
          </motion.div>
        )}
      </AnimatePresence>
    </div>
  )
}
