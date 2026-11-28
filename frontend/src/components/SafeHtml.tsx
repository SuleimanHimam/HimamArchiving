import { useMemo } from 'react'
import { sanitizeRichHtml } from '../lib/reportTemplates'

/** Renders stored rich text (correspondence bodies) through the tag/attribute allow-list.
 *  The body is written by another user, so it is never handed to the DOM as-is. */
export function SafeHtml({ html, className }: { html: string; className?: string }) {
  const clean = useMemo(() => sanitizeRichHtml(html), [html])
  return <div className={className} dangerouslySetInnerHTML={{ __html: clean }} />
}
