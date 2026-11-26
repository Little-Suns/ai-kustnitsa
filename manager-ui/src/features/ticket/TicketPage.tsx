import { useEffect, useRef, useState, type KeyboardEvent, type SetStateAction } from 'react'
import { ArrowLeft, Bot, CheckCircle2, FileText, Hand, RotateCcw, Send, UserRound } from 'lucide-react'
import { Button, cx } from '../../ui'
import { api } from '../../api/client'
import type { Attachment, Message, Ticket, TicketCard } from '../../api/types'
import { usePolling, useSessionState } from '../../lib/hooks'
import { formatDateTime, formatTime, isActive, reasonLabel, safeHref, shortId, slotEntries, slotLabel } from '../../lib/format'
import { Badge, ErrorNote, Freshness, Loading, Section, StatusBadge, inputClass } from '../../components/parts'
import { useSignature } from '../../app/signature'
import { JournalBlock } from './JournalBlock'

export const CARD_REFRESH_MS = 5_000

export function TicketPage({ ticketId }: { ticketId: string }) {
  const card = usePolling(() => api.ticket(ticketId), [ticketId], CARD_REFRESH_MS)
  // The reply being typed (Return / Close send it as the last message). Kept in sessionStorage per ticket: when the session
  // expires, the login screen replaces the card, and after signing in the half-written reply is still there.
  const [draft, setDraft] = useSessionState(`manager-ui.draft.${ticketId}`, '')
  // After a send only the sent text is cleared: whatever the manager typed meanwhile stays.
  const clearSent = (sent: string) => setDraft((cur) => (cur.trim() === sent ? '' : cur))

  if (!card.data) {
    return (
      <Section>
        <BackLink />
        {card.loading ? <Loading /> : <ErrorNote>{card.error}</ErrorNote>}
      </Section>
    )
  }
  const { ticket, messages, quotes, otherTickets, journal } = card.data
  const slots = slotEntries({ ...(ticket.slots ?? {}), ...(journal?.state?.slots ?? {}) })

  return (
    <div className="flex flex-col gap-2 min-w-0">
      <Header ticket={ticket} card={card.data} updatedAt={card.updatedAt} error={card.error} onChanged={card.reload} draft={draft} clearSent={clearSent} />

      {/* phones: summary, dialog, journal; wide screens: dialog on the left, the rest on the right */}
      <div className="flex flex-col gap-2 lg:grid lg:grid-cols-ticket lg:items-start min-w-0">
        <div className="order-2 lg:order-none flex flex-col gap-2 min-w-0">
          <Section title="Диалог" actions={<span className="text-meta text-fg-3">{messages.length} сообщ.</span>}>
            <Dialog messages={messages} />
            <Composer ticket={ticket} text={draft} setText={setDraft} clearSent={clearSent} onSent={card.reload} />
          </Section>
        </div>

        <div className="contents lg:flex lg:flex-col lg:gap-2 min-w-0">
          <Section title="Сводка ассистента" className="order-1 lg:order-none">
            <p className="text-ui whitespace-pre-wrap break-words selectable">{ticket.summary || '—'}</p>
            {slots.length > 0 && (
              <dl className="grid grid-cols-[auto_minmax(0,1fr)] gap-x-4 gap-y-1.5 text-meta selectable">
                {slots.map(([k, v]) => (
                  <div key={k} className="contents">
                    <dt className="text-fg-3">{slotLabel(k)}</dt>
                    <dd className="text-fg break-words">{v}</dd>
                  </div>
                ))}
              </dl>
            )}
            <QuoteLinks quotes={quotes} />
            {otherTickets.length > 0 && (
              <div className="flex flex-col gap-1.5">
                <h3 className="text-meta text-fg-3">Другие обращения этого диалога</h3>
                <div className="flex flex-wrap gap-1.5">
                  {otherTickets.map((o) => (
                    <a key={o.ticketId} href={`#/ticket/${encodeURIComponent(o.ticketId)}`} className="inline-flex items-center gap-2 h-8 px-2.5 rounded-ctl bg-raised hover:bg-raised-hover text-meta">
                      <span className="font-mono">{o.ticketId}</span><span className="text-fg-3">{reasonLabel(o.reason)}</span>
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

export function BackLink() {
  return (
    <a href="#/queue" className="inline-flex items-center gap-1.5 text-meta text-fg-2 hover:text-fg w-fit">
      <ArrowLeft size={16} />Очередь
    </a>
  )
}

function Header({ ticket, card, updatedAt, error, onChanged, draft, clearSent }: {
  ticket: Ticket; card: TicketCard; updatedAt: Date | null; error: string | null; onChanged: () => Promise<void>
  draft: string; clearSent: (sent: string) => void
}) {
  const [signature] = useSignature()
  const [busy, setBusy] = useState(false)
  const [confirm, setConfirm] = useState<'return' | 'close' | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const active = isActive(ticket.status)

  const act = async (f: () => Promise<unknown>) => {
    setBusy(true); setActionError(null)
    try { await f(); await onChanged() } catch (e) { setActionError(e instanceof Error ? e.message : String(e)) } finally { setBusy(false); setConfirm(null) }
  }

  return (
    <Section>
      <div className="flex items-center gap-3 flex-wrap">
        <BackLink />
        <span className="flex-1" />
        <Freshness updatedAt={updatedAt} error={error} />
      </div>
      <div className="flex items-start gap-x-3 gap-y-2 flex-wrap">
        <h1 className="text-h2 font-semibold font-mono">{ticket.ticketId}</h1>
        <div className="flex items-center gap-1.5 flex-wrap pt-1.5">
          <StatusBadge status={ticket.status} />
          <Badge>{reasonLabel(ticket.reason)}</Badge>
          {ticket.awaitingManager && <Badge tone="warning">ждёт ответа</Badge>}
        </div>
      </div>
      <p className="text-meta text-fg-2 flex flex-wrap gap-x-4 gap-y-1">
        <a href={`#/dialog/${encodeURIComponent(card.ticket.conversationId)}`} className="hover:text-fg underline-offset-2 hover:underline">
          Диалог <span className="font-mono">{shortId(card.ticket.conversationId)}</span>
        </a>
        <span>Передан {formatDateTime(ticket.createdAt)}</span>
        {ticket.takenAt && <span>Взят {formatDateTime(ticket.takenAt)}{ticket.managerName && ` · ${ticket.managerName}`}</span>}
        {ticket.closedAt && <span>{ticket.status === 'closed' ? 'Закрыт' : 'Возвращён'} {formatDateTime(ticket.closedAt)}</span>}
      </p>

      {active && (confirm ? (
        <div className="flex flex-wrap items-center gap-2 rounded-ctl bg-raised p-3" role="group" aria-label="Подтверждение">
          <span className="text-ui flex-1 min-w-48">
            {confirm === 'return' ? 'Вернуть диалог ассистенту? Дальше на сообщения клиента отвечает он.' : 'Закрыть обращение? Дальше на сообщения клиента отвечает ассистент.'}
            {draft.trim() && <span className="block text-meta text-fg-2 mt-1">Текст из поля ответа уйдёт клиенту последним сообщением.</span>}
          </span>
          <Button size="sm" disabled={busy} onClick={() => act(async () => {
            const text = draft.trim() || undefined, name = signature || undefined
            await (confirm === 'return' ? api.returnToAgent(ticket.ticketId, text, name) : api.close(ticket.ticketId, text, name))
            if (text) clearSent(text)
          })}>{confirm === 'return' ? 'Вернуть' : 'Закрыть'}</Button>
          <Button size="sm" variant="secondary" disabled={busy} onClick={() => setConfirm(null)}>Отмена</Button>
        </div>
      ) : (
        <div className="flex flex-wrap gap-2">
          {ticket.status === 'open' && (
            <Button size="sm" disabled={busy} onClick={() => act(() => api.take(ticket.ticketId, signature || undefined))}><Hand size={16} />Взять в работу</Button>
          )}
          <Button size="sm" variant="secondary" disabled={busy} onClick={() => setConfirm('return')}><RotateCcw size={16} />Вернуть ассистенту</Button>
          <Button size="sm" variant="secondary" disabled={busy} onClick={() => setConfirm('close')}><CheckCircle2 size={16} />Закрыть</Button>
        </div>
      ))}
      {!active && <p className="text-meta text-fg-3">Обращение завершено — диалог ведёт ассистент. Если клиент снова попросит человека, появится новое обращение.</p>}
      <ErrorNote>{actionError}</ErrorNote>
    </Section>
  )
}

/** Quotes (PDF) sent to the client in the dialog. */
export function QuoteLinks({ quotes }: { quotes: Attachment[] }) {
  if (quotes.length === 0) return null
  return (
    <div className="flex flex-col gap-1.5">
      <h3 className="text-meta text-fg-3">Коммерческие предложения</h3>
      {quotes.filter((q) => safeHref(q.url)).map((q) => (
        <a key={q.url} href={safeHref(q.url)} target="_blank" rel="noopener noreferrer"
          className="flex items-center gap-2 h-10 px-3 rounded-ctl bg-raised hover:bg-raised-hover text-ui text-accent min-w-0">
          <FileText size={16} className="shrink-0" /><span className="truncate">{q.name}</span>
          <span className="ml-auto text-micro text-fg-3 shrink-0">PDF</span>
        </a>
      ))}
    </div>
  )
}

const ROLE_LABEL = { user: 'Клиент', assistant: 'Ассистент', manager: 'Менеджер' } as const

export function Dialog({ messages }: { messages: Message[] }) {
  const box = useRef<HTMLDivElement>(null)
  const last = messages[messages.length - 1]?.id
  // follow new messages (initial load and polling) — the newest is what the manager needs
  useEffect(() => { box.current?.scrollTo({ top: box.current.scrollHeight }) }, [last])

  if (messages.length === 0) return <p className="text-fg-3 text-ui">Сообщений нет.</p>
  return (
    <div ref={box} className="flex flex-col gap-3 max-h-[60vh] lg:max-h-[calc(100dvh-22rem)] min-h-40 overflow-y-auto overflow-x-hidden -mx-2 px-2 selectable" aria-live="polite">
      {messages.map((m) => {
        const mine = m.role !== 'user'
        const who = m.role === 'manager' ? (m.author?.name || ROLE_LABEL.manager) : ROLE_LABEL[m.role] ?? m.role
        return (
          <div key={m.id} className={cx('flex flex-col max-w-[88%] min-w-0', mine ? 'self-end items-end' : 'self-start items-start')}>
            <span className="text-micro text-fg-3 flex items-center gap-1.5 mb-1">
              {m.role === 'user' ? <UserRound size={13} /> : m.role === 'assistant' ? <Bot size={13} /> : <Hand size={13} />}
              <span className={cx(m.role === 'manager' && 'text-accent')}>{who}{m.role === 'manager' && m.author?.name && ' · менеджер'}</span>
              <time dateTime={m.createdAt} title={formatDateTime(m.createdAt)}>{formatTime(m.createdAt)}</time>
            </span>
            <div className={cx('rounded-pop px-3.5 py-2.5 text-ui whitespace-pre-wrap break-words max-w-full',
              m.role === 'user' ? 'bg-raised' : m.role === 'manager' ? 'bg-bubble text-fg' : 'bg-control border border-line')}>
              {m.text}
            </div>
            {(m.attachments?.length ?? 0) > 0 && (
              <div className="flex flex-col gap-1 mt-1.5 items-end">
                {m.attachments!.filter((a) => safeHref(a.url)).map((a) => (
                  <a key={a.url} href={safeHref(a.url)} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1.5 text-meta text-accent hover:underline max-w-full">
                    <FileText size={14} className="shrink-0" /><span className="truncate">{a.name}</span>
                  </a>
                ))}
              </div>
            )}
            {(m.buttons?.length ?? 0) > 0 && (
              <div className="flex flex-wrap gap-1 mt-1.5 justify-end" aria-label="Кнопки, показанные клиенту">
                {m.buttons!.map((b, i) => <span key={i} className="h-7 px-2.5 rounded-full border border-line text-micro text-fg-2 inline-flex items-center">{b.label}</span>)}
              </div>
            )}
          </div>
        )
      })}
    </div>
  )
}

function Composer({ ticket, text, setText, clearSent, onSent }: {
  ticket: Ticket; text: string; setText: (v: SetStateAction<string>) => void; clearSent: (sent: string) => void; onSent: () => Promise<void>
}) {
  const [signature, setSignature] = useSignature()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const active = isActive(ticket.status)

  const send = async () => {
    const t = text.trim()
    if (!t || busy) return
    setBusy(true); setError(null)
    try {
      await api.reply(ticket.ticketId, t, signature.trim() || undefined)
      clearSent(t)
      await onSent()
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setBusy(false)
    }
  }
  const onKey = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); void send() }
  }

  if (!active) return null
  return (
    <div className="flex flex-col gap-2 border-t border-line pt-3">
      <label htmlFor="reply-text" className="text-meta text-fg-2">Ответ клиенту — придёт в чат на сайте</label>
      <textarea
        id="reply-text" value={text} onChange={(e) => setText(e.target.value)} onKeyDown={onKey} rows={3} maxLength={4000}
        placeholder="Например: цена на 500 пользователей — 380 000 ₽, пришлю КП сегодня."
        className={cx(inputClass, 'py-2.5 resize-y min-h-24 w-full')}
      />
      <div className="flex flex-wrap items-center gap-2">
        <label className="flex items-center gap-2 text-meta text-fg-2 flex-1 min-w-0">
          <span className="shrink-0">Подпись</span>
          <input value={signature} onChange={(e) => setSignature(e.target.value)} placeholder="Менеджер" maxLength={60}
            className={cx(inputClass, 'h-9 min-w-0 w-full sm:w-48 flex-1 sm:flex-none')} />
        </label>
        <Button disabled={busy || !text.trim()} onClick={() => void send()} className="disabled:opacity-50 w-full sm:w-auto">
          <Send size={16} />{busy ? 'Отправляем…' : 'Отправить'}
        </Button>
      </div>
      <p className="text-micro text-fg-3 hidden md:block">Ctrl+Enter — отправить</p>
      <ErrorNote>{error}</ErrorNote>
    </div>
  )
}
