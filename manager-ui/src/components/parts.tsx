import type { ReactNode } from 'react'
import { cx } from '../ui'
import type { TicketStatus } from '../api/types'
import { STATUS_LABELS, STATUS_TONE, type Tone } from '../lib/format'

// Small building blocks of the cabinet (after slidzy/app admin/src/ui/parts.tsx).

export function ErrorNote({ children, className }: { children: ReactNode; className?: string }) {
  if (!children) return null
  return <p role="alert" className={cx('text-ui text-danger', className)}>{children}</p>
}

export function Loading({ what = 'Загрузка…' }: { what?: string }) {
  return <p role="status" className="text-ui text-fg-3 py-4">{what}</p>
}

export function Empty({ children }: { children: ReactNode }) {
  return <p className="text-ui text-fg-3 py-6 text-center">{children}</p>
}

const TONE: Record<Tone, string> = {
  neutral: 'text-fg-2',
  accent: 'text-accent',
  success: 'text-success',
  warning: 'text-warning',
  danger: 'text-danger',
}

export function Badge({ tone = 'neutral', children, className }: { tone?: Tone; children: ReactNode; className?: string }) {
  return (
    <span className={cx('inline-flex items-center gap-1.5 h-6 px-2 rounded-xs text-micro bg-raised whitespace-nowrap', TONE[tone], className)}>
      {children}
    </span>
  )
}

export function StatusBadge({ status }: { status: TicketStatus }) {
  return (
    <Badge tone={STATUS_TONE[status]}>
      <span aria-hidden className="w-1.5 h-1.5 rounded-full bg-current" />
      {STATUS_LABELS[status] ?? status}
    </Badge>
  )
}

export function Section({ title, actions, children, className }: { title?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string }) {
  return (
    <section className={cx('rounded-island bg-island p-4 md:p-5 flex flex-col gap-3 min-w-0', className)}>
      {(title || actions) && (
        <div className="flex items-center gap-3 flex-wrap">
          {title && <h2 className="text-title font-medium flex-1 min-w-0">{title}</h2>}
          {actions}
        </div>
      )}
      {children}
    </section>
  )
}

export const inputClass =
  'px-3 rounded-ctl bg-control border border-control-border text-ui text-fg placeholder:text-fg-3 outline-none hover:bg-hover focus:border-accent focus:ring-1 focus:ring-accent'

/** «обновлено 12:04:31» + a spinner-ish dot while the last refresh failed. */
export function Freshness({ updatedAt, error }: { updatedAt: Date | null; error: string | null }) {
  if (error && updatedAt) return <span className="text-micro text-warning" role="status">нет связи, данные на {updatedAt.toLocaleTimeString('ru-RU')}</span>
  if (!updatedAt) return null
  return <span className="hidden sm:inline text-micro text-fg-3">обновлено {updatedAt.toLocaleTimeString('ru-RU')}</span>
}
