import type { ComponentProps } from 'react'
import { cx } from './cx'

/** plain: shape and size only, the caller adds the colours (e.g. a disabled "current plan") */
export type ButtonVariant = 'accent' | 'secondary' | 'quiet' | 'success' | 'plain'
/** md: the default (44px on phones, 40px from md) | sm: dense desktop toolbars (36px) | lg: full-width phone CTA (48px) */
export type ButtonSize = 'sm' | 'md' | 'lg'

const VARIANT: Record<ButtonVariant, string> = {
  accent: 'bg-accent hover:bg-accent-hover active:bg-accent-hover text-on-accent font-medium',
  secondary: 'bg-control border border-control-border hover:bg-hover text-fg',
  quiet: 'text-accent hover:bg-hover',
  success: 'border border-success/40 text-success hover:bg-hover',
  plain: '',
}
const SIZE: Record<ButtonSize, string> = {
  sm: 'h-9 px-4 text-ui',
  md: 'h-11 md:h-10 px-5 text-ui',
  lg: 'h-12 px-6 text-body',
}

/** Classes of the shared button (for elements that cannot be a <Button>, e.g. a Popover trigger with its own props). */
export const buttonClass = (variant: ButtonVariant = 'accent', size: ButtonSize = 'md', className?: string) =>
  cx('rounded-full inline-flex items-center justify-center gap-2 whitespace-nowrap transition-colors', VARIANT[variant], SIZE[size], className)

/** The one text button: accent (main action), secondary, quiet (accent text), success (a "connected" state). */
export function Button({ variant = 'accent', size = 'md', className, type = 'button', ...p }: ComponentProps<'button'> & { variant?: ButtonVariant; size?: ButtonSize }) {
  return <button type={type} {...p} className={buttonClass(variant, size, className)} />
}
