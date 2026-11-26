import { ChevronDown, ExternalLink } from 'lucide-react'
import { cx } from '../../ui'
import type { Journal, JournalTurn, ToolCall } from '../../api/types'
import { formatInt, formatNumber, formatTime, plural, prettyJson, safeHref } from '../../lib/format'
import { Badge } from '../../components/parts'

const OUTCOME: Record<string, string> = {
  answered: 'ответ', handoff: 'передача', timeout: 'таймаут', aborted: 'прерван', error: 'ошибка', in_progress: 'идёт',
}
const PRICE_CHECK: Record<string, string> = { regenerated: 'цена перегенерирована', stripped: 'цена убрана' }

/** Agent journal (turns, tool calls with inputs and outputs, sources, tokens): collapsed, for the cases the summary is not enough. */
export function JournalBlock({ journal }: { journal: Journal | null }) {
  if (!journal) {
    return (
      <section className="rounded-island bg-island p-4 md:p-5">
        <h2 className="text-title font-medium">Журнал ассистента</h2>
        <p className="text-meta text-fg-3 mt-2">Агент недоступен — журнал не загружен.</p>
      </section>
    )
  }
  const calls = journal.turns.reduce((n, t) => n + (t.toolCalls?.length ?? 0), 0)
  const sources = [...new Set(journal.turns.flatMap((t) => t.sources ?? []))]
  return (
    <details className="group rounded-island bg-island min-w-0">
      <summary className="list-none cursor-pointer p-4 md:p-5 flex items-center gap-3 rounded-island hover:bg-raised-hover/40 [&::-webkit-details-marker]:hidden">
        <span className="flex-1 min-w-0">
          <span className="block text-title font-medium">Журнал ассистента</span>
          <span className="block text-meta text-fg-2 mt-0.5">
            {journal.turns.length} {plural(journal.turns.length, 'ход', 'хода', 'ходов')} · {calls} {plural(calls, 'вызов', 'вызова', 'вызовов')} инструментов
            {journal.totalTokens != null && <> · {formatInt(journal.totalTokens)} токенов</>}
            {journal.cost != null && <> · {formatNumber(journal.cost, 4)}</>}
          </span>
        </span>
        <ChevronDown size={20} className="text-fg-2 transition-transform group-open:rotate-180 shrink-0" />
      </summary>
      <div className="px-4 md:px-5 pb-5 flex flex-col gap-4 selectable">
        {sources.length > 0 && (
          <div className="flex flex-col gap-1">
            <h3 className="text-meta text-fg-3">Источники ответов</h3>
            <Sources urls={sources} />
          </div>
        )}
        <ol className="flex flex-col gap-3">
          {journal.turns.map((t, i) => <Turn key={t.turnId} turn={t} n={i + 1} />)}
        </ol>
      </div>
    </details>
  )
}

function Sources({ urls }: { urls: string[] }) {
  return (
    <ul className="flex flex-col gap-0.5">
      {urls.map((u) => {
        const href = safeHref(u)
        return (
          <li key={u} className="min-w-0">
            {href ? (
              <a href={href} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1.5 text-meta text-accent hover:underline max-w-full">
                <ExternalLink size={13} className="shrink-0" /><span className="truncate">{u.replace(/^https?:\/\//, '')}</span>
              </a>
            ) : <span className="text-meta text-fg-2 break-all">{u}</span>}
          </li>
        )
      })}
    </ul>
  )
}

function Turn({ turn, n }: { turn: JournalTurn; n: number }) {
  return (
    <li className="rounded-pop bg-raised p-3 flex flex-col gap-2 min-w-0">
      <div className="flex items-center gap-2 flex-wrap text-meta">
        <span className="text-fg-3">Ход {n} · {formatTime(turn.createdAt)}</span>
        {turn.outcome && <Badge tone={turn.outcome === 'handoff' ? 'warning' : turn.outcome === 'error' || turn.outcome === 'timeout' ? 'danger' : 'neutral'}>{OUTCOME[turn.outcome] ?? turn.outcome}</Badge>}
        {turn.priceCheck && turn.priceCheck !== 'ok' && <Badge tone="warning">{PRICE_CHECK[turn.priceCheck] ?? `цена: ${turn.priceCheck}`}</Badge>}
      </div>
      {turn.userText && <p className="text-ui break-words"><span className="text-fg-3">Клиент: </span>{turn.userText}</p>}
      <p className="text-micro text-fg-3 break-words">
        {[
          turn.model,
          turn.totalTokens != null && `${formatInt(turn.totalTokens)} токенов (${formatInt(turn.inputTokens ?? 0)} / ${formatInt(turn.outputTokens ?? 0)})`,
          turn.cost != null && `стоимость ${formatNumber(turn.cost, 4)}`,
          turn.modelCalls != null && `${turn.modelCalls} ${plural(turn.modelCalls, 'запрос', 'запроса', 'запросов')} к модели`,
          turn.durationMs != null && `${formatNumber(turn.durationMs / 1000)} с`,
        ].filter(Boolean).join(' · ')}
      </p>
      {turn.error && <p className="text-meta text-danger break-words">{turn.error}</p>}
      {(turn.toolCalls?.length ?? 0) > 0 && (
        <ul className="flex flex-col gap-1">
          {turn.toolCalls!.map((c, i) => <Call key={i} call={c} />)}
        </ul>
      )}
      {(turn.sources?.length ?? 0) > 0 && <Sources urls={turn.sources!} />}
    </li>
  )
}

function Call({ call }: { call: ToolCall }) {
  const ok = call.status === 'ok'
  return (
    <li className="min-w-0">
      <details className="group/call rounded-ctl bg-control border border-line min-w-0">
        <summary className="list-none cursor-pointer px-3 h-9 flex items-center gap-2 text-meta [&::-webkit-details-marker]:hidden">
          <span className={cx('w-1.5 h-1.5 rounded-full shrink-0', ok ? 'bg-success' : 'bg-danger')} aria-hidden />
          <span className="font-mono text-fg truncate">{call.tool}</span>
          {!ok && <span className="text-danger">{call.status}</span>}
          <span className="flex-1" />
          {call.durationMs != null && <span className="text-fg-3 shrink-0">{call.durationMs} мс</span>}
          <ChevronDown size={16} className="text-fg-3 transition-transform group-open/call:rotate-180 shrink-0" />
        </summary>
        <div className="px-3 pb-3 flex flex-col gap-2">
          <Code title="Вход" text={prettyJson(call.input)} />
          {call.output != null && <Code title="Ответ" text={prettyJson(call.output)} />}
        </div>
      </details>
    </li>
  )
}

function Code({ title, text }: { title: string; text: string }) {
  return (
    <div className="min-w-0">
      <div className="text-micro text-fg-3 mb-1">{title}</div>
      <pre className="font-mono text-micro text-fg-2 bg-island rounded-xs p-2 max-h-72 overflow-auto whitespace-pre-wrap break-words">{text}</pre>
    </div>
  )
}
