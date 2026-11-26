// Slidzy design tokens as a Tailwind preset (colors are CSS variables from styles/base.css). An app adds its own `content`
// and the package sources: content: [..., "../packages/ui/src/**/*.{ts,tsx}"].
/** @type {import("tailwindcss").Config} */
export default {
  theme: {
    extend: {
      fontFamily: {
        sans: ['Onest', 'system-ui', 'sans-serif'],
        mono: ['"Fira Code"', 'ui-monospace', 'monospace'],
      },
      colors: {
        shell: 'rgb(var(--c-shell) / <alpha-value>)',
        island: 'rgb(var(--c-island) / <alpha-value>)',
        raised: 'rgb(var(--c-raised) / <alpha-value>)',
        'raised-hover': 'rgb(var(--c-raised-hover) / <alpha-value>)',
        prompt: 'rgb(var(--c-prompt) / <alpha-value>)', // the home prompt pill (see --c-prompt)
        'prompt-focus': 'rgb(var(--c-prompt-focus) / <alpha-value>)',
        'prompt-edge': 'var(--prompt-edge)',
        control: 'rgb(var(--c-control) / <alpha-value>)',
        'control-border': 'rgb(var(--c-control-border) / <alpha-value>)',
        hover: 'rgb(var(--c-hover) / <alpha-value>)',
        pop: 'rgb(var(--c-pop) / <alpha-value>)', // popover/menu panels (= hover in dark, light surface in light)
        selected: 'rgb(var(--c-selected) / <alpha-value>)',
        accent: 'rgb(var(--c-accent) / <alpha-value>)',
        'on-accent': 'rgb(var(--c-on-accent) / <alpha-value>)',
        'accent-hover': 'rgb(var(--c-accent-hover) / <alpha-value>)',
        bubble: 'rgb(var(--c-bubble) / <alpha-value>)',
        fg: 'rgb(var(--c-fg) / <alpha-value>)',
        'fg-2': 'rgb(var(--c-fg-2) / <alpha-value>)',
        'fg-3': 'rgb(var(--c-fg-3) / <alpha-value>)',
        success: 'rgb(var(--c-success) / <alpha-value>)',
        warning: 'rgb(var(--c-warning) / <alpha-value>)',
        danger: 'rgb(var(--c-danger) / <alpha-value>)',
        strong: 'rgb(var(--c-strong) / <alpha-value>)', // text on active/selected fills (white in dark)
        'on-color': 'rgb(var(--c-on-color) / <alpha-value>)', // constant white on saturated fills (AI gradient, avatars, tiles, switch knob)
        // neutral overlays (white-alpha in dark, black-alpha in light): borders, hairlines, tracks
        line: 'rgb(var(--c-ov) / var(--a-line))',
        'line-soft': 'rgb(var(--c-ov) / var(--a-line-soft))',
        'line-strong': 'rgb(var(--c-ov) / var(--a-line-strong))',
        'line-hi': 'rgb(var(--c-ov) / var(--a-line-hi))',
        'line-hi-sm': 'rgb(var(--c-ov) / var(--a-line-hi-sm))',
        scrim: 'rgb(var(--c-scrim) / var(--a-scrim))',
        'scrim-soft': 'rgb(var(--c-scrim) / var(--a-scrim-soft))',
      },
      boxShadow: {
        sm: 'var(--sh-sm)',
        xl: 'var(--sh-xl)',
        '2xl': 'var(--sh-2xl)',
        'prompt-lift': 'var(--sh-prompt)',
      },
      fontSize: {
        micro: ['14px', '18px'],
        meta: ['15px', '20px'],
        ui: ['16px', '22px'],
        body: ['17px', '24px'],
        title: ['20px', '26px'],
        h2: ['25px', '32px'],
        h1: ['35px', '42px'],
        'h1-sm': ['30px', '38px'],
      },
      zIndex: {
        nav: '30',
        overlay: '40', // Home -> Editor loading overlay (over both screens, under every popup layer)
        inspector: '60', // editor inspector drawer
        drawer: '70', // mobile menu drawer, ribbon dropdown
        sheet: '80', // bottom sheets, support chat
        dialog: '90',
        popover: '92', // above sheets and dialogs: a popover (e.g. a Select) is opened from inside them
        toast: '95',
      },
      borderRadius: {
        xs: '4px',
        island: '14px',
        group: '24px',
        ctl: '8px',
        pop: '10px',
        pill: '35px',
      },
    },
  },
}
