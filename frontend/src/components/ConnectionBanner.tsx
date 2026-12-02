import { useCallback, useEffect, useRef, useState, useSyncExternalStore } from 'react'
import { useTranslation } from 'react-i18next'
import { useQueryClient } from '@tanstack/react-query'
import { WifiOff } from 'lucide-react'
import { api } from '../lib/api'
import { connection } from '../lib/connection'
import './connection-banner.css'

const RETRY_MS = 10_000

/** Health lives at the server root, beside /api. */
const healthUrl = () => `${(api.defaults.baseURL ?? '').replace(/\/api\/?$/, '')}/health`

/**
 * "The server is unreachable", said in place. The page underneath stays mounted, so whatever the
 * user typed stays in its fields; once the server answers again every query is refetched.
 */
export default function ConnectionBanner() {
  const { t } = useTranslation()
  const qc = useQueryClient()
  const lost = useSyncExternalStore(connection.subscribe, connection.isLost)
  const [checking, setChecking] = useState(false)
  const wasLost = useRef(false)

  const check = useCallback(async () => {
    setChecking(true)
    try {
      // Bounded: a hung server must not leave the retry button disabled for good.
      const r = await fetch(healthUrl(), { cache: 'no-store', signal: AbortSignal.timeout(8_000) })
      // 503 "draining" is a server that is up but leaving the pool: still not usable.
      if (r.ok) connection.set(false)
    } catch {
      /* still down */
    } finally {
      setChecking(false)
    }
  }, [])

  useEffect(() => {
    const offline = () => connection.set(true)
    const online = () => { void check() }
    window.addEventListener('offline', offline)
    window.addEventListener('online', online)
    return () => {
      window.removeEventListener('offline', offline)
      window.removeEventListener('online', online)
    }
  }, [check])

  useEffect(() => {
    if (!lost) {
      if (wasLost.current) qc.invalidateQueries()
      wasLost.current = false
      return
    }
    wasLost.current = true
    const id = setInterval(() => { void check() }, RETRY_MS)
    return () => clearInterval(id)
  }, [lost, check, qc])

  if (!lost) return null
  return (
    <div className="conn-banner" role="alert">
      <WifiOff size={16} aria-hidden />
      <span>{t('conn.lost')}</span>
      <button type="button" className="btn btn-ghost btn-sm" disabled={checking} onClick={() => void check()}>
        {t('conn.retry')}
      </button>
    </div>
  )
}
