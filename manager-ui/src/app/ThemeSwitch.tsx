import { Monitor, Moon, Sun } from 'lucide-react'
import { Segmented, THEME_LABELS, useThemePref, type ThemePref } from '../ui'

export function ThemeSwitch({ className }: { className?: string }) {
  const [pref, setPref] = useThemePref()
  return (
    <Segmented<ThemePref>
      iconOnly label="Тема" className={className} value={pref} onChange={setPref}
      options={[
        { id: 'light', label: <Sun size={18} />, title: THEME_LABELS.light },
        { id: 'dark', label: <Moon size={18} />, title: THEME_LABELS.dark },
        { id: 'system', label: <Monitor size={18} />, title: THEME_LABELS.system },
      ]}
    />
  )
}
