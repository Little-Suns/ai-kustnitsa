import preset from './src/ui/tailwind-preset.js'

// Tokens (colors, sizes, radii, z-layers) come from the @slidzy/ui preset copied to src/ui.
/** @type {import('tailwindcss').Config} */
export default {
  presets: [preset],
  content: ['./index.html', './src/**/*.{ts,tsx}'],
  theme: {
    extend: {
      // queue table on wide screens: number | client and request | reason | status | created
      gridTemplateColumns: {
        queue: '8rem minmax(0, 1fr) 9.5rem 8.5rem 7.5rem',
        dialogs: '8rem minmax(0, 1fr) 7rem 9.5rem 7.5rem', // all dialogs: id | request | messages | state | last
        ticket: 'minmax(0, 1fr) 26rem', // ticket card: dialog | summary and journal
      },
    },
  },
}
