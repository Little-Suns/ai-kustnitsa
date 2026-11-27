/*!
 * Chat widget for the sales support agent (chat-gateway API, see docs/chat-api.md).
 * Plain ES2020, no dependencies, no build step. Embed:
 *   <script src="https://host/widget.js" data-api="https://gateway" data-title="Консультант" async></script>
 * Public API: window.SoftlineChat.open(), window.SoftlineChat.close().
 *
 * Safety: server data never goes through innerHTML — only textContent / createElement.
 * innerHTML is used for static markup and CSS defined in this file only.
 */
(() => {
  'use strict';
  if (window.SoftlineChat && window.SoftlineChat.__ready) return; // embedded twice

  // ---------- config ----------
  const script = document.currentScript
    || document.querySelector('script[data-api][src*="widget"]')
    || document.createElement('script');
  const ds = script.dataset;
  const scriptOrigin = (() => { try { return new URL(script.src, location.href).origin; } catch { return location.origin; } })();
  const cfg = {
    api: (ds.api || scriptOrigin).replace(/\/+$/, ''),
    title: ds.title || 'Консультант',
    subtitle: ds.subtitle || 'ИИ-помощник по подбору ПО',
    greeting: ds.greeting || 'Здравствуйте! Помогу подобрать программы и лицензии, отвечу на вопросы и подготовлю коммерческое предложение.',
    suggestions: (ds.suggestions ?? 'Нужен антивирус на 25 ПК|Подобрать офисный пакет|Позовите менеджера')
      .split('|').map((s) => s.trim()).filter(Boolean),
    position: ds.position === 'left' ? 'left' : 'right',
    theme: ['light', 'dark'].includes(ds.theme) ? ds.theme : 'auto',
    // Fonts are opt-in: nothing is loaded from third parties by default (visitor IP, CSP of the host page).
    // data-font="google" — Onest from Google Fonts; data-font="https://…/onest.woff2" — Onest from your own host.
    font: (ds.font || '').trim(),
    openOnLoad: ds.open === 'true',
    // The panel can be moved by its header and resized by its edges (wide screens only); opt out per attribute.
    draggable: ds.draggable !== 'false',
    resizable: ds.resizable !== 'false',
  };
  const STORE_KEY = 'slchat:' + cfg.api;
  const OPEN_KEY = STORE_KEY + ':open'; // per tab (sessionStorage): a new tab does not pop the window open
  const MAX_LEN = 4000;
  const LAYOUT_KEY = 'slchat:layout'; // panel position/size; localStorage is per page origin already

  // ---------- storage (localStorage may be blocked: private mode, sandboxed iframes) ----------
  const store = {
    get() { try { return JSON.parse(localStorage.getItem(STORE_KEY) || 'null') || {}; } catch { return {}; } },
    set(patch) { try { localStorage.setItem(STORE_KEY, JSON.stringify({ ...store.get(), ...patch })); } catch { /* ignore */ } },
  };
  const tabStore = {
    get() { try { return sessionStorage.getItem(OPEN_KEY) === '1'; } catch { return false; } },
    set(v) { try { if (v) sessionStorage.setItem(OPEN_KEY, '1'); else sessionStorage.removeItem(OPEN_KEY); } catch { /* ignore */ } },
  };

  // ---------- styles (slidzy packages/ui tokens as CSS variables) ----------
  const CSS = `
:host { all: initial; }
.root {
  --c-island: 247 244 238; --c-raised: 239 235 227; --c-control: 251 249 245; --c-control-border: 211 204 192;
  --c-hover: 230 224 213; --c-accent: 42 127 71; --c-on-accent: 255 255 255; --c-accent-hover: 35 109 60;
  --c-bubble: 220 235 216; --c-fg: 36 34 31; --c-fg-2: 106 101 93; --c-fg-3: 133 127 118;
  --c-warning: 150 98 15; --c-danger: 194 69 47; --c-ov: 36 30 20; --a-line: .08; --a-line-strong: .12;
  --c-scrim: 36 30 20;
  --sh-xl: 0 12px 32px -6px rgb(60 45 20 / .16), 0 4px 10px -4px rgb(60 45 20 / .08);
  --sh-2xl: 0 24px 64px -12px rgb(60 45 20 / .24), 0 6px 16px -6px rgb(60 45 20 / .08);
  --r-xs: 4px; --r-ctl: 8px; --r-pop: 10px; --r-island: 14px; --r-group: 24px; --r-pill: 35px;
  --font: Onest, system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif;
  color-scheme: light;
  font: 400 16px/22px var(--font); color: rgb(var(--c-fg));
  -webkit-font-smoothing: antialiased; -webkit-text-size-adjust: 100%;
}
.root.dark {
  --c-island: 25 26 28; --c-raised: 43 45 48; --c-control: 30 31 34; --c-control-border: 62 65 72;
  --c-hover: 53 55 62; --c-accent: 155 222 172; --c-on-accent: 17 18 20; --c-accent-hover: 174 231 188;
  --c-bubble: 65 93 67; --c-fg: 228 230 235; --c-fg-2: 140 144 156; --c-fg-3: 92 96 107;
  --c-warning: 229 168 75; --c-danger: 219 92 92; --c-ov: 255 255 255; --a-line: .08; --a-line-strong: .10;
  --c-scrim: 0 0 0;
  --sh-xl: 0 20px 25px -5px rgb(0 0 0 / .1), 0 8px 10px -6px rgb(0 0 0 / .1);
  --sh-2xl: 0 25px 50px -12px rgb(0 0 0 / .45);
  color-scheme: dark;
}
*, *::before, *::after { box-sizing: border-box; }
button, textarea, a, input, select { font: inherit; color: inherit; }
button { cursor: pointer; border: 0; background: none; padding: 0; margin: 0; }
:focus-visible { outline: 2px solid rgb(var(--c-accent)); outline-offset: 2px; }
[hidden] { display: none !important; }
.sr { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }
svg { display: block; flex: none; }

.launcher {
  position: fixed; bottom: 20px; z-index: 2147483000; width: 60px; height: 60px; border-radius: 50%;
  background: rgb(var(--c-accent)); color: rgb(var(--c-on-accent)); box-shadow: var(--sh-2xl);
  display: grid; place-items: center; transition: transform .15s ease, background .15s ease;
}
.launcher:hover { background: rgb(var(--c-accent-hover)); transform: translateY(-1px); }
.launcher:focus-visible { outline-color: rgb(var(--c-fg)); }
.left .launcher, .left .panel { left: 20px; } .right .launcher, .right .panel { right: 20px; }
.badge {
  position: absolute; top: -2px; right: -2px; min-width: 20px; height: 20px; padding: 0 6px; border-radius: 10px;
  background: rgb(var(--c-danger)); color: #fff; font-size: 12px; line-height: 20px; font-weight: 600; text-align: center;
}
.badge[hidden] { display: none; }

.panel {
  position: fixed; bottom: 92px; z-index: 2147483001; width: 400px; height: min(640px, calc(100vh - 116px));
  display: flex; flex-direction: column; overflow: hidden;
  background: rgb(var(--c-island)); border: 1px solid rgb(var(--c-ov) / var(--a-line-strong));
  border-radius: var(--r-group); box-shadow: var(--sh-2xl);
  animation: pop .18s cubic-bezier(.16,.84,.3,1) both;
}
.panel[hidden] { display: none; }
@keyframes pop { from { opacity: 0; transform: translateY(8px) scale(.98); } to { opacity: 1; transform: none; } }

.head {
  display: flex; align-items: center; gap: 12px; padding: 14px 12px 14px 16px;
  border-bottom: 1px solid rgb(var(--c-ov) / var(--a-line));
}
.avatar {
  width: 40px; height: 40px; border-radius: 50%; display: grid; place-items: center; flex: none;
  background: rgb(var(--c-bubble)); color: rgb(var(--c-accent));
}
.head-text { flex: 1; min-width: 0; }
.title { font-size: 17px; line-height: 24px; font-weight: 600; margin: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.sub { font-size: 14px; line-height: 18px; color: rgb(var(--c-fg-2)); display: flex; align-items: center; gap: 6px; }
.sub span:last-child { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.dot { width: 8px; height: 8px; border-radius: 50%; background: rgb(var(--c-accent)); flex: none; }
.sub.offline .dot { background: rgb(var(--c-warning)); animation: pulse 1.8s ease-in-out infinite; }
.icon-btn {
  width: 36px; height: 36px; border-radius: var(--r-ctl); display: grid; place-items: center; color: rgb(var(--c-fg-2));
}
.icon-btn:hover { background: rgb(var(--c-hover)); color: rgb(var(--c-fg)); }

/* Move / resize (wide screens only; the mobile query below hides the handles). */
.root.can-drag .head { cursor: move; touch-action: none; }
.root.can-drag .head .icon-btn { cursor: pointer; }
.rz { position: absolute; z-index: 2; touch-action: none; }
.rz-n, .rz-s { left: 16px; right: 16px; height: 6px; cursor: ns-resize; }
.rz-e, .rz-w { top: 16px; bottom: 16px; width: 6px; cursor: ew-resize; }
.rz-n { top: 0; } .rz-s { bottom: 0; } .rz-e { right: 0; } .rz-w { left: 0; }
.rz-nw, .rz-ne, .rz-sw, .rz-se { width: 16px; height: 16px; }
.rz-nw { top: 0; left: 0; cursor: nwse-resize; } .rz-se { bottom: 0; right: 0; cursor: nwse-resize; }
.rz-ne { top: 0; right: 0; cursor: nesw-resize; } .rz-sw { bottom: 0; left: 0; cursor: nesw-resize; }
.root.gesture, .root.gesture * { user-select: none; -webkit-user-select: none; }
@media (min-width: 481px) {
  .root .panel.placed { left: var(--slc-x); top: var(--slc-y); right: auto; bottom: auto; width: var(--slc-w); height: var(--slc-h); }
}

.list {
  flex: 1; overflow-y: auto; overscroll-behavior: contain; padding: 16px; display: flex; flex-direction: column; gap: 10px;
  scrollbar-width: thin; scrollbar-color: rgb(var(--c-control-border)) transparent;
}
.msg { display: flex; flex-direction: column; max-width: 88%; align-self: flex-start; gap: 6px; }
.msg.user { align-self: flex-end; align-items: flex-end; }
.bubble {
  padding: 10px 14px; border-radius: 18px; border-bottom-left-radius: var(--r-xs);
  background: rgb(var(--c-raised)); overflow-wrap: anywhere; font-size: 15px; line-height: 21px;
}
.msg.user .bubble {
  background: rgb(var(--c-accent)); color: rgb(var(--c-on-accent));
  border-radius: 18px; border-bottom-right-radius: var(--r-xs);
}
.msg.user .bubble a { color: inherit; }
.msg.manager .bubble { background: rgb(var(--c-bubble)); }
.msg.failed .bubble { opacity: .6; }
.sign { font-size: 13px; line-height: 16px; color: rgb(var(--c-fg-2)); font-weight: 500; padding: 0 4px; }
.meta { font-size: 12px; line-height: 16px; color: rgb(var(--c-fg-3)); padding: 0 4px; }
.bubble p { margin: 0; } .bubble p + p, .bubble p + ul, .bubble p + ol, .bubble ul + p, .bubble ol + p { margin-top: 8px; }
.bubble ul, .bubble ol { margin: 0; padding-left: 20px; } .bubble li + li { margin-top: 2px; }
.bubble a { color: rgb(var(--c-accent)); text-decoration: underline; text-underline-offset: 2px; }
.bubble strong { font-weight: 600; }
.bubble code { font-family: ui-monospace, monospace; font-size: 13px; background: rgb(var(--c-ov) / var(--a-line)); padding: 1px 4px; border-radius: var(--r-xs); }
.typing .bubble > :last-child::after { content: '▍'; margin-left: 1px; color: rgb(var(--c-accent)); animation: pulse 1s steps(2) infinite; }

.actions { display: flex; flex-wrap: wrap; gap: 6px; }
.chip {
  display: inline-flex; align-items: center; gap: 6px; padding: 7px 12px; border-radius: var(--r-pill);
  background: rgb(var(--c-control)); border: 1px solid rgb(var(--c-control-border));
  font-size: 14px; line-height: 18px; text-decoration: none; color: rgb(var(--c-fg));
}
.chip:hover { background: rgb(var(--c-hover)); }
.chip.reply { border-color: rgb(var(--c-accent) / .55); color: rgb(var(--c-accent)); }
.chip.reply:hover { background: rgb(var(--c-accent)); color: rgb(var(--c-on-accent)); }
.chip[disabled] { opacity: .5; cursor: default; }

/* Clarification form under an assistant message (T-544): sent as one ordinary message «Поле: значение; …». */
.msg.has-form { width: 88%; }
.cform {
  display: flex; flex-direction: column; gap: 12px; padding: 12px 14px; width: 100%;
  background: rgb(var(--c-control)); border: 1px solid rgb(var(--c-control-border)); border-radius: var(--r-island);
}
.cform-title { font-size: 14px; line-height: 18px; font-weight: 600; margin: 0; }
.cf { display: flex; flex-direction: column; gap: 6px; min-width: 0; border: 0; padding: 0; margin: 0; }
.cf-label { font-size: 13px; line-height: 16px; color: rgb(var(--c-fg-2)); font-weight: 500; padding: 0; }
.cf-label .opt { font-weight: 400; color: rgb(var(--c-fg-3)); }
.cf .actions { gap: 6px; }
.chip.opt[aria-checked="true"] { background: rgb(var(--c-accent)); border-color: rgb(var(--c-accent)); color: rgb(var(--c-on-accent)); }
.cf-input, .cf-select {
  width: 100%; height: 38px; padding: 0 12px; border-radius: var(--r-ctl); margin: 0;
  background: rgb(var(--c-island)); border: 1px solid rgb(var(--c-control-border)); color: rgb(var(--c-fg));
  font: inherit; font-size: 15px; line-height: 20px; outline: none;
}
.cf-input::placeholder { color: rgb(var(--c-fg-3)); }
.cf-input:focus, .cf-select:focus { border-color: rgb(var(--c-accent)); }
.cf-input[aria-invalid="true"], .cf-select[aria-invalid="true"] { border-color: rgb(var(--c-danger)); }
.cf-err { font-size: 12px; line-height: 16px; color: rgb(var(--c-danger)); }
.cf-err:empty { display: none; }
.cform-go {
  align-self: flex-start; height: 36px; padding: 0 16px; border-radius: var(--r-pill);
  background: rgb(var(--c-accent)); color: rgb(var(--c-on-accent)); font-size: 14px; font-weight: 600;
}
.cform-go:hover { background: rgb(var(--c-accent-hover)); }
.cform-done { gap: 4px; padding: 10px 14px; background: transparent; border-style: dashed; }
.cform-done .cform-title { font-size: 13px; color: rgb(var(--c-fg-2)); }
.cform-done dl { margin: 0; display: grid; grid-template-columns: auto 1fr; gap: 2px 10px; font-size: 13px; line-height: 18px; }
.cform-done dt { color: rgb(var(--c-fg-3)); } .cform-done dd { margin: 0; color: rgb(var(--c-fg)); overflow-wrap: anywhere; }
.cform-done .cf-note { font-size: 13px; line-height: 18px; color: rgb(var(--c-fg-3)); }

.file {
  display: flex; align-items: center; gap: 12px; padding: 10px 12px; min-width: 240px; max-width: 100%;
  background: rgb(var(--c-control)); border: 1px solid rgb(var(--c-control-border)); border-radius: var(--r-island);
  text-decoration: none; color: rgb(var(--c-fg));
}
.file:hover { border-color: rgb(var(--c-accent)); }
.file-ic {
  width: 40px; height: 44px; border-radius: var(--r-ctl); display: grid; place-items: center; flex: none;
  background: rgb(var(--c-danger) / .12); color: rgb(var(--c-danger)); font-size: 11px; font-weight: 700; letter-spacing: .02em;
}
.file-body { flex: 1; min-width: 0; }
.file-kind { font-size: 12px; line-height: 16px; color: rgb(var(--c-fg-2)); }
.file-name { font-size: 14px; line-height: 18px; font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.file-go { color: rgb(var(--c-accent)); }

.note {
  align-self: center; max-width: 92%; text-align: center; padding: 8px 14px; border-radius: var(--r-pop);
  font-size: 13px; line-height: 18px; color: rgb(var(--c-fg-2)); background: rgb(var(--c-ov) / var(--a-line));
}
.note strong { color: rgb(var(--c-fg)); font-weight: 600; white-space: nowrap; }
.note.err { color: rgb(var(--c-danger)); background: rgb(var(--c-danger) / .1); display: flex; flex-direction: column; align-items: center; gap: 6px; }
.note.err .chip { color: rgb(var(--c-fg)); }
.sep {
  display: flex; align-items: center; gap: 10px; margin: 6px 0; font-size: 12px; line-height: 16px; color: rgb(var(--c-fg-3));
}
.sep::before, .sep::after { content: ''; flex: 1; border-top: 1px solid rgb(var(--c-ov) / var(--a-line-strong)); }
.prev { display: contents; }

.status { display: flex; align-items: center; gap: 8px; font-size: 14px; line-height: 18px; color: rgb(var(--c-fg-2)); padding: 2px 4px; }
.status[hidden] { display: none; }
.dots { display: inline-flex; gap: 3px; }
.dots i { width: 6px; height: 6px; border-radius: 50%; background: rgb(var(--c-accent)); animation: pulse 1.2s ease-in-out infinite; }
.dots i:nth-child(2) { animation-delay: .2s; } .dots i:nth-child(3) { animation-delay: .4s; }
@keyframes pulse { 0%,100% { opacity: .3; } 50% { opacity: 1; } }

.composer { padding: 10px 12px 12px; border-top: 1px solid rgb(var(--c-ov) / var(--a-line)); }
.field {
  display: flex; align-items: flex-end; gap: 8px; padding: 6px 6px 6px 14px; border-radius: var(--r-group);
  background: rgb(var(--c-control)); border: 1px solid rgb(var(--c-control-border));
}
.field:focus-within { border-color: rgb(var(--c-accent)); }
textarea {
  flex: 1; resize: none; border: 0; outline: none; background: transparent; padding: 7px 0; margin: 0;
  font-size: 15px; line-height: 20px; max-height: 120px; min-height: 34px; color: rgb(var(--c-fg));
}
textarea:focus-visible { outline: none; } /* the .field wrapper draws the ring */
textarea::placeholder { color: rgb(var(--c-fg-3)); }
.send {
  width: 36px; height: 36px; border-radius: 50%; display: grid; place-items: center; flex: none;
  background: rgb(var(--c-accent)); color: rgb(var(--c-on-accent));
}
.send:hover { background: rgb(var(--c-accent-hover)); }
.send[disabled] { opacity: .4; cursor: default; }
.foot { font-size: 12px; line-height: 16px; color: rgb(var(--c-fg-3)); text-align: center; margin-top: 6px; }

@media (max-width: 480px) {
  .panel { inset: 0; left: 0 !important; right: 0 !important; width: 100%; height: 100%; max-height: none; border-radius: 0; border: 0; }
  .rz { display: none; }
  .root.can-drag .head { cursor: auto; touch-action: auto; }
  .root.open .launcher { display: none; }
  .launcher { bottom: 16px; } .left .launcher { left: 16px; } .right .launcher { right: 16px; }
  .head { padding-top: max(14px, env(safe-area-inset-top)); }
  .composer { padding-bottom: max(12px, env(safe-area-inset-bottom)); }
  textarea, .cf-input, .cf-select { font-size: 16px; } /* no zoom-on-focus in iOS Safari */
  .msg.has-form { width: 100%; max-width: 100%; }
}
@media (prefers-reduced-motion: reduce) { .panel, .dots i, .typing .bubble > :last-child::after, .sub.offline .dot { animation: none; } }
`;

  // Static icons (constant markup, never server data).
  const ICON = {
    chat: '<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M21 12a8 8 0 0 1-11.8 7L4 20l1.1-4.4A8 8 0 1 1 21 12z"/><path d="M8.5 12h.01M12 12h.01M15.5 12h.01" stroke-width="2.6"/></svg>',
    close: '<svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"/></svg>',
    reset: '<svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 5v14M5 12h14"/></svg>',
    send: '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 19V5M5 12l7-7 7 7"/></svg>',
    bot: '<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3l1.9 4.6L18.5 9.5l-4.6 1.9L12 16l-1.9-4.6L5.5 9.5l4.6-1.9z"/><path d="M18.5 15.5l.8 1.9 1.9.8-1.9.8-.8 1.9-.8-1.9-1.9-.8 1.9-.8z"/></svg>',
    arrow: '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17L17 7M9 7h8v8"/></svg>',
  };

  // ---------- DOM helpers ----------
  function h(tag, attrs, ...children) {
    const el = document.createElement(tag);
    if (attrs) {
      for (const [k, v] of Object.entries(attrs)) {
        if (v == null || v === false) continue;
        if (k === 'class') el.className = v;
        else if (k === 'text') el.textContent = v;
        else if (k === 'icon') el.innerHTML = ICON[v]; // static markup only
        else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
        else el.setAttribute(k, v === true ? '' : v);
      }
    }
    for (const c of children) if (c != null) el.append(c);
    return el;
  }

  // Relative urls come from the gateway (a quote is `/api/quotes/{id}.pdf`), so they resolve against cfg.api, not the site.
  function safeUrl(raw) {
    try {
      const u = new URL(String(raw), cfg.api + '/');
      return u.protocol === 'http:' || u.protocol === 'https:' ? u.href : null;
    } catch { return null; }
  }

  function link(href, text, cls) {
    return h('a', { class: cls, href, target: '_blank', rel: 'noopener noreferrer nofollow ugc', text });
  }

  // ---------- mini-markdown → DOM: **bold**, `code`, [text](url), bare urls, lists, paragraphs, line breaks ----------
  const INLINE = /\*\*([^*]+?)\*\*|__([^_]+?)__|`([^`\n]+)`|\[([^\]\n]+)\]\(([^)\s]+)\)|(https?:\/\/[^\s<>"]*[^\s<>".,;:!?)\]'»])/g;

  function inline(text, parent) {
    const re = new RegExp(INLINE.source, 'g'); // fresh: inline() recurses
    let last = 0;
    for (let m; (m = re.exec(text));) {
      if (m.index > last) parent.append(text.slice(last, m.index));
      if (m[1] != null || m[2] != null) inline(m[1] ?? m[2], parent.appendChild(h('strong')));
      else if (m[3] != null) parent.append(h('code', { text: m[3] }));
      else if (m[4] != null) {
        const href = safeUrl(m[5]);
        if (href) inline(m[4], parent.appendChild(link(href)));
        else parent.append(m[0]); // unsafe scheme: show as plain text
      } else {
        const href = safeUrl(m[6]);
        parent.append(href ? link(href, m[6]) : m[6]);
      }
      last = re.lastIndex;
    }
    if (last < text.length) parent.append(text.slice(last));
  }

  function markdown(src) {
    const frag = document.createDocumentFragment();
    let para = null; let list = null;
    for (const raw of String(src || '').replace(/\r\n?/g, '\n').split('\n')) {
      const line = raw.trimEnd();
      const ul = /^\s*[-*•]\s+(.*)$/.exec(line);
      const ol = /^\s*\d+[.)]\s+(.*)$/.exec(line);
      if (ul || ol) {
        const tag = ul ? 'UL' : 'OL';
        if (!list || list.tagName !== tag) list = frag.appendChild(h(tag.toLowerCase()));
        inline((ul || ol)[1], list.appendChild(h('li')));
        para = null;
      } else if (!line.trim()) {
        para = null; list = null;
      } else {
        list = null;
        const head = /^#{1,6}\s+(.*)$/.exec(line);
        if (head) { para = null; inline(head[1], frag.appendChild(h('p')).appendChild(h('strong'))); continue; }
        if (para) para.append(h('br')); else para = frag.appendChild(h('p'));
        inline(line, para);
      }
    }
    return frag;
  }

  const fmtTime = (iso) => {
    const d = iso ? new Date(iso) : new Date();
    return isNaN(d) ? '' : d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
  };
  const fmtDate = (iso) => {
    const d = iso ? new Date(iso) : new Date();
    return isNaN(d) ? '' : d.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long' });
  };
  const fmtSize = (n) => (typeof n === 'number' && n > 0
    ? (n < 1024 * 1024 ? Math.max(1, Math.round(n / 1024)) + '\u00a0КБ' : (n / 1048576).toFixed(1).replace('.', ',') + '\u00a0МБ')
    : '');

  // ---------- shadow DOM shell ----------
  const host = h('div', { id: 'softline-chat-widget' });
  const shadow = host.attachShadow({ mode: 'open' });
  const root = h('div', { class: 'root ' + cfg.position });
  // Constructable stylesheet: not subject to the host page's CSP style-src (no 'unsafe-inline' needed); <style> is the fallback.
  let adopted = false;
  try {
    if ('adoptedStyleSheets' in shadow && typeof CSSStyleSheet === 'function') {
      const sheet = new CSSStyleSheet();
      sheet.replaceSync(CSS);
      shadow.adoptedStyleSheets = [sheet];
      adopted = true;
    }
  } catch { /* old browser: fall back to <style> */ }
  if (!adopted) shadow.append(h('style', { text: CSS }));
  shadow.append(root);

  const badge = h('span', { class: 'badge', hidden: true, 'aria-hidden': 'true' });
  const launcher = h('button', {
    class: 'launcher', type: 'button', 'aria-label': 'Открыть чат с консультантом', 'aria-expanded': 'false',
    'aria-controls': 'slc-panel', icon: 'chat', onclick: () => toggle(),
  });
  launcher.append(badge);

  const subtitle = h('div', { class: 'sub' }, h('span', { class: 'dot' }), h('span', { text: cfg.subtitle }));
  const list = h('div', { class: 'list', role: 'log', 'aria-live': 'off', 'aria-label': 'Сообщения', tabindex: '0' });
  const statusRow = h('div', { class: 'status', hidden: true, role: 'status' },
    h('span', { class: 'dots', 'aria-hidden': 'true' }, h('i'), h('i'), h('i')), h('span'));
  const live = h('div', { class: 'sr', 'aria-live': 'polite', 'aria-atomic': 'true' });
  const input = h('textarea', {
    rows: '1', maxlength: String(MAX_LEN), placeholder: 'Напишите сообщение…', 'aria-label': 'Сообщение',
    oninput: () => { autosize(); sendBtn.disabled = !input.value.trim(); },
    onkeydown: (e) => {
      if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); submit(); }
    },
  });
  const sendBtn = h('button', { class: 'send', type: 'button', 'aria-label': 'Отправить', icon: 'send', disabled: true, onclick: () => submit() });
  const head = h('div', { class: 'head' },
      h('div', { class: 'avatar', icon: 'bot', 'aria-hidden': 'true' }),
      h('div', { class: 'head-text' }, h('h2', { class: 'title', text: cfg.title }), subtitle),
      h('button', { class: 'icon-btn', type: 'button', 'aria-label': 'Начать новый диалог', title: 'Новый диалог', icon: 'reset', onclick: () => resetConversation() }),
      h('button', { class: 'icon-btn', type: 'button', 'aria-label': 'Закрыть чат', title: 'Закрыть', icon: 'close', onclick: () => close() }));
  const panel = h('div', { class: 'panel', id: 'slc-panel', role: 'dialog', 'aria-modal': 'true', 'aria-label': cfg.title, hidden: true },
    head,
    list,
    h('div', { class: 'composer' },
      h('div', { class: 'field' }, input, sendBtn),
      h('div', { class: 'foot', text: 'Отвечает ИИ. Цены и наличие уточнит менеджер.' })),
    live);
  root.append(panel, launcher);

  function autosize() {
    input.style.height = 'auto';
    input.style.height = Math.min(input.scrollHeight, 120) + 'px';
  }

  // ---------- move / resize ----------
  // Geometry is kept as {x, y, w, h} in CSS px of the viewport; null means the default CSS place (bottom corner).
  const MIN_W = 320; const MIN_H = 400; const EDGE = 8; const SLOP = 3;
  const narrowMq = window.matchMedia ? matchMedia('(max-width: 480px)') : null;
  const isNarrow = () => !!(narrowMq && narrowMq.matches); // the panel is full-screen there: no move / resize
  const layoutStore = {
    get() {
      try {
        const v = JSON.parse(localStorage.getItem(LAYOUT_KEY) || 'null');
        return v && [v.x, v.y, v.w, v.h].every(Number.isFinite) ? v : null;
      } catch { return null; }
    },
    set(v) { try { if (v) localStorage.setItem(LAYOUT_KEY, JSON.stringify(v)); else localStorage.removeItem(LAYOUT_KEY); } catch { /* ignore */ } },
  };
  let layout = (cfg.draggable || cfg.resizable) ? layoutStore.get() : null;

  function viewport() {
    const de = document.documentElement;
    return { w: Math.min(window.innerWidth, de.clientWidth || window.innerWidth), h: Math.min(window.innerHeight, de.clientHeight || window.innerHeight) };
  }

  // Fits a rectangle into the viewport: size within [min, viewport - margins], then position so it is fully visible.
  function clampRect(r) {
    const v = viewport();
    const w = Math.round(Math.min(Math.max(r.w, MIN_W), v.w - 2 * EDGE));
    const h = Math.round(Math.min(Math.max(r.h, MIN_H), v.h - 2 * EDGE));
    const x = Math.round(Math.max(EDGE, Math.min(r.x, v.w - w - EDGE)));
    const y = Math.round(Math.max(EDGE, Math.min(r.y, v.h - h - EDGE)));
    return { x, y, w, h };
  }

  function placePanel(r) {
    const s = panel.style;
    if (!r) { panel.classList.remove('placed'); ['--slc-x', '--slc-y', '--slc-w', '--slc-h'].forEach((k) => s.removeProperty(k)); return; }
    s.setProperty('--slc-x', r.x + 'px'); s.setProperty('--slc-y', r.y + 'px');
    s.setProperty('--slc-w', r.w + 'px'); s.setProperty('--slc-h', r.h + 'px');
    panel.classList.add('placed');
  }

  // Applies the saved geometry clamped to the current viewport; the saved value itself is kept, so a window that
  // grows back gets the original place again.
  function applyLayout() { placePanel(layout && !isNarrow() ? clampRect(layout) : null); }

  function resetLayout() { layout = null; layoutStore.set(null); applyLayout(); }

  // One pointer gesture: listeners live on the captured element and are removed when it ends (no global listeners).
  function gesture(el, e, onMove) {
    if (e.button !== 0 || isNarrow()) return;
    e.preventDefault(); // no text selection, the focus stays in the composer
    const r = panel.getBoundingClientRect();
    const start = { px: e.clientX, py: e.clientY, x: r.left, y: r.top, w: r.width, h: r.height };
    let moved = false;
    try { el.setPointerCapture(e.pointerId); } catch { /* ignore */ }
    root.classList.add('gesture');
    const move = (ev) => {
      if (ev.pointerId !== e.pointerId) return;
      const dx = ev.clientX - start.px; const dy = ev.clientY - start.py;
      if (!moved && Math.abs(dx) < SLOP && Math.abs(dy) < SLOP) return; // a click / double click is not a move
      moved = true;
      layout = clampRect(onMove(start, dx, dy));
      placePanel(layout);
    };
    const end = (ev) => {
      if (ev.pointerId !== e.pointerId) return;
      el.removeEventListener('pointermove', move);
      el.removeEventListener('pointerup', end);
      el.removeEventListener('pointercancel', end);
      el.removeEventListener('lostpointercapture', end);
      try { if (el.hasPointerCapture(e.pointerId)) el.releasePointerCapture(e.pointerId); } catch { /* ignore */ }
      root.classList.remove('gesture');
      if (moved) layoutStore.set(layout);
    };
    el.addEventListener('pointermove', move);
    el.addEventListener('pointerup', end);
    el.addEventListener('pointercancel', end);
    el.addEventListener('lostpointercapture', end);
  }

  if (cfg.draggable) {
    root.classList.add('can-drag');
    head.addEventListener('pointerdown', (e) => {
      if (e.target.closest('button, a')) return; // header buttons keep working
      gesture(head, e, (s, dx, dy) => ({ x: s.x + dx, y: s.y + dy, w: s.w, h: s.h }));
    });
  }

  if (cfg.resizable) {
    for (const dir of ['n', 's', 'e', 'w', 'nw', 'ne', 'sw', 'se']) {
      const grip = h('div', { class: 'rz rz-' + dir, 'aria-hidden': 'true' });
      grip.addEventListener('pointerdown', (e) => gesture(grip, e, (s, dx, dy) => {
        const v = viewport();
        let { x, y, w, h: ht } = s;
        // The opposite edge stays put; the dragged edge does not leave the viewport.
        if (dir.includes('e')) w = Math.min(s.w + dx, v.w - EDGE - s.x);
        if (dir.includes('w')) { w = Math.min(Math.max(s.w - dx, MIN_W), s.x + s.w - EDGE); x = s.x + s.w - w; }
        if (dir.includes('s')) ht = Math.min(s.h + dy, v.h - EDGE - s.y);
        if (dir.includes('n')) { ht = Math.min(Math.max(s.h - dy, MIN_H), s.y + s.h - EDGE); y = s.y + s.h - ht; }
        return { x, y, w, h: ht };
      }));
      panel.append(grip);
    }
  }

  if (cfg.draggable || cfg.resizable) {
    // Double click on the header (not on its buttons) puts the panel back to the default corner and size.
    head.addEventListener('dblclick', (e) => { if (!e.target.closest('button, a')) resetLayout(); });
    head.querySelector('.head-text').title = 'Двойной щелчок — вернуть окно на место';
    window.addEventListener('resize', applyLayout);
    applyLayout();
  }

  // ---------- theme ----------
  const mq = window.matchMedia ? matchMedia('(prefers-color-scheme: dark)') : null;
  function applyTheme() {
    const dark = cfg.theme === 'dark' || (cfg.theme === 'auto' && !!(mq && mq.matches));
    root.classList.toggle('dark', dark);
  }
  applyTheme();
  if (mq) (mq.addEventListener ? mq.addEventListener('change', applyTheme) : mq.addListener(applyTheme));

  // @font-face does not register inside a shadow root: a font has to be added to the document (opt-in, see cfg.font).
  if (cfg.font === 'google' && !document.querySelector('link[data-slc-font]')) {
    document.head.append(h('link', {
      rel: 'stylesheet', 'data-slc-font': '',
      href: 'https://fonts.googleapis.com/css2?family=Onest:wght@400;500;600;700&display=swap',
    }));
  } else if (/^https?:\/\//.test(cfg.font) && typeof FontFace === 'function' && document.fonts) {
    try {
      const face = new FontFace('Onest', `url(${JSON.stringify(cfg.font)})`, { weight: '400 700', display: 'swap' });
      document.fonts.add(face);
      face.load().catch(() => { /* blocked or missing: the system font stays */ });
    } catch { /* ignore */ }
  }

  // ---------- state ----------
  const S = {
    conv: null,            // { id, token }
    lastEventId: 0,
    started: false,        // history loaded / stream started
    rendered: new Set(),   // message ids already on screen
    drafts: new Map(),     // turnId -> { msg, bubble, text }
    pending: [],           // local user bubbles waiting for the echo: { text, msg, id }
    texts: new Map(),      // user message id (= turnId) -> text, for "retry"
    active: new Set(),     // turnIds without a final event yet
    done: new Set(),       // turnIds that already got their final event (or went to the manager)
    unread: 0,
    isOpen: false,
    epoch: 0,              // bumped when the dialog is dropped: late answers of the old one are ignored
    creating: null,        // in-flight POST /api/conversations (two quick sends make one conversation)
    histNote: null,        // "history did not load" note, removed once the stream is up
  };

  function scrollDown(force) {
    const near = list.scrollHeight - list.scrollTop - list.clientHeight < 120;
    if (force || near) list.scrollTop = list.scrollHeight;
  }

  function add(node) {
    list.insertBefore(node, statusRow.parentNode === list ? statusRow : null);
    if (statusRow.parentNode !== list) list.append(statusRow);
    scrollDown(true);
    return node;
  }

  function announce(text) { live.textContent = ''; setTimeout(() => { live.textContent = text; }, 30); }

  function setStatus(text) {
    if (text) { statusRow.lastChild.textContent = text; statusRow.hidden = false; scrollDown(); }
    else statusRow.hidden = true;
  }

  function setOnline(ok) {
    subtitle.classList.toggle('offline', !ok);
    subtitle.lastChild.textContent = ok ? cfg.subtitle : 'Нет связи, переподключаюсь…';
  }

  // Only the last assistant message keeps its quick replies.
  function pruneReplies() {
    const all = list.querySelectorAll('.actions.replies');
    all.forEach((el, i) => { el.hidden = i !== all.length - 1 || el.parentNode !== lastMessage(); });
  }
  function lastMessage() {
    const msgs = list.querySelectorAll('.msg');
    return msgs[msgs.length - 1];
  }

  // ---------- rendering ----------
  function renderButtons(buttons) {
    const replies = h('div', { class: 'actions replies' });
    const links = h('div', { class: 'actions' });
    for (const b of buttons || []) {
      if (!b || !b.label) continue;
      if (b.type === 'reply') {
        replies.append(h('button', {
          class: 'chip reply', type: 'button', text: b.label,
          onclick: () => send(String(b.value || b.label)),
        }));
      } else if (b.type === 'link') {
        const href = safeUrl(b.url);
        if (href) links.append(link(href, b.label, 'chip'));
      }
    }
    return [links.childNodes.length ? links : null, replies.childNodes.length ? replies : null];
  }

  function renderAttachment(a) {
    const href = safeUrl(a && a.url);
    if (!href) return null;
    const name = String(a.name || 'Файл');
    const isPdf = /pdf/i.test(a.contentType || '') || /\.pdf$/i.test(name);
    const ext = isPdf ? 'PDF' : (name.split('.').pop() || 'FILE').slice(0, 4).toUpperCase();
    const kind = [/^(кп|kp)/i.test(name) || isPdf ? 'Коммерческое предложение' : 'Файл', fmtSize(a.size)].filter(Boolean).join(' · ');
    const card = link(href, null, 'file');
    card.setAttribute('aria-label', 'Открыть ' + name);
    card.append(
      h('span', { class: 'file-ic', text: ext, 'aria-hidden': 'true' }),
      h('span', { class: 'file-body' }, h('div', { class: 'file-kind', text: kind }), h('div', { class: 'file-name', text: name })),
      h('span', { class: 'file-go', icon: 'arrow', 'aria-hidden': 'true' }));
    return card;
  }

  // ---------- clarification forms (T-544) ----------
  // Fields and options come from the agent's code (pick_offer need, the requisites whitelist), never from the model.
  // The filled form is sent as one ordinary message «Поле: значение; …» — the same as typing the answer. Only the latest
  // form is active: any newer message (the submit itself, a typed answer, a manager's message) turns it into a summary.
  const FORM_CHIPS_MAX = 6;
  const FORM_SEP = '; ';
  let formSeq = 0;

  const isField = (f) => !!(f && f.id && f.label
    && (f.type === 'text' || (f.type === 'select' && Array.isArray(f.options) && f.options.some((o) => o && o.value != null))));
  const isForm = (form) => !!(form && typeof form === 'object' && Array.isArray(form.fields) && form.fields.some(isField));
  const optText = (o) => String(o.label != null && o.label !== '' ? o.label : o.value);

  // One field: { field, value() -> { value, label } | null, validate() -> bool (shows the error), focus() }.
  function renderField(f, uid, onPick) {
    const labelId = uid + '-l';
    const errId = uid + '-e';
    const err = h('div', { class: 'cf-err', id: errId, role: 'alert' });
    const label = (tag, attrs) => h(tag, { class: 'cf-label', id: labelId, ...attrs },
      String(f.label), f.required ? null : h('span', { class: 'opt', text: ' (необязательно)' }));
    const showError = (ctl, text) => {
      err.textContent = text || '';
      if (text) ctl.setAttribute('aria-invalid', 'true'); else ctl.removeAttribute('aria-invalid');
      return !text;
    };

    if (f.type === 'select') {
      const options = f.options.filter((o) => o && o.value != null).slice(0, 50);
      const preset = options.find((o) => String(o.value) === String(f.value ?? ''));
      if (options.length <= FORM_CHIPS_MAX) {
        let picked = preset || null;
        const group = h('div', { class: 'actions', role: 'radiogroup', 'aria-labelledby': labelId, 'aria-describedby': errId });
        const chips = options.map((o) => h('button', {
          class: 'chip opt', type: 'button', role: 'radio', text: optText(o), 'aria-checked': String(o === picked),
          onclick: () => {
            picked = o;
            chips.forEach((c, i) => c.setAttribute('aria-checked', String(options[i] === o)));
            showError(group, '');
            if (onPick) onPick();
          },
        }));
        group.append(...chips);
        return {
          node: h('div', { class: 'cf' }, label('span'), group, err),
          api: {
            field: f,
            value: () => (picked ? { value: String(picked.value), label: optText(picked) } : null),
            validate: () => showError(group, !picked && f.required ? 'Выберите вариант' : ''),
            focus: () => (chips.find((c) => c.getAttribute('aria-checked') === 'true') || chips[0]).focus(),
          },
        };
      }
      const select = h('select', { class: 'cf-select', id: uid, 'aria-describedby': errId, required: !!f.required },
        h('option', { value: '', text: 'Выберите…' }),
        ...options.map((o, i) => h('option', { value: String(i), text: optText(o), selected: o === preset })));
      select.addEventListener('change', () => { if (select.value) showError(select, ''); });
      return {
        node: h('div', { class: 'cf' }, label('label', { for: uid }), select, err),
        api: {
          field: f,
          value: () => { const o = options[Number(select.value)]; return select.value && o ? { value: String(o.value), label: optText(o) } : null; },
          validate: () => showError(select, !select.value && f.required ? 'Выберите вариант' : ''),
          focus: () => select.focus(),
        },
      };
    }

    let re = null;
    try { if (f.pattern) re = new RegExp(String(f.pattern)); } catch { re = null; }
    const digits = !!f.pattern && /^[\^$()|\\d{}0-9,]+$/.test(String(f.pattern)); // ИНН-like: numeric keyboard
    const input = h('input', {
      class: 'cf-input', id: uid, type: 'text', maxlength: '300', autocomplete: 'off', 'aria-describedby': errId,
      placeholder: f.placeholder ? String(f.placeholder) : null, inputmode: digits ? 'numeric' : null, required: !!f.required,
    });
    if (f.value != null) input.value = String(f.value);
    // A pattern checks the value without spaces: «6678 147298» is a fine ИНН.
    const clean = () => { const v = input.value.trim(); return re ? v.replace(/\s+/g, '') : v.replace(/\s+/g, ' '); };
    const check = () => {
      const v = clean();
      if (!v) return f.required ? 'Заполните поле' : '';
      return re && !re.test(v) ? String(f.error || 'Проверьте значение') : '';
    };
    input.addEventListener('blur', () => { if (input.value.trim()) showError(input, check()); });
    input.addEventListener('input', () => { if (input.getAttribute('aria-invalid')) showError(input, check()); });
    return {
      node: h('div', { class: 'cf' }, label('label', { for: uid }), input, err),
      api: {
        field: f,
        value: () => { const v = clean(); return v ? { value: v, label: v } : null; },
        validate: () => showError(input, check()),
        focus: () => input.focus(),
      },
    };
  }

  function renderForm(form) {
    const n = ++formSeq;
    const fields = form.fields.filter(isField).slice(0, 12);
    const title = form.title ? String(form.title) : '';
    const el = h('form', {
      class: 'cform', novalidate: true, 'aria-labelledby': title ? `cf${n}-t` : null, 'aria-label': title ? null : 'Форма',
    });
    if (title) el.append(h('p', { class: 'cform-title', id: `cf${n}-t`, text: title }));
    // A single choice is sent as soon as it is picked, like a quick reply.
    const auto = fields.length === 1 && fields[0].type === 'select';
    el._fields = fields.map((f, i) => {
      const { node, api } = renderField(f, `cf${n}-${i}`, auto ? () => submitForm(el) : null);
      el.append(node);
      return api;
    });
    if (!auto) el.append(h('button', { class: 'cform-go', type: 'submit', text: String(form.submitLabel || 'Отправить') }));
    el._title = title;
    el.addEventListener('submit', (e) => { e.preventDefault(); submitForm(el); });
    return el;
  }

  function submitForm(el) {
    if (el._done) return;
    const bad = el._fields.filter((f) => !f.validate());
    if (bad.length) { bad[0].focus(); announce('Проверьте поля формы'); return; }
    const chosen = el._fields.map((f) => [f.field.label, f.value()]).filter(([, v]) => v).map(([l, v]) => [String(l), v.label]);
    if (!chosen.length) return;
    lockForm(el, chosen);
    send(chosen.map(([l, v]) => `${l}: ${v}`).join(FORM_SEP));
  }

  // Read-only summary: the values sent, or a note when the answer was typed / the form was left.
  function lockForm(el, chosen, note) {
    el._done = true;
    el.className = 'cform cform-done';
    el.textContent = '';
    if (el._title) el.append(h('p', { class: 'cform-title', text: el._title }));
    if (chosen.length) el.append(h('dl', null, ...chosen.flatMap(([l, v]) => [h('dt', { text: l }), h('dd', { text: v })])));
    else el.append(h('p', { class: 'cf-note', text: note || 'Ответ — в сообщении ниже' }));
  }

  // The values of a form sent from it earlier (history reload): «Поле: значение; …» of the next visitor message.
  function answerOf(el, msg) {
    let next = msg.nextElementSibling;
    while (next && !(next.classList.contains('msg') && next.classList.contains('user'))) next = next.nextElementSibling;
    if (!next) return [];
    const sent = new Map();
    for (const part of (next.querySelector('.bubble')?.textContent || '').split(FORM_SEP)) {
      const i = part.indexOf(': ');
      if (i > 0) sent.set(part.slice(0, i).trim(), part.slice(i + 2).trim());
    }
    return el._fields.map((f) => [String(f.field.label), sent.get(String(f.field.label))]).filter(([, v]) => v);
  }

  // Only the form of the last message stays active; all (a dialog that is over): every form in scope.
  function settleForms(scope, all) {
    const last = lastMessage();
    for (const el of (scope || list).querySelectorAll('.cform:not(.cform-done)')) {
      const msg = el.closest('.msg');
      if (!all && msg === last) continue;
      const chosen = answerOf(el, msg);
      lockForm(el, chosen, all && !chosen.length ? 'Форма закрыта' : null);
    }
  }

  function messageNode(role, extraClass) {
    const r = role === 'user' ? 'user' : role === 'assistant' ? 'assistant' : 'manager';
    return h('div', { class: 'msg ' + r + (extraClass ? ' ' + extraClass : '') });
  }

  function fillMessage(msg, m) {
    msg.textContent = '';
    if (m.role !== 'user' && m.role !== 'assistant') {
      // manager message: signed with the manager's name (author: {role: "manager", name})
      const who = String((m.author && typeof m.author === 'object' ? m.author.name : m.author) || '').trim();
      msg.append(h('div', { class: 'sign', text: who || 'Менеджер' }));
    }
    const bubble = h('div', { class: 'bubble' });
    if (m.role === 'user') bubble.textContent = m.text || ''; else bubble.append(markdown(m.text));
    msg.append(bubble);
    for (const a of m.attachments || []) { const c = renderAttachment(a); if (c) msg.append(c); }
    if (m.role === 'assistant' && isForm(m.form)) { msg.classList.add('has-form'); msg.append(renderForm(m.form)); }
    if (m.role !== 'user') for (const el of renderButtons(m.buttons)) if (el) msg.append(el);
    msg.append(h('div', { class: 'meta', text: fmtTime(m.createdAt) }));
    return bubble;
  }

  function showMessage(m) {
    if (!m || !m.id || S.rendered.has(m.id)) return;
    S.rendered.add(m.id);
    if (m.role === 'user') {
      S.texts.set(m.id, m.text);
      const i = S.pending.findIndex((p) => p.id === m.id || (!p.id && p.text === m.text));
      if (i >= 0) { S.pending[i].msg.classList.remove('failed'); S.pending.splice(i, 1); return; } // our own bubble
      add(fillMessage(messageNode('user'), m).parentNode);
      return;
    }
    const draft = S.drafts.get(m.turnId);
    let msg;
    if (draft) { msg = draft.msg; msg.classList.remove('typing'); S.drafts.delete(m.turnId); }
    else msg = add(messageNode(m.role));
    msg.className = messageNode(m.role).className;
    fillMessage(msg, m);
    pruneReplies();
    settleForms();
    scrollDown(true);
    return msg;
  }

  function handoffNote(ticket) {
    return h('div', { class: 'note handoff', role: 'note' },
      'Передано менеджеру', ticket ? ', обращение № ' : '', ticket ? h('strong', { text: ticket }) : null);
  }

  function errorNote(text, retryText) {
    const note = h('div', { class: 'note err', role: 'alert' }, h('span', { text }));
    if (retryText) {
      note.append(h('button', {
        class: 'chip', type: 'button', text: 'Повторить',
        onclick: (e) => { e.currentTarget.disabled = true; note.remove(); send(retryText); },
      }));
    }
    return add(note);
  }

  function finishTurn(turnId) {
    S.done.add(turnId);
    S.active.delete(turnId);
    if (!S.active.size) setStatus(null);
  }

  // ---------- SSE events ----------
  function onEvent(type, data) {
    switch (type) {
      case 'message': {
        const fresh = !S.rendered.has(data.id); // a replayed duplicate must not bump the badge or speak again
        if (data.role === 'user') { showMessage(data); if (fresh && !S.done.has(data.id)) S.active.add(data.id); break; }
        showMessage(data);
        finishTurn(data.turnId);
        if (fresh) { if (!S.isOpen) bumpUnread(); announce(data.text || ''); }
        break;
      }
      case 'status':
        if (data.code === 'waiting_manager') { finishTurn(data.turnId); break; } // the dialog is with a manager
        S.active.add(data.turnId);
        setStatus(data.text || 'Думаю…');
        break;
      case 'text-delta': {
        let d = S.drafts.get(data.turnId);
        if (!d) {
          const msg = add(messageNode('assistant', 'typing'));
          d = { msg, bubble: msg.appendChild(h('div', { class: 'bubble' })), text: '' };
          S.drafts.set(data.turnId, d);
        }
        d.text += data.text || '';
        d.bubble.textContent = '';
        d.bubble.append(markdown(d.text));
        scrollDown();
        break;
      }
      case 'handoff': {
        const ticket = data.ticketId ? String(data.ticketId) : '';
        S.handoffs = { ...(S.handoffs || {}), [data.turnId]: ticket };
        store.set({ handoffs: S.handoffs });
        add(handoffNote(ticket));
        announce('Передано менеджеру' + (ticket ? ', обращение № ' + ticket : ''));
        break;
      }
      case 'error': {
        const d = S.drafts.get(data.turnId);
        if (d) { d.msg.remove(); S.drafts.delete(data.turnId); }
        finishTurn(data.turnId);
        errorNote(data.message || 'Не получилось ответить. Попробуйте ещё раз.', S.texts.get(data.turnId));
        announce(data.message || 'Ошибка');
        if (!S.isOpen) bumpUnread();
        break;
      }
      default: break; // unknown events are skipped by contract
    }
  }

  // ---------- event stream: fetch + ReadableStream, manual SSE parsing, resume, backoff ----------
  const stream = { ctrl: null, attempt: 0, timer: 0, watchdog: 0, retryMs: 2000 };

  function stopStream() {
    clearTimeout(stream.timer); clearTimeout(stream.watchdog);
    if (stream.ctrl) stream.ctrl.abort();
    stream.ctrl = null;
  }

  function scheduleReconnect() {
    stopStream();
    if (stream.attempt > 0) setOnline(false); // the first retry is quiet: the server may just have closed the stream
    const base = Math.min(30000, Math.max(stream.retryMs, 1000) * 2 ** Math.min(stream.attempt, 5));
    stream.attempt++;
    stream.timer = setTimeout(connect, Math.round(base * (0.7 + Math.random() * 0.6)));
  }

  function kick() { // (re)arm the watchdog: heartbeat is 15 s, silence for 45 s means a dead connection
    clearTimeout(stream.watchdog);
    stream.watchdog = setTimeout(() => scheduleReconnect(), 45000);
  }

  async function connect() {
    if (!S.conv) return;
    stopStream();
    const ctrl = new AbortController();
    stream.ctrl = ctrl;
    const conv = S.conv;
    kick(); // armed before fetch: a request that hangs without an answer is retried too
    try {
      const res = await fetch(`${cfg.api}/api/conversations/${encodeURIComponent(conv.id)}/events?lastEventId=${S.lastEventId}`, {
        headers: { Authorization: 'Bearer ' + conv.token, Accept: 'text/event-stream' },
        cache: 'no-store', signal: ctrl.signal,
      });
      if (res.status === 401 || res.status === 404) { lostConversation(); return; }
      if (!res.ok || !res.body) throw new Error('HTTP ' + res.status);
      setOnline(true);
      if (S.histNote) { S.histNote.remove(); S.histNote = null; }
      kick();
      const reader = res.body.pipeThrough(new TextDecoderStream()).getReader();
      let buf = ''; let ev = { data: [], type: '', id: null };
      for (;;) {
        const { value, done } = await reader.read();
        if (done) break;
        kick();
        buf += value;
        const lines = buf.split(/\r\n|\r|\n/);
        buf = lines.pop();
        for (const line of lines) {
          if (line === '') { // dispatch
            if (ev.id != null) { const n = Number(ev.id); if (Number.isFinite(n)) S.lastEventId = n; }
            if (ev.data.length) {
              stream.attempt = 0;
              let data = null;
              try { data = JSON.parse(ev.data.join('\n')); } catch { /* malformed — skip */ }
              if (data && typeof data === 'object') {
                try { onEvent(ev.type || 'message', data); } catch (e) { console.error('[chat-widget]', e); }
              }
            }
            ev = { data: [], type: '', id: null };
            continue;
          }
          if (line[0] === ':') continue; // comment / ping
          const i = line.indexOf(':');
          const field = i < 0 ? line : line.slice(0, i);
          let val = i < 0 ? '' : line.slice(i + 1);
          if (val[0] === ' ') val = val.slice(1);
          if (field === 'data') ev.data.push(val);
          else if (field === 'event') ev.type = val;
          else if (field === 'id') ev.id = val;
          else if (field === 'retry' && /^\d+$/.test(val)) stream.retryMs = Number(val);
        }
      }
      throw new Error('stream closed');
    } catch (e) {
      if (ctrl.signal.aborted && stream.ctrl !== ctrl) return; // replaced or stopped on purpose
      if (stream.ctrl === ctrl) scheduleReconnect();
    }
  }

  window.addEventListener('online', () => { if (S.conv && S.started) { stream.attempt = 0; connect(); } });
  window.addEventListener('offline', () => setOnline(false));

  // ---------- REST ----------
  async function api(path, opts = {}) {
    const headers = { ...(opts.body ? { 'Content-Type': 'application/json' } : {}) };
    const token = opts.token || (S.conv && opts.auth !== false ? S.conv.token : null);
    if (token) headers.Authorization = 'Bearer ' + token;
    const res = await fetch(cfg.api + path, { method: opts.method || 'GET', headers, body: opts.body, cache: 'no-store' });
    let body = null;
    try { body = await res.json(); } catch { /* empty */ }
    if (!res.ok) {
      const err = new Error((body && (body.detail || body.title)) || 'HTTP ' + res.status);
      err.status = res.status;
      err.code = body && body.code; // e.g. conversation_ended (409)
      err.retryAfter = Number(res.headers.get('Retry-After')) || 0;
      throw err;
    }
    return body;
  }

  // Drops the current dialog: the stream, the stored token and everything on screen.
  function clearDialog() {
    stopStream();
    S.epoch++;
    store.set({ conv: null, handoffs: null, prev: null });
    Object.assign(S, { conv: null, creating: null, lastEventId: 0, handoffs: {}, pending: [], histNote: null });
    S.rendered.clear(); S.drafts.clear(); S.texts.clear(); S.active.clear(); S.done.clear();
    list.textContent = '';
    setStatus(null); setOnline(true);
  }

  function lostConversation() { // token rejected or conversation gone: the old messages go, a new dialog starts
    if (!S.conv) return;
    clearDialog();
    add(h('div', { class: 'note', role: 'note', text: 'Прошлый диалог больше недоступен — начнём новый.' }));
    greet();
  }

  // ---------- ended dialogs: the previous one stays above a «Новый диалог» separator ----------
  function separator(iso) {
    return h('div', { class: 'sep', role: 'separator', text: 'Новый диалог · ' + fmtDate(iso) });
  }

  // A message of a dialog that is over: shown as is, without quick replies (they would go to the new dialog).
  function archivedMessage(m) {
    const msg = messageNode(m.role);
    fillMessage(msg, m);
    msg.querySelectorAll('.actions.replies').forEach((el) => el.remove());
    return msg;
  }

  // The previous dialog (only the one right before the current) is loaded into box at the top of the list.
  async function loadPrevious(prev, box) {
    try {
      const hist = await api(`/api/conversations/${encodeURIComponent(prev.id)}/messages`, { token: prev.token });
      if (!box.isConnected) return; // the screen was cleared meanwhile
      if (!hist.messages.length) { box.remove(); return; }
      const handoffs = prev.handoffs || {};
      for (const m of hist.messages) {
        if (m.role !== 'user' && m.turnId in handoffs) box.append(handoffNote(handoffs[m.turnId]));
        box.append(archivedMessage(m));
      }
      settleForms(box, true);
      box.append(separator(prev.at));
      scrollDown(true);
    } catch (e) {
      if (e.status === 401 || e.status === 404) store.set({ prev: null });
      box.remove();
    }
  }

  // The current dialog is over (409 conversation_ended, endedAt in the history, or «Новый диалог»): its messages stay on
  // screen above a separator and it is remembered as the previous one; the next message creates a new conversation.
  // manual («Новый диалог»): late answers of the old dialog are dropped (epoch) and the greeting is shown. Otherwise
  // (the server ended it) messages still being sent move below the separator — send() re-sends them to the new one.
  function archiveDialog(manual) {
    const old = S.conv;
    stopStream();
    if (manual) S.epoch++;
    for (const d of S.drafts.values()) d.msg.remove();
    list.querySelectorAll('.actions.replies').forEach((el) => el.remove());
    settleForms(list, true);
    const moving = manual ? [] : S.pending.map((p) => p.msg).filter((m) => m.parentNode === list);
    const prev = old ? { id: old.id, token: old.token, handoffs: S.handoffs || {}, at: new Date().toISOString() } : undefined;
    store.set({ conv: null, handoffs: null, ...(prev ? { prev } : {}) });
    Object.assign(S, { conv: null, creating: null, lastEventId: 0, handoffs: {}, histNote: null, pending: manual ? [] : S.pending });
    S.rendered.clear(); S.drafts.clear(); S.texts.clear(); S.active.clear(); S.done.clear();
    setStatus(null); setOnline(true);
    const sep = separator();
    if (moving.length) list.insertBefore(sep, moving[0]); else add(sep);
    if (manual) greet();
    scrollDown(true);
  }

  async function start() {
    if (S.started) return;
    S.started = true;
    const epoch = S.epoch;
    const saved = store.get();
    S.handoffs = saved.handoffs || {};
    let prevBox = null;
    if (saved.prev && saved.prev.id && saved.prev.token) {
      prevBox = h('div', { class: 'prev' });
      list.prepend(prevBox);
      loadPrevious(saved.prev, prevBox);
    }
    if (!(saved.conv && saved.conv.id && saved.conv.token)) { greet(); return; }
    const conv = S.conv = saved.conv;
    try {
      const hist = await api(`/api/conversations/${encodeURIComponent(conv.id)}/messages`);
      if (epoch !== S.epoch || S.conv !== conv) return; // a new dialog was started meanwhile
      // messages sent while the history was loading stay below it
      const tail = [...list.childNodes].filter((n) => n !== statusRow && n !== prevBox);
      tail.forEach((n) => n.remove());
      if (hist.endedAt) {
        // Ended while the visitor was away: it becomes the previous dialog (the older one is no longer shown).
        if (prevBox) prevBox.remove();
        const box = h('div', { class: 'prev' });
        for (const m of hist.messages) {
          if (m.role !== 'user' && m.turnId in S.handoffs) box.append(handoffNote(S.handoffs[m.turnId]));
          box.append(archivedMessage(m));
        }
        settleForms(box, true);
        list.prepend(box);
        const at = new Date().toISOString();
        store.set({ conv: null, handoffs: null, prev: { id: conv.id, token: conv.token, handoffs: S.handoffs, at } });
        Object.assign(S, { conv: null, handoffs: {} });
        if (hist.messages.length) box.append(separator(at));
        if (tail.length) tail.forEach(add); else greet();
        return;
      }
      if (!hist.messages.length) greet();
      for (const m of hist.messages) {
        const msg = showMessage(m);
        // handoff events are not in the history: the widget remembers their tickets per turn
        if (msg && m.turnId in S.handoffs) list.insertBefore(handoffNote(S.handoffs[m.turnId]), msg);
      }
      tail.forEach(add);
      if (tail.length) settleForms();
      S.lastEventId = Math.max(S.lastEventId, Number(hist.lastEventId) || 0);
      connect();
    } catch (e) {
      if (epoch !== S.epoch || S.conv !== conv) return;
      if (e.status === 401 || e.status === 404) { lostConversation(); return; }
      // The server keeps every event: the stream from the first one restores the dialog, and new answers keep coming.
      S.histNote = errorNote('Не удалось загрузить историю — восстанавливаю…');
      S.lastEventId = 0;
      connect();
    }
  }

  function greet() {
    const msg = add(messageNode('assistant', 'greeting'));
    msg.append(h('div', { class: 'bubble', text: cfg.greeting }));
    if (cfg.suggestions.length) {
      msg.append(h('div', { class: 'actions replies' },
        ...cfg.suggestions.map((s) => h('button', { class: 'chip reply', type: 'button', text: s, onclick: () => send(s) }))));
    }
  }

  function ensureConversation() {
    if (S.conv) return Promise.resolve(S.conv);
    if (!S.creating) {
      const epoch = S.epoch;
      S.creating = api('/api/conversations', { method: 'POST', auth: false }).then((c) => {
        if (epoch !== S.epoch) throw Object.assign(new Error('dialog reset'), { stale: true });
        S.conv = { id: c.id, token: c.token };
        S.lastEventId = 0;
        store.set({ conv: S.conv, handoffs: {} });
        S.handoffs = {};
        connect();
        return S.conv;
      }).finally(() => { if (epoch === S.epoch) S.creating = null; });
    }
    return S.creating;
  }

  function submit() {
    const text = input.value.trim();
    if (!text) return;
    input.value = '';
    autosize();
    sendBtn.disabled = true;
    send(text);
    input.focus();
  }

  async function send(raw) {
    const text = String(raw).trim().slice(0, MAX_LEN);
    if (!text) return;
    list.querySelectorAll('.actions.replies').forEach((el) => { el.hidden = true; });
    const msg = add(messageNode('user'));
    fillMessage(msg, { role: 'user', text });
    settleForms(); // a typed answer closes the form above it too
    const p = { text, msg, id: null };
    S.pending.push(p);
    setStatus('Отправляю…');
    const epoch = S.epoch;
    try {
      let r = null;
      for (let attempt = 0; !r; attempt++) {
        const conv = await ensureConversation();
        if (epoch !== S.epoch) return;
        try {
          r = await api(`/api/conversations/${encodeURIComponent(conv.id)}/messages`, {
            method: 'POST', body: JSON.stringify({ text }), token: conv.token,
          });
        } catch (e) {
          // The dialog ended (a day of silence): it moves above the separator and the text goes to a new one, once.
          if (e.code !== 'conversation_ended' || attempt > 0 || epoch !== S.epoch) throw e;
          if (S.conv && S.conv.id === conv.id) archiveDialog(false);
        }
      }
      if (epoch !== S.epoch) return; // «новый диалог» was pressed while sending: the answer belongs to the old one
      S.texts.set(r.messageId, text);
      if (S.rendered.has(r.messageId)) return; // echo already matched this bubble
      p.id = r.messageId;
      if (S.done.has(r.messageId)) { if (!S.active.size) setStatus(null); return; } // already answered / with the manager
      S.active.add(r.messageId);
      if (statusRow.lastChild.textContent === 'Отправляю…') setStatus('Думаю…');
    } catch (e) {
      if (e.stale || epoch !== S.epoch) return;
      const i = S.pending.indexOf(p);
      if (i >= 0) S.pending.splice(i, 1);
      msg.classList.add('failed');
      if (!S.active.size) setStatus(null);
      const lost = e.status === 401 || e.status === 404;
      if (lost) lostConversation();
      const why = lost ? 'Сообщение не отправлено: диалог устарел. Нажмите «Повторить» — оно уйдёт в новый.'
        : e.status === 429
        ? `Слишком много сообщений подряд. Попробуйте через ${e.retryAfter || 30} с.`
        : e.status === 400 ? 'Сообщение не отправлено: ' + e.message
          : 'Сообщение не отправлено — нет связи с сервером.';
      errorNote(why, e.status === 400 ? null : text);
    }
  }

  // «Новый диалог»: the current dialog stays above the separator, like one the server ended.
  function resetConversation() {
    if (S.conv || S.creating) archiveDialog(true);
    input.focus();
  }

  // ---------- open / close, focus trap ----------
  let returnFocus = null;
  function bumpUnread() {
    S.unread++;
    badge.textContent = S.unread > 9 ? '9+' : String(S.unread);
    badge.hidden = false;
    launcher.setAttribute('aria-label', `Открыть чат с консультантом, новых сообщений: ${S.unread}`);
  }

  // auto: reopened after a reload / data-open — the focus stays where the visitor is (no focus theft from the site).
  function open(auto) {
    if (S.isOpen) return;
    S.isOpen = true;
    returnFocus = auto === true ? null : document.activeElement;
    panel.hidden = false;
    root.classList.add('open');
    launcher.setAttribute('aria-expanded', 'true');
    launcher.setAttribute('aria-label', 'Закрыть чат');
    S.unread = 0; badge.hidden = true;
    tabStore.set(true);
    start();
    scrollDown(true);
    if (auto !== true) setTimeout(() => input.focus({ preventScroll: true }), 30);
  }

  function close() {
    if (!S.isOpen) return;
    S.isOpen = false;
    panel.hidden = true;
    root.classList.remove('open');
    launcher.setAttribute('aria-expanded', 'false');
    launcher.setAttribute('aria-label', 'Открыть чат с консультантом');
    tabStore.set(false);
    const back = returnFocus && returnFocus !== document.body && returnFocus !== host && returnFocus.isConnected
      ? returnFocus : launcher;
    if (back === launcher) launcher.focus(); else back.focus({ preventScroll: true });
  }

  function toggle() { if (S.isOpen) close(); else open(); }

  panel.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') { e.stopPropagation(); close(); return; }
    if (e.key !== 'Tab') return;
    const items = [...panel.querySelectorAll('button:not([disabled]), a[href], textarea, input, select, [tabindex="0"]')]
      .filter((el) => el.offsetParent !== null || el === input);
    if (!items.length) return;
    const first = items[0]; const lastEl = items[items.length - 1];
    const active = shadow.activeElement;
    if (e.shiftKey && (active === first || !panel.contains(active))) { e.preventDefault(); lastEl.focus(); }
    else if (!e.shiftKey && (active === lastEl || !panel.contains(active))) { e.preventDefault(); first.focus(); }
  });

  // ---------- mount ----------
  function mount() {
    (document.body || document.documentElement).append(host);
    if (cfg.openOnLoad || tabStore.get()) open(true);
  }
  if (document.body) mount(); else document.addEventListener('DOMContentLoaded', mount, { once: true });

  window.SoftlineChat = Object.freeze({ open: () => open(), close, __ready: true });
})();
