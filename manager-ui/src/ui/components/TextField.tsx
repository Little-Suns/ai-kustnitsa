import type { ReactNode } from 'react'
import { cx } from './cx'

export function TextField({ value, onChange, placeholder, className, mono, icon, invalid, type, label, autoComplete, name, autoFocus, right, hoverFill = true, id, describedBy }: {
  value: string; onChange: (v: string) => void; placeholder?: string; className?: string; mono?: boolean; icon?: ReactNode
  /** validation failed: danger border (the message is the caller's) */
  invalid?: boolean
  type?: 'text' | 'email' | 'search' | 'password'
  /** accessible name when there is no visible <label> around the field */
  label?: string
  autoComplete?: string; name?: string; autoFocus?: boolean
  /** trailing slot inside the field (e.g. a show-password toggle) */
  right?: ReactNode
  /** false: the field keeps its fill on hover (focus still shows the ring) */
  hoverFill?: boolean
  /** id of the <input>, for an outer <label htmlFor> */
  id?: string
  /** id of the element that describes the field (e.g. its error message) */
  describedBy?: string
}) {
  return (
    <label className={cx(
      'h-11 md:h-10 px-4 rounded-ctl bg-control border focus-within:ring-1 flex items-center gap-2.5 text-fg-2',
      hoverFill && 'hover:bg-hover',
      invalid ? 'border-danger focus-within:border-danger focus-within:ring-danger' : 'border-control-border focus-within:border-accent focus-within:ring-accent',
      className,
    )}>
      {icon}
      <input
        value={value}
        type={type}
        id={id}
        name={name}
        autoComplete={autoComplete}
        autoFocus={autoFocus}
        aria-label={label}
        aria-invalid={invalid || undefined}
        aria-describedby={describedBy}
        onChange={(e) => onChange(e.target.value)}
        placeholder={placeholder}
        className={cx('flex-1 min-w-0 bg-transparent outline-none focus-visible:outline-none text-ui text-fg placeholder:text-fg-3', mono && 'font-mono')}
      />
      {right}
    </label>
  )
}
