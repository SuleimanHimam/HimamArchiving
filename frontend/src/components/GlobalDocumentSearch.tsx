import { useEffect, useRef, useState, type KeyboardEvent } from 'react'
import { FileText, Lock, Search, X } from 'lucide-react'
import { useNavigate } from 'react-router-dom'
import { AnimatePresence, motion } from 'motion/react'
import { useTranslation } from 'react-i18next'
import { documents, type DocumentSearchHit, type DocumentSearchResult, DOC_STATUS_LABELS } from '../lib/documents'
import './globaldocumentsearch.css'

const MIN_CHARS = 2
const MIN_INSIDE = 3
const DEBOUNCE_MS = 250
const NOTHING: DocumentSearchResult = { items: [], more: false }

/** The box on every page: documents by their own data at once, and then by the words inside their files. */
export default function GlobalDocumentSearch() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const [query, setQuery] = useState('')
  const [named, setNamed] = useState<DocumentSearchResult | null>(null)
  const [inside, setInside] = useState<DocumentSearchResult | null>(null)
  const [failed, setFailed] = useState(false)
  const [open, setOpen] = useState(false)
  const [active, setActive] = useState(-1)
  const boxRef = useRef<HTMLDivElement>(null)
  const q = query.trim()

  useEffect(() => {
    if (q.length < MIN_CHARS) return
    // A search overtaken by the next letter is dropped: its answer may come after the newer one.
    const ctl = new AbortController()
    const ask = (within: boolean, set: (r: DocumentSearchResult) => void) =>
      documents.search(q, within, ctl.signal).then(set).catch(() => { if (!ctl.signal.aborted) { setFailed(true); set(NOTHING) } })
    const timer = setTimeout(() => {
      void ask(false, setNamed)
      if (q.length >= MIN_INSIDE) void ask(true, setInside)
      else setInside(NOTHING)
    }, DEBOUNCE_MS)
    return () => { clearTimeout(timer); ctl.abort() }
  }, [q])

  useEffect(() => {
    function onClickOutside(e: MouseEvent) {
      if (boxRef.current && !boxRef.current.contains(e.target as Node)) setOpen(false)
    }
    document.addEventListener('mousedown', onClickOutside)
    return () => document.removeEventListener('mousedown', onClickOutside)
  }, [])

  function type(value: string) {
    if (value.trim() !== q) { setNamed(null); setInside(null); setFailed(false); setActive(-1) }
    setQuery(value)
    setOpen(true)
  }

  function goToResults() {
    if (!q) return
    setOpen(false)
    navigate(`/app/documents?search=${encodeURIComponent(q)}`)
  }

  function goToDoc(id: number) {
    setOpen(false)
    navigate(`/app/documents/${id}`)
  }

  const hits = [...(named?.items ?? []), ...(inside?.items ?? [])]

  function onKeyDown(e: KeyboardEvent) {
    if (e.key === 'Enter') {
      e.preventDefault()
      if (open && hits[active]) goToDoc(hits[active].id)
      else goToResults()
    } else if (e.key === 'Escape') setOpen(false)
    else if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && hits.length > 0) {
      e.preventDefault()
      setOpen(true)
      setActive((i) => (e.key === 'ArrowDown' ? (i + 1) % hits.length : (i <= 0 ? hits.length : i) - 1))
    }
  }

  const row = (d: DocumentSearchHit, i: number) => (
    <li key={d.id} id={`gds-${i}`} role="option" aria-selected={i === active} className={`gds__item ${i === active ? 'is-active' : ''}`}
      onClick={() => goToDoc(d.id)} onMouseEnter={() => setActive(i)}>
      <span className="gds__item-title">{d.title}</span>
      {d.snippet && (
        <span className="gds__snippet">
          {d.snippet.cutBefore && '… '}
          {d.snippet.parts.map((p, n) => (p.hit ? <mark key={n}>{p.text}</mark> : <span key={n}>{p.text}</span>))}
          {d.snippet.cutAfter && ' …'}
        </span>
      )}
      {d.hidden && <span className="gds__snippet"><Lock size={12} aria-hidden /> {t('nav.searchSecret')}</span>}
      <span className="gds__item-meta">
        <span className="mono">{d.documentNumber}</span>
        <span className={`status-pill s-${d.status.toLowerCase()}`}>{DOC_STATUS_LABELS[d.status] ?? d.status}</span>
        {d.fileName && <span className="gds__file"><FileText size={12} aria-hidden /> <bdi>{d.fileName}</bdi></span>}
      </span>
    </li>
  )

  const first = named?.items.length ?? 0
  const waiting = t('common.loading')

  return (
    <div className="gds" ref={boxRef}>
      <div className="gds__box">
        <Search className="gds__icon" size={15} aria-hidden />
        <input
          className="gds__input"
          type="search"
          role="combobox"
          aria-expanded={open && q.length >= MIN_CHARS}
          aria-controls="gds-results"
          aria-activedescendant={active >= 0 ? `gds-${active}` : undefined}
          placeholder={t('nav.searchPlaceholder')}
          title={t('nav.searchHint')}
          value={query}
          maxLength={200}
          onFocus={() => setOpen(true)}
          onChange={(e) => type(e.target.value)}
          onKeyDown={onKeyDown}
        />
        {query && (
          <button className="gds__clear" type="button" aria-label={t('nav.searchClear')} onClick={() => type('')}><X size={14} aria-hidden /></button>
        )}
      </div>

      <AnimatePresence>
        {open && q.length >= MIN_CHARS && (
          <motion.div
            className="gds__dropdown"
            initial={{ opacity: 0, y: -6 }}
            animate={{ opacity: 1, y: 0 }}
            exit={{ opacity: 0, y: -6 }}
            transition={{ duration: 0.15 }}
          >
            <div className="gds__results" id="gds-results" role="listbox" aria-label={t('nav.searchPlaceholder')}>
              {!named ? <div className="gds__state" role="status">{waiting}</div> : first > 0 && (
                <>
                  <div className="gds__group">{t('nav.searchByData')}</div>
                  <ul className="gds__list">{named.items.map((d, i) => row(d, i))}</ul>
                </>
              )}
              {named && (!inside ? <div className="gds__state" role="status">{t('nav.searchingInside')}</div> : inside.items.length > 0 && (
                <>
                  <div className="gds__group">{t('nav.searchInside')}</div>
                  <ul className="gds__list">{inside.items.map((d, i) => row(d, first + i))}</ul>
                </>
              ))}
              {named && inside && hits.length === 0 && <div className="gds__state">{t(failed ? 'nav.searchFailed' : 'documents.empty')}</div>}
            </div>
            {(named?.more || inside?.more) && <button className="gds__more" onClick={goToResults}>{t('nav.searchAll')}</button>}
          </motion.div>
        )}
      </AnimatePresence>
    </div>
  )
}
