import type { TicketStatus } from '../api/types'

export const STATUS_LABELS: Record<TicketStatus, string> = {
  open: 'Новое',
  in_progress: 'В работе',
  answered: 'Отвечено',
  returned_to_agent: 'У ассистента',
  closed: 'Закрыто',
}

export type Tone = 'neutral' | 'accent' | 'success' | 'warning' | 'danger'

export const STATUS_TONE: Record<TicketStatus, Tone> = {
  open: 'warning',
  in_progress: 'accent',
  answered: 'success',
  returned_to_agent: 'neutral',
  closed: 'neutral',
}

export const ACTIVE_STATUSES: TicketStatus[] = ['open', 'in_progress', 'answered']
export const isActive = (s: TicketStatus) => ACTIVE_STATUSES.includes(s)

export const REASON_LABELS: Record<string, string> = {
  no_price: 'Нет цены',
  public_procurement: 'Госзакупка',
  special_terms: 'Особые условия',
  complaint: 'Жалоба',
  human_requested: 'Просит менеджера',
  not_found: 'Не найдено',
  other: 'Прочее',
}
export const reasonLabel = (r: string) => REASON_LABELS[r] ?? r

export const SLOT_LABELS: Record<string, string> = {
  product: 'Продукт',
  task: 'Задача',
  users: 'Пользователей',
  term: 'Срок',
  deployment: 'Развёртывание',
  org_type: 'Тип организации',
  budget: 'Бюджет',
  need_ru: 'Российский продукт',
  license_type: 'Тип лицензии',
  customer_name: 'Организация',
  inn: 'ИНН',
  kpp: 'КПП',
}
export const slotLabel = (k: string) => SLOT_LABELS[k] ?? k

/** Slots as display pairs: empty values dropped, objects shown as JSON. */
export function slotEntries(slots: Record<string, unknown> | null | undefined): [string, string][] {
  if (!slots) return []
  return Object.entries(slots)
    .filter(([, v]) => v !== null && v !== undefined && v !== '')
    .map(([k, v]) => [k, typeof v === 'string' ? v : JSON.stringify(v)])
}

const time = new Intl.DateTimeFormat('ru-RU', { hour: '2-digit', minute: '2-digit' })
const dateTime = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })
const dayMonth = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'short' })

export const formatTime = (iso: string) => time.format(new Date(iso))
export const formatDateTime = (iso: string) => dateTime.format(new Date(iso))
export const formatDay = (date: string) => dayMonth.format(new Date(`${date}T12:00:00`))

/** «только что», «5 мин назад», «2 ч назад», otherwise the date. */
export function formatAgo(iso: string, now = Date.now()): string {
  const s = Math.round((now - new Date(iso).getTime()) / 1000)
  if (s < 45) return 'только что'
  const m = Math.round(s / 60)
  if (m < 60) return `${m} мин назад`
  const h = Math.round(m / 60)
  if (h < 24) return `${h} ч назад`
  return formatDateTime(iso)
}

const int = new Intl.NumberFormat('ru-RU')
export const formatInt = (n: number) => int.format(n)
export const formatPercent = (share: number) => `${Math.round(share * 100)}%`
export const formatNumber = (n: number, digits = 1) =>
  new Intl.NumberFormat('ru-RU', { maximumFractionDigits: digits, minimumFractionDigits: 0 }).format(n)

/** Plural: plural(5, 'обращение', 'обращения', 'обращений') */
export function plural(n: number, one: string, few: string, many: string) {
  const m10 = n % 10, m100 = n % 100
  if (m10 === 1 && m100 !== 11) return one
  if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return few
  return many
}

/** Pretty JSON if the string is JSON, the string as is otherwise. */
export function prettyJson(v: unknown): string {
  if (typeof v === 'string') {
    try { return JSON.stringify(JSON.parse(v), null, 2) } catch { return v }
  }
  return JSON.stringify(v, null, 2)
}

export const shortId = (id: string) => id.slice(0, 8)

/**
 * A link from server data (journal sources, quotes, attachments, KB conflicts) made safe for `href`: only http(s) and
 * same-origin relative urls; `javascript:`, `data:` and the like give undefined (render the text without a link).
 */
export function safeHref(raw: unknown): string | undefined {
  if (typeof raw !== 'string' || !raw.trim()) return undefined
  try {
    const u = new URL(raw.trim(), window.location.origin)
    return u.protocol === 'http:' || u.protocol === 'https:' ? u.href : undefined
  } catch { return undefined }
}
