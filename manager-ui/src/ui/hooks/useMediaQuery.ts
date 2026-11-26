import { useEffect, useState } from 'react'

export const MQ = {
  md: '(min-width: 768px)',
  lg: '(min-width: 1024px)',
  xl: '(min-width: 1280px)',
} as const

export function useMediaQuery(query: string): boolean {
  const [matches, setMatches] = useState(() => typeof window !== 'undefined' && window.matchMedia(query).matches)
  useEffect(() => {
    const mq = window.matchMedia(query)
    const h = () => setMatches(mq.matches)
    h()
    mq.addEventListener('change', h)
    return () => mq.removeEventListener('change', h)
  }, [query])
  return matches
}

/** < md (768px): phone layout */
export const useIsMobile = () => !useMediaQuery(MQ.md)

/** Non-reactive snapshot of the phone-layout breakpoint (for canvas / measurement code). */
export const isMobileViewport = () => !window.matchMedia(MQ.md).matches
