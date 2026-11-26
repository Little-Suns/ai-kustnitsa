import { Bot, CircleCheck } from 'lucide-react'
import { api } from '../../api/client'
import type { ConversationSummary } from '../../api/types'
import { usePolling } from '../../lib/hooks'
import { formatDateTime, isActive, reasonLabel, shortId, slotEntries, slotLabel } from '../../lib/format'
import { Badge, ErrorNote, Freshness, Loading, Section, StatusBadge } from '../../components/parts'
import { JournalBlock } from '../ticket/JournalBlock'
import { BackLink, Dialog, QuoteLinks } from '../ticket/TicketPage'

export const DIALOG_REFRESH_MS = 5_000

/** Any dialog, handed off or not: history, quotes, tickets and the agent journal (what the agent did and why). */
export function DialogPage({ conversationId }: { conversationId: string }) {
  const card = usePolling(() => api.conversation(conversationId), [conversationId], DIALOG_REFRESH_MS)

  if (!card.data) {
    return (
      <Section>
        <BackLink />
        {card.loading ? <Loading /> : <ErrorNote>{card.error}</ErrorNote>}
      </Section>
    )
  }
  const { conversation, messages, quotes, tickets, journal } = card.data
  const slots = slotEntries(journal?.state?.slots ?? conversation.ticket?.slots ?? null)

  return (
    <div className="flex flex-col gap-2 min-w-0">
      <Section>
        <div className="flex items-center gap-3 flex-wrap">
          <BackLink />
          <span className="flex-1" />
          <Freshness updatedAt={card.updatedAt} error={card.error} />
        </div>
        <div className="flex items-start gap-x-3 gap-y-2 flex-wrap">
          <h1 className="text-h2 font-semibold">Диалог <span className="font-mono">{shortId(conversation.conversationId)}</span></h1>
          <div className="flex items-center gap-1.5 flex-wrap pt-1.5"><DialogState c={conversation} /></div>
        </div>
        <p className="text-meta text-fg-2 flex flex-wrap gap-x-4 gap-y-1">
          <span>Начат {formatDateTime(conversation.createdAt)}</span>
          <span>Последнее сообщение {formatDateTime(conversation.lastMessageAt)}</span>
          {conversation.endedAt && <span>Завершён {formatDateTime(conversation.endedAt)}</span>}
        </p>
        {conversation.ticket && isActive(conversation.ticket.status) && (
          <p className="text-meta">
            Ответить клиенту можно в обращении{' '}
            <a href={`#/ticket/${encodeURIComponent(conversation.ticket.ticketId)}`} className="font-mono text-accent hover:underline">
              {conversation.ticket.ticketId}
            </a>.
          </p>
        )}
      </Section>

      <div className="flex flex-col gap-2 lg:grid lg:grid-cols-ticket lg:items-start min-w-0">
        <div className="order-2 lg:order-none flex flex-col gap-2 min-w-0">
          <Section title="Диалог" actions={<span className="text-meta text-fg-3">{messages.length} сообщ.</span>}>
            <Dialog messages={messages} />
          </Section>
        </div>

        <div className="contents lg:flex lg:flex-col lg:gap-2 min-w-0">
          <Section title="Сводка" className="order-1 lg:order-none">
            {slots.length > 0 ? (
              <dl className="grid grid-cols-[auto_minmax(0,1fr)] gap-x-4 gap-y-1.5 text-meta selectable">
                {slots.map(([k, v]) => (
                  <div key={k} className="contents">
                    <dt className="text-fg-3">{slotLabel(k)}</dt>
                    <dd className="text-fg break-words">{v}</dd>
                  </div>
                ))}
              </dl>
            ) : <p className="text-meta text-fg-3">Ассистент ещё ничего не уточнил.</p>}
            <QuoteLinks quotes={quotes} />
            {tickets.length > 0 && (
              <div className="flex flex-col gap-1.5">
                <h3 className="text-meta text-fg-3">Обращения</h3>
                <div className="flex flex-wrap gap-1.5">
                  {tickets.map((t) => (
                    <a key={t.ticketId} href={`#/ticket/${encodeURIComponent(t.ticketId)}`}
                      className="inline-flex items-center gap-2 h-8 px-2.5 rounded-ctl bg-raised hover:bg-raised-hover text-meta">
                      <span className="font-mono">{t.ticketId}</span><span className="text-fg-3">{reasonLabel(t.reason)}</span>
                    </a>
                  ))}
                </div>
              </div>
            )}
          </Section>
          <div className="order-3 lg:order-none min-w-0">
            <JournalBlock journal={journal} />
          </div>
        </div>
      </div>
    </div>
  )
}

/** Who answers the client now: the agent, the manager in an active ticket, or nobody — the dialog is over. */
export function DialogState({ c }: { c: ConversationSummary }) {
  if (c.ticket && isActive(c.ticket.status)) return <StatusBadge status={c.ticket.status} />
  if (c.endedAt) {
    return (
      <Badge>
        <span title={`Без сообщений дольше суток, завершён ${formatDateTime(c.endedAt)}`} className="inline-flex items-center">
          <CircleCheck size={13} className="mr-1 inline" />завершён
        </span>
      </Badge>
    )
  }
  return <Badge><Bot size={13} className="mr-1 inline" />ведёт ассистент</Badge>
}
