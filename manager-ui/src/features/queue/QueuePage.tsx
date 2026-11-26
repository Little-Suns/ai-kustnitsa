import { FileText, MessageCircle, RefreshCw } from 'lucide-react'
import { Chip, cx } from '../../ui'
import { api } from '../../api/client'
import type { ConversationFilter, ConversationSummary, Ticket, TicketStatus } from '../../api/types'
import { useNow, usePolling, useStoredState } from '../../lib/hooks'
import { formatAgo, formatDateTime, plural, REASON_LABELS, reasonLabel, shortId, slotEntries, slotLabel } from '../../lib/format'
import { Empty, ErrorNote, Freshness, Loading, Section, StatusBadge, inputClass } from '../../components/parts'
import { DialogState } from '../dialog/DialogPage'

/**
 * Three tabs: handed-off tickets that still need a manager, dialogs the agent handles alone, and every dialog (closed
 * tickets included; the ticket status is a badge in the row, the narrowing is the «Показать» select).
 */
type Tab = { id: string; title: string; statuses: TicketStatus[]; dialogs?: ConversationFilter }
const TABS: Tab[] = [
  { id: 'active', title: 'Ждут менеджера', statuses: ['open', 'in_progress', 'answered'] },
  { id: 'agent', title: 'Ведёт ассистент', statuses: [], dialogs: 'agent' },
  { id: 'dialogs', title: 'Все диалоги', statuses: [], dialogs: 'all' },
]

const DIALOG_FILTERS: { id: ConversationFilter; title: string }[] = [
  { id: 'all', title: 'Все диалоги' },
  { id: 'tickets', title: 'С передачей менеджеру' },
  { id: 'quotes', title: 'С КП' },
  { id: 'agent', title: 'Ведёт ассистент' },
  { id: 'ended', title: 'Завершённые' },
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
  const [dialogFilter, setDialogFilter] = useStoredState('manager-ui.queue.dialogFilter', 'all')
  const current = TABS.find((t) => t.id === tab) ?? TABS[0]
  const statuses = current.statuses
  const shownFilter = (DIALOG_FILTERS.find((f) => f.id === dialogFilter) ?? DIALOG_FILTERS[0]).id
  const dialogs: ConversationFilter | undefined = current.id === 'dialogs' ? shownFilter : current.dialogs
  // Ticket tabs: the full list; on a dialog tab one item, only for the counts on the ticket tabs.
  const list = usePolling(
    () => api.tickets({ status: statuses.join(','), reason, sort, limit: dialogs ? 1 : 200 }),
    [tab, reason, sort],
    QUEUE_REFRESH_MS,
  )
  // The other way round: dialog counts are always shown, the list only on a dialog tab.
  const convs = usePolling(
    () => api.conversations({ filter: dialogs ?? 'all', sort, limit: dialogs ? 200 : 1 }),
    [tab, sort, shownFilter],
    QUEUE_REFRESH_MS,
  )
  const now = useNow(15_000)
  const counts = list.data?.counts ?? {}
  const countOf = (t: Tab) => t.dialogs
    ? convs.data?.counts[t.id === 'dialogs' ? 'all' : t.dialogs] ?? 0
    : (t.statuses.length ? t.statuses : (Object.keys(counts) as TicketStatus[])).reduce((n, k) => n + (counts[k] ?? 0), 0)
  const shown = dialogs ? convs : list
  const items = list.data?.items ?? []
  const dialogItems = convs.data?.items ?? []
  const waiting = dialogs ? 0 : items.filter((t) => t.awaitingManager).length

  return (
    <Section
      title="Очередь обращений"
      actions={(
        <div className="flex items-center gap-2">
          <Freshness updatedAt={shown.updatedAt} error={shown.error} />
          <button onClick={() => void shown.reload()} aria-label="Обновить" title="Обновить"
            className="w-9 h-9 rounded-full flex items-center justify-center text-fg-2 hover:bg-hover"><RefreshCw size={16} /></button>
        </div>
      )}
    >
      <div role="tablist" aria-label="Статус" className="flex gap-1 overflow-x-auto no-scrollbar -mx-1 px-1">
        {TABS.map((t) => (
          <Chip key={t.id} role="tab" aria-selected={tab === t.id} active={tab === t.id} onClick={() => setTab(t.id)} className="px-4">
            {t.title}{(t.dialogs ? convs.data : list.data) && <span className="ml-1.5 text-fg-3">{countOf(t)}</span>}
          </Chip>
        ))}
      </div>

      <div className="flex flex-col sm:flex-row sm:flex-wrap gap-2">
        {!dialogs && (
          <select value={reason} onChange={(e) => setReason(e.target.value)} aria-label="Причина передачи" className={cx(inputClass, 'h-10 w-full sm:w-56')}>
            <option value="">Все причины</option>
            {Object.entries(REASON_LABELS).map(([id, title]) => <option key={id} value={id}>{title}</option>)}
          </select>
        )}
        {current.id === 'dialogs' && (
          <select value={shownFilter} onChange={(e) => setDialogFilter(e.target.value)} aria-label="Показать" className={cx(inputClass, 'h-10 w-full sm:w-64')}>
            {DIALOG_FILTERS.map((f) => <option key={f.id} value={f.id}>{f.title}</option>)}
          </select>
        )}
        <select value={sort} onChange={(e) => setSort(e.target.value)} aria-label="Сортировка" className={cx(inputClass, 'h-10 w-full sm:w-60')}>
          {SORTS.map((s) => <option key={s.id} value={s.id}>{s.title}</option>)}
        </select>
        {waiting > 0 && (
          <span className="sm:self-center text-meta text-warning">
            {waiting} {plural(waiting, 'ждёт', 'ждут', 'ждут')} ответа
          </span>
        )}
      </div>

      <ErrorNote>{!shown.data && shown.error}</ErrorNote>
      {dialogs ? (
        convs.loading && !convs.data ? <Loading /> : dialogItems.length === 0 ? (
          <Empty>{current.id === 'agent' ? 'Диалогов, которые ведёт ассистент, нет.' : 'Диалогов нет.'}</Empty>
        ) : (
          <div className="flex flex-col">
            <div className="hidden lg:grid grid-cols-dialogs gap-4 px-3 pb-2 text-meta text-fg-3 border-b border-line">
              <span>Диалог</span><span>Запрос и последнее сообщение</span><span>Сообщений</span><span>Состояние</span><span className="text-right">Последнее</span>
            </div>
            <ul className="flex flex-col divide-y divide-line-soft">
              {dialogItems.map((c) => <DialogRow key={c.conversationId} c={c} now={now} />)}
            </ul>
            {convs.data && convs.data.total > dialogItems.length && (
              <p className="text-meta text-fg-3 pt-3">Показаны {dialogItems.length} из {convs.data.total}.</p>
            )}
          </div>
        )
      ) : list.loading && !list.data ? <Loading /> : items.length === 0 ? (
        <Empty>{current.id === 'active' ? 'Обращений, которые ждут менеджера, нет — ассистент справляется сам. Его диалоги — во вкладке «Ведёт ассистент».' : 'Обращений нет.'}</Empty>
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
        className="block px-3 py-3 rounded-ctl hover:bg-hover transition-colors lg:grid lg:grid-cols-queue lg:gap-4 lg:items-start">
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

const LAST_ROLE: Record<string, string> = { user: 'Клиент', assistant: 'Ассистент', manager: 'Менеджер' }

function DialogRow({ c, now }: { c: ConversationSummary; now: number }) {
  return (
    <li>
      <a href={`#/dialog/${encodeURIComponent(c.conversationId)}`}
        className="block px-3 py-3 rounded-ctl hover:bg-hover transition-colors lg:grid lg:grid-cols-dialogs lg:gap-4 lg:items-start">
        <div className="flex items-center gap-2 lg:block">
          <span className="font-mono font-medium text-fg">{shortId(c.conversationId)}</span>
          {c.quoteCount > 0 && (
            <span className="inline-flex items-center gap-1 text-micro text-accent lg:mt-1 lg:flex" title="Клиенту отправлено КП">
              <FileText size={14} />КП{c.quoteCount > 1 && ` × ${c.quoteCount}`}
            </span>
          )}
          <span className="flex-1 lg:hidden" />
          <span className="lg:hidden"><DialogState c={c} /></span>
        </div>
        <div className="min-w-0 mt-1 lg:mt-0">
          <p className="text-ui text-fg line-clamp-2 break-words">{c.firstUserText ?? '—'}</p>
          {c.lastText && c.messageCount > 1 && (
            <p className="text-micro text-fg-2 mt-1 truncate">{LAST_ROLE[c.lastRole ?? ''] ?? c.lastRole}: {c.lastText}</p>
          )}
        </div>
        <div className="mt-2 lg:mt-0 flex items-center gap-2 text-meta lg:block">
          <span className="text-fg-2">{c.messageCount}{c.ticket && <span className="text-fg-3"> · {c.ticket.ticketId}</span>}</span>
          <span className="flex-1 lg:hidden" />
          <time dateTime={c.lastMessageAt} title={formatDateTime(c.lastMessageAt)} className="text-fg-3 lg:hidden">{formatAgo(c.lastMessageAt, now)}</time>
        </div>
        <div className="hidden lg:block"><DialogState c={c} /></div>
        <time dateTime={c.lastMessageAt} title={formatDateTime(c.lastMessageAt)} className="hidden lg:block text-meta text-fg-3 text-right">
          {formatAgo(c.lastMessageAt, now)}
        </time>
      </a>
    </li>
  )
}
