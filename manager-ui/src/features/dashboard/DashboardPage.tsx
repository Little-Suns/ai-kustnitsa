import { useRef, type ReactNode } from 'react'
import { Segmented, cx } from '../../ui'
import { api } from '../../api/client'
import type { Metrics, TicketStatus } from '../../api/types'
import { usePolling, useStoredState } from '../../lib/hooks'
import { formatDay, formatInt, formatNumber, formatPercent, plural, reasonLabel, STATUS_LABELS } from '../../lib/format'
import { Empty, ErrorNote, Freshness, Loading, Section } from '../../components/parts'

type Period = 'today' | 'week' | 'month'
const DAYS: Record<Period, number> = { today: 1, week: 7, month: 30 }

const addDays = (date: string, n: number) => {
  const d = new Date(`${date}T12:00:00Z`)
  d.setUTCDate(d.getUTCDate() + n)
  return d.toISOString().slice(0, 10)
}

export function DashboardPage() {
  const [period, setPeriod] = useStoredState<Period>('manager-ui.dashboard.period', 'today')
  // «today» is the gateway's local date (Metrics:UtcOffsetHours), learnt from a request without a period
  const today = useRef<string | null>(null)
  const m = usePolling(async () => {
    if (period === 'today' || !today.current) {
      const r = await api.metrics()
      today.current = r.to
      if (period === 'today') return r
    }
    return api.metrics({ from: addDays(today.current!, -(DAYS[period] - 1)), to: today.current! })
  }, [period], 30_000)

  return (
    <div className="flex flex-col gap-2 min-w-0">
      <Section
        title="Дашборд"
        actions={(
          <div className="flex items-center gap-3 flex-wrap w-full sm:w-auto">
            <Freshness updatedAt={m.updatedAt} error={m.error} />
            <Segmented<Period> label="Период" value={period} onChange={setPeriod} className="w-full sm:w-auto"
              options={[{ id: 'today', label: 'Сегодня' }, { id: 'week', label: '7 дней' }, { id: 'month', label: '30 дней' }]} />
          </div>
        )}
      >
        <ErrorNote>{!m.data && m.error}</ErrorNote>
        {m.loading && !m.data ? <Loading /> : m.data && <Tiles m={m.data} />}
      </Section>
      {m.data && (
        <div className="grid gap-2 md:grid-cols-2 min-w-0">
          <Section title="Причины передачи">
            <Bars items={Object.entries(m.data.handoffReasons).map(([k, v]) => [reasonLabel(k), v])} empty="Передач не было" />
          </Section>
          <Section title="Обращения по статусам">
            <Bars items={Object.entries(m.data.ticketsByStatus).map(([k, v]) => [STATUS_LABELS[k as TicketStatus] ?? k, v])} empty="Обращений нет" />
          </Section>
          {m.data.days.length > 1 && (
            <Section title="По дням" className="md:col-span-2"><Days days={m.data.days} /></Section>
          )}
        </div>
      )}
    </div>
  )
}

function Tiles({ m }: { m: Metrics }) {
  const share = m.withoutHumanShare
  return (
    <div className="grid grid-cols-2 lg:grid-cols-4 gap-2">
      <Tile label="Диалогов с ассистентом" value={formatInt(m.conversations)}
        hint={m.agentTurns != null ? `${formatInt(m.agentTurns)} ${plural(m.agentTurns, 'ответ', 'ответа', 'ответов')} ассистента` : undefined} />
      <Tile label="Без участия человека" value={share == null ? '—' : formatPercent(share)} accent
        hint={`${formatInt(m.closedWithoutHuman)} из ${formatInt(m.ended)} ${plural(m.ended, 'завершённого диалога', 'завершённых диалогов', 'завершённых диалогов')}`} />
      <Tile label="Передано менеджеру" value={formatInt(m.tickets)}
        hint={`${formatInt(m.handedOff)} ${plural(m.handedOff, 'диалог', 'диалога', 'диалогов')}`} />
      <Tile label="КП сформировано" value={m.quotesCreated == null ? '—' : formatInt(m.quotesCreated)} />
      <Tile label="Токены модели" value={m.tokens ? formatCompact(m.tokens.total) : '—'}
        hint={m.tokens ? `вход ${formatCompact(m.tokens.input)} · выход ${formatCompact(m.tokens.output)}` : 'агент недоступен'} />
      <Tile label="Расход на модель" value={m.cost == null ? '—' : formatNumber(m.cost, 2)} hint="в валюте тарифа модели" />
      <Tile label="Сэкономлено часов" value={m.savedHours == null ? '—' : formatNumber(m.savedHours)} accent className="col-span-2"
        hint={`(завершённые диалоги без менеджера × ${formatNumber(m.formula.minutesPerConversation)} мин + КП × ${formatNumber(m.formula.minutesPerQuote)} мин) / 60`} />
    </div>
  )
}

const formatCompact = (n: number) => new Intl.NumberFormat('ru-RU', { notation: 'compact', maximumFractionDigits: 1 }).format(n)

function Tile({ label, value, hint, accent, className }: { label: string; value: ReactNode; hint?: string; accent?: boolean; className?: string }) {
  return (
    <div className={cx('rounded-pop bg-raised p-3 md:p-4 flex flex-col gap-1 min-w-0', className)}>
      <span className="text-meta text-fg-2">{label}</span>
      <span className={cx('text-h2 md:text-h1 font-semibold tabular-nums break-words', accent && 'text-accent')}>{value}</span>
      {hint && <span className="text-micro text-fg-3 break-words">{hint}</span>}
    </div>
  )
}

function Bars({ items, empty }: { items: [string, number][]; empty: string }) {
  const sorted = items.filter(([, v]) => v > 0).sort((a, b) => b[1] - a[1])
  if (sorted.length === 0) return <Empty>{empty}</Empty>
  const max = sorted[0][1]
  const total = sorted.reduce((n, [, v]) => n + v, 0)
  return (
    <ul className="flex flex-col gap-2.5">
      {sorted.map(([label, v]) => (
        <li key={label} className="flex flex-col gap-1">
          <div className="flex items-baseline gap-2 text-ui">
            <span className="flex-1 min-w-0 truncate">{label}</span>
            <span className="tabular-nums font-medium">{v}</span>
            <span className="tabular-nums text-meta text-fg-3 w-11 text-right">{formatPercent(v / total)}</span>
          </div>
          <div className="h-2 rounded-full bg-line-soft overflow-hidden" aria-hidden>
            <div className="h-full rounded-full bg-accent" style={{ width: `${Math.max(4, (v / max) * 100)}%` }} />
          </div>
        </li>
      ))}
    </ul>
  )
}

function Days({ days }: { days: Metrics['days'] }) {
  const max = Math.max(1, ...days.map((d) => d.conversations))
  return (
    <div className="flex flex-col gap-2">
      <div className="flex items-end gap-1 h-40" role="img" aria-label="Диалоги и обращения по дням">
        {days.map((d) => (
          <div key={d.date} className="flex-1 min-w-0 h-full flex flex-col justify-end" title={`${formatDay(d.date)}: ${d.conversations} диалогов, ${d.tickets} обращений`}>
            <div className="w-full rounded-t-xs bg-accent/70 relative" style={{ height: `${(d.conversations / max) * 100}%` }}>
              <div className="absolute bottom-0 inset-x-0 rounded-t-xs bg-warning" style={{ height: d.conversations ? `${(d.tickets / d.conversations) * 100}%` : 0 }} />
            </div>
          </div>
        ))}
      </div>
      <div className="flex justify-between text-micro text-fg-3">
        <span>{formatDay(days[0].date)}</span>
        <span className="flex gap-3">
          <span className="inline-flex items-center gap-1"><span className="w-2.5 h-2.5 rounded-xs bg-accent/70" />диалоги</span>
          <span className="inline-flex items-center gap-1"><span className="w-2.5 h-2.5 rounded-xs bg-warning" />переданы</span>
        </span>
        <span>{formatDay(days[days.length - 1].date)}</span>
      </div>
    </div>
  )
}
