import { useEffect, useState } from 'react'
import { api, ApiError, UNAUTHORIZED_EVENT } from '../api/client'
import { LoginPage } from '../features/login/LoginPage'
import { Shell } from './Shell'

type Session = 'checking' | 'anonymous' | 'signed-in'

/** Session gate: the HttpOnly cookie is invisible to JS, so a cheap authorised request tells whether it is still valid. */
export function App() {
  const [session, setSession] = useState<Session>('checking')

  useEffect(() => {
    let alive = true
    api.tickets({ limit: 1 })
      .then(() => { if (alive) setSession('signed-in') })
      .catch((e) => { if (alive) setSession(e instanceof ApiError && e.status === 401 ? 'anonymous' : 'signed-in') })
    const drop = () => setSession('anonymous')
    window.addEventListener(UNAUTHORIZED_EVENT, drop)
    return () => { alive = false; window.removeEventListener(UNAUTHORIZED_EVENT, drop) }
  }, [])

  if (session === 'checking') return <div className="h-dvh bg-shell" aria-busy="true" />
  if (session === 'anonymous') return <LoginPage onSignedIn={() => setSession('signed-in')} />
  return <Shell onSignedOut={() => setSession('anonymous')} />
}
