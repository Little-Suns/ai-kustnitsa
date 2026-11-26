// Adapted from @slidzy/ui src/lib/theme.ts: storage key, default 'system', canvas particle colours dropped.
import { useSyncExternalStore } from 'react'

export type ThemePref = 'dark' | 'light' | 'system'
export type ThemeMode = 'dark' | 'light'

/** Storage key. index.html's pre-paint script repeats this literal (an inline script cannot import) - keep them in sync. */
export const STORAGE_KEY = 'manager-ui.theme'
const KEY = STORAGE_KEY
const DEFAULT: ThemePref = 'system'

/** <meta name="theme-color"> follows the island surface: read from the --c-island token, so there is no second copy of the hex. */
function islandHex(): string | null {
  const v = getComputedStyle(document.documentElement).getPropertyValue('--c-island').trim().split(/\s+/).map(Number)
  if (v.length !== 3 || v.some((n) => Number.isNaN(n))) return null
  return '#' + v.map((n) => n.toString(16).padStart(2, '0')).join('').toUpperCase()
}

function readPref(): ThemePref {
  try {
    const v = localStorage.getItem(KEY)
    if (v === 'dark' || v === 'light' || v === 'system') return v
  } catch { /* storage unavailable */ }
  return DEFAULT
}

const mq = typeof window !== 'undefined' && window.matchMedia ? window.matchMedia('(prefers-color-scheme: light)') : null
const resolve = (p: ThemePref): ThemeMode => (p === 'system' ? (mq?.matches ? 'light' : 'dark') : p)

let pref: ThemePref = readPref()
let mode: ThemeMode = resolve(pref)
const subs = new Set<() => void>()

function apply() {
  mode = resolve(pref)
  const el = document.documentElement
  el.classList.toggle('theme-light', mode === 'light')
  el.style.colorScheme = mode
  const hex = islandHex()
  if (hex) document.querySelector('meta[name="theme-color"]')?.setAttribute('content', hex)
  subs.forEach((f) => f())
}

export function setThemePref(p: ThemePref) {
  pref = p
  try { localStorage.setItem(KEY, p) } catch { /* ignore */ }
  apply()
}
export const getThemePref = () => pref
export const getThemeMode = () => mode

function subscribe(f: () => void) { subs.add(f); return () => { subs.delete(f) } }

/** Call once at startup (main.tsx): syncs <html>, follows the OS when pref = 'system'. */
export function initTheme() {
  apply()
  mq?.addEventListener?.('change', () => { if (pref === 'system') apply() })
}

export function useThemePref(): [ThemePref, (p: ThemePref) => void] {
  const p = useSyncExternalStore(subscribe, getThemePref, getThemePref)
  return [p, setThemePref]
}
/** Resolved mode ('dark' | 'light'); re-renders on change. */
export function useTheme(): ThemeMode {
  return useSyncExternalStore(subscribe, getThemeMode, getThemeMode)
}
export const THEME_LABELS: Record<ThemePref, string> = { dark: 'Тёмная', light: 'Светлая', system: 'Как в системе' }
