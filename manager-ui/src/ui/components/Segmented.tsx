import type { ReactNode } from 'react'
import { cx } from './cx'

export function Segmented<T extends string>({
  value, onChange, options, className, iconOnly, label,
}: {
  value: T; onChange: (v: T) => void
  /** `title` names an icon-only option (tooltip + aria-label) */
  options: { id: T; label: ReactNode; title?: string }[]
  className?: string
  /** square icon buttons, group sized to its content */
  iconOnly?: boolean
  /** accessible name of the group */
  label?: string
}) {
  return (
    <div
      role="group" aria-label={label}
      className={cx(!/h-\d/.test(className ?? '') && 'h-11 md:h-10', 'bg-control p-0.5 rounded-ctl flex gap-0.5 border border-line', iconOnly && 'w-fit', className)}
    >
      {options.map((o) => (
        <button
          key={o.id}
          onClick={() => onChange(o.id)}
          title={o.title} aria-label={o.title} aria-pressed={value === o.id}
          className={cx(
            'rounded-ctl text-ui font-medium transition-colors whitespace-nowrap inline-flex items-center justify-center gap-2.5',
            iconOnly ? 'w-11 md:w-10' : 'flex-1 px-4',
            value === o.id ? 'bg-hover text-strong shadow-sm' : 'text-fg-2 hover:bg-line-soft hover:text-fg',
          )}
        >
          {o.label}
        </button>
      ))}
    </div>
  )
}
