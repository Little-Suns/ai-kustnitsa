import { MessageCircle, RefreshCw } from 'lucide-react'
import { Chip, cx } from '../../ui'
import { api } from '../../api/client'
import type { Ticket, TicketStatus } from '../../api/types'
import { useNow, usePolling, useStoredState } from '../../lib/hooks'
import { formatAgo, formatDateTime, plural, REASON_LABELS, reasonLabel, shortId, slotEntries, slotLabel } from '../../lib/format'
import { Empty, ErrorNote, Freshness, Loading, Section, StatusBadge, inputClass } from '../../components/parts'

/** Tabs over `counts` (by status, regardless of filters). */
const TABS: { id: string; title: string; statuses: TicketStatus[] }[] = [
  { id: 'active', title: 'Активные', statuses: ['open', 'in_progress', 'answered'] },
  { id: 'open', title: 'Новые', statuses: ['open'] },
  { id: 'in_progress', title: 'В работе', statuses: ['in_progress'] },
  { id: 'answered', title: 'Отвечено', statuses: ['answered'] },
  { id: 'done', title: 'Завершённые', statuses: ['returned_to_agent', 'closed'] },
  { id: 'all', title: 'Все', statuses: [] },
]

const SORTS = [
  { id: 'newest', title: 'Сначала новые' },
  { id: 'oldest', title: 'Сначала старые' },
  { id: 'updated', title: 'По последнему изменению' },
]

export const QUEUE_REFRESH_MS = 7_000

export function QueuePage() {
  const [tab, setTab] = useStoredState('manager-ui.queue.tab', 'active')
  const [reason, setReason] = useStoredState('manager-ui.queue.reason', '')
  const [sort, setSort] = useStoredState('manager-ui.queue.sort', 'newest')
  const statuses = (TABS.find((t) => t.id === tab) ?? TABS[0]).statuses
  const list = usePolling(
    () => api.tickets({ status: statuses.join(','), reason, sort, limit: 200 }),
    [tab, reason, sort],
    QUEUE_REFRESH_MS,
  )
  const now = useNow(15_000)
  const counts = list.data?.counts ?? {}
  const countOf = (s: TicketStatus[]) => (s.length ? s : (Object.keys(counts) as TicketStatus[])).reduce((n, k) => n + (counts[k] ?? 0), 0)
  const items = list.data?.items ?? []
  const waiting = items.filter((t) => t.awaitingManager).length

  return (
    <Section
      title="Очередь обращений"
      actions={(
        <div className="flex items-center gap-2">
          <Freshness updatedAt={list.updatedAt} error={list.error} />
          <button onClick={() => void list.reload()} aria-label="Обновить" title="Обновить"
            className="w-9 h-9 rounded-full flex items-center justify-center text-fg-2 hover:bg-hover"><RefreshCw size={16} /></button>
        </div>
      )}
    >
      <div role="tablist" aria-label="Статус" className="flex gap-1 overflow-x-auto no-scrollbar -mx-1 px-1">
        {TABS.map((t) => (
          <Chip key={t.id} role="tab" aria-selected={tab === t.id} active={tab === t.id} onClick={() => setTab(t.id)} className="px-4">
            {t.title}{list.data && <span className="ml-1.5 text-fg-3">{countOf(t.statuses)}</span>}
          </Chip>
        ))}
      </div>

      <div className="flex flex-wrap gap-2">
        <select value={reason} onChange={(e) => setReason(e.target.value)} aria-label="Причина передачи" className={cx(inputClass, 'h-10 flex-1 min-w-0 sm:flex-none sm:w-56')}>
          <option value="">Все причины</option>
          {Object.entries(REASON_LABELS).map(([id, title]) => <option key={id} value={id}>{title}</option>)}
        </select>
        <select value={sort} onChange={(e) => setSort(e.target.value)} aria-label="Сортировка" className={cx(inputClass, 'h-10 flex-1 min-w-0 sm:flex-none sm:w-60')}>
          {SORTS.map((s) => <option key={s.id} value={s.id}>{s.title}</option>)}
        </select>
        {waiting > 0 && (
          <span className="self-center text-meta text-warning">
            {waiting} {plural(waiting, 'ждёт', 'ждут', 'ждут')} ответа
          </span>
        )}
      </div>

      <ErrorNote>{!list.data && list.error}</ErrorNote>
      {list.loading && !list.data ? <Loading /> : items.length === 0 ? (
        <Empty>{tab === 'active' ? 'Активных обращений нет — ассистент справляется сам.' : 'Обращений нет.'}</Empty>
      ) : (
        <div className="flex flex-col">
          <div className="hidden lg:grid grid-cols-queue gap-4 px-3 pb-2 text-meta text-fg-3 border-b border-line">
            <span>Номер</span><span>Клиент и запрос</span><span>Причина</span><span>Статус</span><span className="text-right">Создано</span>
          </div>
          <ul className="flex flex-col divide-y divide-line-soft">
            {items.map((t) => <Row key={t.ticketId} t={t} now={now} />)}
          </ul>
          {list.data && list.data.total > items.length && (
            <p className="text-meta text-fg-3 pt-3">Показаны {items.length} из {list.data.total}. Уточните фильтр.</p>
          )}
        </div>
      )}
    </Section>
  )
}

function Row({ t, now }: { t: Ticket; now: number }) {
  const slots = slotEntries(t.slots).filter(([k]) => k !== 'task').slice(0, 3)
  const customer = typeof t.slots?.customer_name === 'string' ? t.slots.customer_name : null
  return (
    <li>
      <a href={`#/ticket/${encodeURIComponent(t.ticketId)}`}
        className="block px-3 py-3 -mx-1 rounded-ctl hover:bg-hover transition-colors lg:grid lg:grid-cols-queue lg:gap-4 lg:items-start">
        <div className="flex items-center gap-2 lg:block">
          <span className="font-mono font-medium text-fg">{t.ticketId}</span>
          {t.awaitingManager && (
            <span className="inline-flex items-center gap-1 text-micro text-warning lg:mt-1 lg:flex" title="Есть непрочитанное сообщение клиента">
              <MessageCircle size={14} />ждёт ответа
            </span>
          )}
          <span className="flex-1 lg:hidden" />
          <span className="lg:hidden"><StatusBadge status={t.status} /></span>
        </div>
        <div className="min-w-0 mt-1 lg:mt-0">
          <p className="text-meta text-fg-3 truncate">
            {customer ?? `Диалог ${shortId(t.conversationId)}`}
            {t.managerName && <> · {t.managerName}</>}
          </p>
          <p className="text-ui text-fg line-clamp-2 break-words">{t.summary}</p>
          {slots.length > 0 && (
            <p className="text-micro text-fg-2 mt-1 truncate">{slots.map(([k, v]) => `${slotLabel(k)}: ${v}`).join(' · ')}</p>
          )}
        </div>
        <div className="mt-2 lg:mt-0 flex items-center gap-2 text-meta lg:block">
          <span className="text-fg-2">{reasonLabel(t.reason)}</span>
          <span className="flex-1 lg:hidden" />
          <time dateTime={t.createdAt} title={formatDateTime(t.createdAt)} className="text-fg-3 lg:hidden">{formatAgo(t.createdAt, now)}</time>
        </div>
        <div className="hidden lg:block"><StatusBadge status={t.status} /></div>
        <time dateTime={t.createdAt} title={formatDateTime(t.createdAt)} className="hidden lg:block text-meta text-fg-3 text-right">
          {formatAgo(t.createdAt, now)}
        </time>
      </a>
    </li>
  )
}
