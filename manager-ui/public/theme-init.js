// Pre-paint theme (no flash of the dark theme): repeats lib/theme.ts — key 'manager-ui.theme', default 'system'.
// A separate file, not an inline <script>: the CSP of the cabinet (nginx.conf.template) allows scripts from 'self' only.
try {
  var p = localStorage.getItem('manager-ui.theme') || 'system'
  if (p === 'light' || (p === 'system' && matchMedia('(prefers-color-scheme: light)').matches)) document.documentElement.classList.add('theme-light')
} catch (e) {}
