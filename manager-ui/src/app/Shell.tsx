import { useEffect, type ReactNode } from 'react'
import { BarChart3, BookOpen, Headset, Inbox, LogOut } from 'lucide-react'
import { Button, cx } from '../ui'
import { api } from '../api/client'
import { useHashRoute, usePolling } from '../lib/hooks'
import { QueuePage } from '../features/queue/QueuePage'
import { TicketPage } from '../features/ticket/TicketPage'
import { DialogPage } from '../features/dialog/DialogPage'
import { DashboardPage } from '../features/dashboard/DashboardPage'
import { KbPage } from '../features/kb/KbPage'
import { ThemeSwitch } from './ThemeSwitch'
import { useSignature } from './signature'

type Section = 'queue' | 'kb' | 'dashboard'
const SECTIONS: { id: Section; title: string; icon: ReactNode }[] = [
  { id: 'queue', title: 'Очередь', icon: <Inbox size={18} /> },
  { id: 'kb', title: 'База знаний', icon: <BookOpen size={18} /> },
  { id: 'dashboard', title: 'Дашборд', icon: <BarChart3 size={18} /> },
]

/** Layout after slidzy/app admin (Shell.tsx): islands on the shell surface; a side nav on desktop, tabs at the bottom on phones. */
export function Shell({ onSignedOut }: { onSignedOut: () => void }) {
  const [page, ...rest] = useHashRoute()
  const section: Section = page === 'dashboard' ? 'dashboard' : page === 'kb' ? 'kb' : 'queue'
  const ticketId = page === 'ticket' ? rest[0] : undefined
  const conversationId = page === 'dialog' ? rest[0] : undefined
  const [signature] = useSignature()

  // New tickets counter for the nav and the tab title: the manager sees a new handoff from any screen.
  const counts = usePolling(() => api.tickets({ status: 'open', limit: 1 }), [], 10_000)
  const open = counts.data?.counts.open ?? 0
  useEffect(() => { document.title = open ? `(${open}) Кабинет менеджера` : 'Кабинет менеджера' }, [open])
  // Answers that contradict the knowledge base wait for the manager: shown next to «База знаний».
  const kb = usePolling(() => api.kbStatus(), [], 30_000)
  const pill = (id: Section) => (id === 'queue' ? open : id === 'kb' ? kb.data?.counts.pendingReviews ?? 0 : 0)

  const leave = async () => {
    try { await api.logout() } catch { /* the cookie expires anyway */ }
    onSignedOut()
  }

  const body = ticketId ? <TicketPage key={ticketId} ticketId={ticketId} />
    : conversationId ? <DialogPage key={conversationId} conversationId={conversationId} />
    : section === 'dashboard' ? <DashboardPage /> : section === 'kb' ? <KbPage /> : <QueuePage />

  return (
    <div className="h-dvh flex flex-col md:flex-row md:gap-2 md:p-2 bg-shell text-fg font-sans text-ui">
      <nav aria-label="Разделы" className="hidden md:flex w-64 shrink-0 rounded-island bg-island p-3 flex-col gap-1 overflow-y-auto">
        <Brand />
        {SECTIONS.map((s) => (
          <a key={s.id} href={`#/${s.id}`} aria-current={s.id === section ? 'page' : undefined}
            className={cx('h-10 px-3 rounded-ctl flex items-center gap-2.5 transition-colors', s.id === section ? 'bg-selected text-strong' : 'text-fg-2 hover:bg-hover hover:text-fg')}>
            {s.icon}<span className="flex-1">{s.title}</span>
            {pill(s.id) > 0 && <CountPill n={pill(s.id)} />}
          </a>
        ))}
        <div className="flex-1" />
        <div className="flex flex-col gap-3 px-1 pt-3">
          <ThemeSwitch />
          <div className="flex items-center gap-2 px-2 min-w-0">
            <span className="flex-1 min-w-0 truncate text-meta text-fg-2" title="Подпись в чате">{signature || 'Менеджер'}</span>
            <Button variant="quiet" size="sm" className="px-3" onClick={leave} aria-label="Выйти"><LogOut size={16} />Выйти</Button>
          </div>
        </div>
      </nav>

      <header className="md:hidden h-14 shrink-0 bg-island px-3 flex items-center gap-2 safe-t border-b border-line">
        <Brand compact />
        <div className="flex-1" />
        <ThemeSwitch className="h-10" />
        <button onClick={leave} aria-label="Выйти" className="w-10 h-10 rounded-full flex items-center justify-center text-fg-2 hover:bg-hover"><LogOut size={18} /></button>
      </header>

      <main className="flex-1 min-h-0 min-w-0 overflow-y-auto overflow-x-hidden p-2 md:p-0 flex flex-col gap-2">
        {body}
      </main>

      <nav aria-label="Разделы" className="md:hidden shrink-0 bg-island border-t border-line flex safe-b-sheet">
        {SECTIONS.map((s) => (
          <a key={s.id} href={`#/${s.id}`} aria-current={s.id === section ? 'page' : undefined}
            className={cx('flex-1 h-14 flex flex-col items-center justify-center gap-0.5 text-micro', s.id === section ? 'text-accent' : 'text-fg-2')}>
            <span className="relative">{s.icon}{pill(s.id) > 0 && <span className="absolute -top-1.5 left-3"><CountPill n={pill(s.id)} /></span>}</span>
            {s.title}
          </a>
        ))}
      </nav>
    </div>
  )
}

function Brand({ compact }: { compact?: boolean }) {
  return (
    <a href="#/queue" className={cx('flex items-center gap-2.5 min-w-0', !compact && 'px-2 py-2 mb-2')}>
      <span className="w-9 h-9 rounded-full bg-accent text-on-accent flex items-center justify-center shrink-0"><Headset size={18} /></span>
      <span className="flex flex-col min-w-0 leading-tight">
        <span className="font-semibold truncate">{compact ? 'Кабинет' : 'Кабинет менеджера'}</span>
        {!compact && <span className="text-micro text-fg-3 truncate">ИИ-консультант Softline</span>}
      </span>
    </a>
  )
}

function CountPill({ n }: { n: number }) {
  return <span className="min-w-5 h-5 px-1.5 rounded-full bg-warning text-on-accent text-micro font-semibold flex items-center justify-center" aria-label={`новых: ${n}`}>{n}</span>
}
