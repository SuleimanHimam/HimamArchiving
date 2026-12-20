import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useQueryClient } from '@tanstack/react-query'
import { useToast } from '../components/toast'
import { apiError } from './hr'

/** Runs one act on the server, says how it went, and refreshes every cash desk and taxi screen: a permit
 *  and its receipt change together. Null when it was refused. */
export function useAct() {
  const { t } = useTranslation()
  const toast = useToast()
  const qc = useQueryClient()
  const [busy, setBusy] = useState(false)
  async function act<T>(fn: () => Promise<T>, done: (result: T) => string): Promise<{ result: T } | null> {
    setBusy(true)
    try {
      const result = await fn()
      toast.success(done(result))
      await Promise.all([qc.invalidateQueries({ queryKey: ['finance'] }), qc.invalidateQueries({ queryKey: ['taxi'] })])
      return { result }
    } catch (err) {
      toast.error(apiError(err, t('hr.common.saveFailed')))
      return null
    } finally { setBusy(false) }
  }
  return { busy, act }
}
