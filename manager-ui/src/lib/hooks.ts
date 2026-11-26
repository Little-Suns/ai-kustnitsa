import { useCallback, useEffect, useRef, useState, type SetStateAction } from 'react'

export interface Polled<T> {
  data: T | null
  error: string | null
  loading: boolean
  /** time of the last successful load */
  updatedAt: Date | null
  reload: () => Promise<void>
  /** replace the data without a request (e.g. after an action returned the new state) */
  set: (v: T) => void
}

/**
 * Loads `load()` now, again when `deps` change, and every `intervalMs` while the tab is visible (the queue and the card
 * refresh themselves: a new ticket or a client's message shows up without a reload). Only the answer of the latest request is
 * applied: a slow poll that returns after a newer one (or after `set`) is dropped, and so is an answer for old deps.
 */
export function usePolling<T>(load: () => Promise<T>, deps: unknown[], intervalMs: number): Polled<T> {
  const [data, setData] = useState<T | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const [updatedAt, setUpdatedAt] = useState<Date | null>(null)
  const loadRef = useRef(load)
  loadRef.current = load
  const seq = useRef(0)

  const run = useCallback(async () => {
    const s = ++seq.current
    try {
      const v = await loadRef.current()
      if (s !== seq.current) return
      setData(v); setError(null); setUpdatedAt(new Date())
    } catch (e) {
      if (s !== seq.current) return
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      if (s === seq.current) setLoading(false)
    }
  }, [])

  useEffect(() => {
    seq.current++
    setLoading(true); setData(null); setError(null)
    void run()
    const t = window.setInterval(() => { if (document.visibilityState === 'visible') void run() }, intervalMs)
    const onVisible = () => { if (document.visibilityState === 'visible') void run() }
    document.addEventListener('visibilitychange', onVisible)
    return () => { window.clearInterval(t); document.removeEventListener('visibilitychange', onVisible) }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, intervalMs])

  const set = useCallback((v: T) => { seq.current++; setData(v); setUpdatedAt(new Date()); setLoading(false) }, [])
  return { data, error, loading, updatedAt, reload: run, set }
}

/** Re-render every `ms` (relative times like «5 мин назад»). */
export function useNow(ms = 30_000) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const t = window.setInterval(() => setNow(Date.now()), ms)
    return () => window.clearInterval(t)
  }, [ms])
  return now
}

/** Hash route: #/queue, #/ticket/H-0001, #/dashboard. */
export function useHashRoute(): string[] {
  const read = () => location.hash.replace(/^#\/?/, '').split('/').filter(Boolean).map(decodeURIComponent)
  const [parts, setParts] = useState(read)
  useEffect(() => {
    const h = () => setParts(read())
    window.addEventListener('hashchange', h)
    return () => window.removeEventListener('hashchange', h)
  }, [])
  return parts
}

const STORED_EVENT = 'manager-ui:stored'

/** A value kept in localStorage (per-browser convenience: the manager's signature, filters). */
export function useStoredState<T>(key: string, initial: T): [T, (v: T) => void] {
  const [v, setV] = useState<T>(() => {
    try {
      const s = localStorage.getItem(key)
      return s === null ? initial : (JSON.parse(s) as T)
    } catch { return initial }
  })
  // other components using the same key follow the change (e.g. the signature in the menu and under the reply box)
  useEffect(() => {
    const h = (e: Event) => { const d = (e as CustomEvent<{ key: string; value: T }>).detail; if (d.key === key) setV(d.value) }
    window.addEventListener(STORED_EVENT, h)
    return () => window.removeEventListener(STORED_EVENT, h)
  }, [key])
  const set = useCallback((nv: T) => {
    setV(nv)
    try { localStorage.setItem(key, JSON.stringify(nv)) } catch { /* storage unavailable */ }
    window.dispatchEvent(new CustomEvent(STORED_EVENT, { detail: { key, value: nv } }))
  }, [key])
  return [v, set]
}

/**
 * A value kept in sessionStorage for this tab (the reply being typed): it survives a remount — e.g. the session expired, the
 * login screen replaced the card and the manager signed in again. The setter takes a value or an updater, like useState.
 */
export function useSessionState(key: string, initial: string): [string, (v: SetStateAction<string>) => void] {
  const read = () => { try { return sessionStorage.getItem(key) ?? initial } catch { return initial } }
  const [v, setV] = useState(read)
  const keyRef = useRef(key)
  if (keyRef.current !== key) { keyRef.current = key; setV(read()) }
  const set = useCallback((nv: SetStateAction<string>) => {
    setV((prev) => {
      const next = typeof nv === 'function' ? nv(prev) : nv
      try { if (next) sessionStorage.setItem(key, next); else sessionStorage.removeItem(key) } catch { /* storage unavailable */ }
      return next
    })
  }, [key])
  return [v, set]
}
