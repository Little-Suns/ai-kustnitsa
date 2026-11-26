import { useState } from 'react'
import { AlertTriangle, BookOpen, Check, EyeOff, RefreshCw, RotateCcw, X } from 'lucide-react'
import { Button, Chip } from '../../ui'
import { api } from '../../api/client'
import type { KbArticle, KbReview } from '../../api/types'
import { useNow, usePolling, useStoredState } from '../../lib/hooks'
import { formatAgo, formatDateTime, plural, safeHref, shortId } from '../../lib/format'
import { Badge, Empty, ErrorNote, Freshness, Loading, Section } from '../../components/parts'
import { useSignature } from '../../app/signature'

const TABS = [
  { id: 'active', title: 'Статьи' },
  { id: 'reviews', title: 'На проверку' },
  { id: 'hidden', title: 'Скрытые' },
] as const
type Tab = (typeof TABS)[number]['id']

export const KB_REFRESH_MS = 15_000

/**
 * «База знаний»: answers the assistant learned from resolved dialogs (a ticket closed by a manager, a dialog that ended
 * with a quote or the client's thanks). Rollback = hide (the article leaves the search at once); answers that contradict
 * the base wait here for the manager's decision.
 */
export function KbPage() {
  const [tab, setTab] = useStoredState<Tab>('manager-ui.kb.tab', 'active')
  const status = usePolling(() => api.kbStatus(), [], KB_REFRESH_MS)
  const list = usePolling<KbArticle[] | KbReview[]>(
    () => (tab === 'reviews' ? api.kbReviews('pending') : api.kbArticles(tab)),
    [tab],
    KB_REFRESH_MS,
  )
  const counts = status.data?.counts
  const countOf = (t: Tab) => (counts ? (t === 'active' ? counts.activeArticles : t === 'hidden' ? counts.hiddenArticles : counts.pendingReviews) : undefined)
  const reload = () => { void list.reload(); void status.reload() }

  return (
    <Section
      title="База знаний"
      actions={(
        <div className="flex items-center gap-2">
          <Freshness updatedAt={list.updatedAt} error={list.error} />
          <button onClick={reload} aria-label="Обновить" title="Обновить"
            className="w-9 h-9 rounded-full flex items-center justify-center text-fg-2 hover:bg-hover"><RefreshCw size={16} /></button>
        </div>
      )}
    >
      <p className="text-meta text-fg-2 max-w-prose">
        Ответы из решённых обращений и диалогов попадают в базу автоматически: модель обобщает их без данных клиента, цен
        и сроков, ассистент сразу находит их в поиске. Неудачную статью можно скрыть; ответы, которые противоречат базе,
        ждут решения во вкладке «На проверку».
      </p>
      {status.data && !status.data.enabled && (
        <p role="status" className="text-meta text-warning flex items-start gap-2">
          <AlertTriangle size={16} className="shrink-0 mt-0.5" />
          Пополнение выключено: {status.data.disabledReason ?? 'не настроена модель'}.
        </p>
      )}

      <div role="tablist" aria-label="Раздел базы знаний" className="flex gap-1 overflow-x-auto no-scrollbar -mx-1 px-1">
        {TABS.map((t) => (
          <Chip key={t.id} role="tab" aria-selected={tab === t.id} active={tab === t.id} onClick={() => setTab(t.id)} className="px-4">
            {t.title}{countOf(t.id) !== undefined && <span className={t.id === 'reviews' && countOf(t.id)! > 0 ? 'ml-1.5 text-warning' : 'ml-1.5 text-fg-3'}>{countOf(t.id)}</span>}
          </Chip>
        ))}
      </div>

      <ErrorNote>{!list.data && list.error}</ErrorNote>
      {list.loading && !list.data ? <Loading /> : tab === 'reviews' ? (
        <Reviews items={(list.data ?? []) as KbReview[]} onChanged={reload} />
      ) : (
        <Articles items={(list.data ?? []) as KbArticle[]} hidden={tab === 'hidden'} onChanged={reload} />
      )}
    </Section>
  )
}

function Articles({ items, hidden, onChanged }: { items: KbArticle[]; hidden: boolean; onChanged: () => void }) {
  const now = useNow(30_000)
  if (items.length === 0) {
    return <Empty>{hidden ? 'Скрытых статей нет.' : 'Пока нет статей из диалогов — они появятся после закрытых обращений.'}</Empty>
  }
  return (
    <ul className="flex flex-col divide-y divide-line-soft">
      {items.map((a) => <ArticleRow key={a.id} a={a} now={now} onChanged={onChanged} />)}
    </ul>
  )
}

function ArticleRow({ a, now, onChanged }: { a: KbArticle; now: number; onChanged: () => void }) {
  const [signature] = useSignature()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const act = async (f: () => Promise<unknown>) => {
    setBusy(true); setError(null)
    try { await f(); onChanged() } catch (e) { setError(e instanceof Error ? e.message : String(e)) } finally { setBusy(false) }
  }
  return (
    <li className="py-3 flex flex-col gap-2 min-w-0">
      <div className="flex items-start gap-3 flex-wrap">
        <div className="flex-1 min-w-0">
          <p className="font-medium text-fg break-words flex items-start gap-2"><BookOpen size={16} className="shrink-0 mt-0.5 text-fg-3" />{a.question}</p>
          <p className="text-ui text-fg-2 mt-1 break-words whitespace-pre-line">{a.answer}</p>
        </div>
        {a.status === 'active' ? (
          <Button variant="secondary" size="sm" disabled={busy} onClick={() => void act(() => api.kbHide(a.id, signature || undefined))}>
            <EyeOff size={16} />Скрыть
          </Button>
        ) : (
          <Button variant="secondary" size="sm" disabled={busy} onClick={() => void act(() => api.kbRestore(a.id))}>
            <RotateCcw size={16} />Вернуть
          </Button>
        )}
      </div>
      <div className="flex items-center gap-2 flex-wrap text-micro text-fg-3">
        <Badge tone="accent">авто</Badge>
        <SourceLink kind={a.sourceKind} ref_={a.sourceRef} />
        {a.mergedCount > 1 && <span>· подтверждено в {a.mergedCount} {plural(a.mergedCount, 'диалоге', 'диалогах', 'диалогах')}</span>}
        <span>· <time dateTime={a.updatedAt} title={formatDateTime(a.updatedAt)}>{formatAgo(a.updatedAt, now)}</time></span>
        {a.status === 'hidden' && a.hiddenBy && <span>· скрыл(а) {a.hiddenBy}</span>}
      </div>
      <ErrorNote>{error}</ErrorNote>
    </li>
  )
}

function Reviews({ items, onChanged }: { items: KbReview[]; onChanged: () => void }) {
  const now = useNow(30_000)
  if (items.length === 0) return <Empty>Противоречий нет — проверять нечего.</Empty>
  return (
    <ul className="flex flex-col divide-y divide-line-soft">
      {items.map((r) => <ReviewRow key={r.id} r={r} now={now} onChanged={onChanged} />)}
    </ul>
  )
}

function ReviewRow({ r, now, onChanged }: { r: KbReview; now: number; onChanged: () => void }) {
  const [signature] = useSignature()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const act = async (f: () => Promise<unknown>) => {
    setBusy(true); setError(null)
    try { await f(); onChanged() } catch (e) { setError(e instanceof Error ? e.message : String(e)) } finally { setBusy(false) }
  }
  const conflictLink = /^https?:\/\//.test(r.conflictUrl) ? safeHref(r.conflictUrl) : undefined // kb:// ids stay text
  return (
    <li className="py-3 flex flex-col gap-3 min-w-0">
      <div className="grid gap-2 md:grid-cols-2 min-w-0">
        <div className="rounded-ctl bg-raised p-3 min-w-0">
          <p className="text-micro text-fg-3 mb-1">Новый ответ · <SourceLink kind={r.sourceKind} ref_={r.sourceRef} /></p>
          <p className="font-medium text-fg break-words">{r.question}</p>
          <p className="text-ui text-fg-2 mt-1 break-words whitespace-pre-line">{r.answer}</p>
        </div>
        <div className="rounded-ctl border border-line p-3 min-w-0">
          <p className="text-micro text-fg-3 mb-1 truncate">
            Сейчас в базе · {conflictLink
              ? <a href={conflictLink} target="_blank" rel="noopener noreferrer" className="text-accent hover:underline">{r.conflictTitle}</a>
              : r.conflictTitle}
          </p>
          <p className="text-ui text-fg-2 break-words whitespace-pre-line line-clamp-6">{r.conflictText}</p>
        </div>
      </div>
      {r.reason && <p className="text-meta text-warning break-words">Почему противоречие: {r.reason}</p>}
      <div className="flex items-center gap-2 flex-wrap">
        <Button size="sm" disabled={busy} onClick={() => void act(() => api.kbAccept(r.id, signature || undefined))}>
          <Check size={16} />Принять новый ответ
        </Button>
        <Button variant="secondary" size="sm" disabled={busy} onClick={() => void act(() => api.kbReject(r.id, signature || undefined))}>
          <X size={16} />Отклонить
        </Button>
        <span className="flex-1" />
        <time dateTime={r.createdAt} title={formatDateTime(r.createdAt)} className="text-micro text-fg-3">{formatAgo(r.createdAt, now)}</time>
      </div>
      <ErrorNote>{error}</ErrorNote>
    </li>
  )
}

/** «обращение H-0001» → the ticket card; a dialog without a ticket has no card, its id is shown. */
function SourceLink({ kind, ref_ }: { kind: string; ref_: string }) {
  return kind === 'ticket'
    ? <a href={`#/ticket/${encodeURIComponent(ref_)}`} className="text-accent hover:underline">обращение {ref_}</a>
    : <span title={ref_}>диалог {shortId(ref_)}</span>
}
