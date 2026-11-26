import type { ConversationCard, ConversationList, KbArticle, KbReview, KbStatus, LoginResult, Metrics, TicketActionResult, TicketCard, TicketList } from './types'

// The cabinet talks to chat-gateway on the same origin (nginx / the Vite dev server proxy /api), so the session is the
// HttpOnly cookie `manager_session` set by /login: no token in JS storage.

export class ApiError extends Error {
  constructor(public status: number, message: string) { super(message) }
}

/** Fired on any 401: the App drops back to the login screen. */
export const UNAUTHORIZED_EVENT = 'manager-ui:unauthorized'

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  let res: Response
  try {
    res = await fetch(`/api/manager${path}`, {
      method,
      credentials: 'same-origin',
      headers: body === undefined ? { Accept: 'application/json' } : { Accept: 'application/json', 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    })
  } catch {
    throw new ApiError(0, 'Сервер недоступен. Проверьте соединение.')
  }
  if (res.status === 401 && path !== '/login') window.dispatchEvent(new Event(UNAUTHORIZED_EVENT))
  if (!res.ok) throw new ApiError(res.status, await problemText(res))
  if (res.status === 204) return undefined as T
  return (await res.json()) as T
}

async function problemText(res: Response): Promise<string> {
  try {
    const p = (await res.json()) as { detail?: string; title?: string; errors?: Record<string, string[]> }
    const first = p.errors ? Object.values(p.errors).flat()[0] : undefined
    return p.detail || first || p.title || `Ошибка ${res.status}`
  } catch {
    return `Ошибка ${res.status}`
  }
}

export interface TicketQuery { status?: string; reason?: string; sort?: string; limit?: number }
export interface ConversationQuery { filter?: string; sort?: string; limit?: number }

const qs = (q: Record<string, string | number | undefined>) => {
  const p = new URLSearchParams()
  for (const [k, v] of Object.entries(q)) if (v !== undefined && v !== '') p.set(k, String(v))
  const s = p.toString()
  return s ? `?${s}` : ''
}

export const api = {
  login: (login: string, password: string) => request<LoginResult>('POST', '/login', { login, password }),
  logout: () => request<void>('POST', '/logout'),
  tickets: (q: TicketQuery = {}) => request<TicketList>('GET', `/tickets${qs({ ...q })}`),
  ticket: (id: string) => request<TicketCard>('GET', `/tickets/${encodeURIComponent(id)}`),
  conversations: (q: ConversationQuery = {}) => request<ConversationList>('GET', `/conversations${qs({ ...q })}`),
  conversation: (id: string) => request<ConversationCard>('GET', `/conversations/${encodeURIComponent(id)}`),
  take: (id: string, name?: string) => request<TicketActionResult>('POST', `/tickets/${encodeURIComponent(id)}/take`, { name }),
  reply: (id: string, text: string, name?: string) =>
    request<TicketActionResult>('POST', `/tickets/${encodeURIComponent(id)}/reply`, { text, name }),
  returnToAgent: (id: string, text?: string, name?: string) =>
    request<TicketActionResult>('POST', `/tickets/${encodeURIComponent(id)}/return`, { text: text || undefined, name }),
  close: (id: string, text?: string, name?: string) =>
    request<TicketActionResult>('POST', `/tickets/${encodeURIComponent(id)}/close`, { text: text || undefined, name }),
  metrics: (q: { date?: string; from?: string; to?: string } = {}) => request<Metrics>('GET', `/metrics${qs(q)}`),
  kbStatus: () => request<KbStatus>('GET', '/kb/status'),
  kbArticles: (status?: string) => request<KbArticle[]>('GET', `/kb/articles${qs({ status })}`),
  kbHide: (id: number, name?: string) => request<KbArticle>('POST', `/kb/articles/${id}/hide`, { name }),
  kbRestore: (id: number) => request<KbArticle>('POST', `/kb/articles/${id}/restore`),
  kbReviews: (status?: string) => request<KbReview[]>('GET', `/kb/reviews${qs({ status })}`),
  kbAccept: (id: number, name?: string) => request<KbReview>('POST', `/kb/reviews/${id}/accept`, { name }),
  kbReject: (id: number, name?: string) => request<KbReview>('POST', `/kb/reviews/${id}/reject`, { name }),
}
