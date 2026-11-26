import type { ComponentProps } from 'react'
import { cx } from './cx'

/**
 * Rounded-full chip: a filter toggle (aria-pressed), or a tab when `role="tab"` is passed. `filled` gives it its own
 * outlined raised surface (chips floating over the canvas), `accent` tints the label (contextual tabs).
 */
export function Chip({ active, filled, accent, className, ...p }: ComponentProps<'button'> & { active: boolean; filled?: boolean; accent?: boolean }) {
  return (
    <button
      type="button" aria-pressed={p.role ? undefined : active} {...p}
      className={cx(
        'h-11 md:h-10 px-5 shrink-0 whitespace-nowrap rounded-full text-ui transition-colors',
        active ? 'bg-hover text-fg' : cx(filled ? 'bg-raised border border-line-strong shadow-sm hover:bg-raised-hover' : 'hover:bg-island', accent ? 'text-accent' : filled ? 'text-fg' : 'text-fg-2'),
        className,
      )}
    />
  )
}
