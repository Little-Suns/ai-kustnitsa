import type { ReactNode } from 'react'
import { cx } from '../ui'
import { safeHref } from '../lib/format'

// The subset the chat widget renders (widget/widget.js, markdown()): **bold** / __bold__, `code`, [text](url), bare urls,
// «- » / «1. » lists, «# » headings as bold paragraphs, paragraphs and line breaks. Built as React elements: text is
// never parsed as HTML; links only http(s).
const INLINE = /\*\*([^*]+?)\*\*|__([^_]+?)__|`([^`\n]+)`|\[([^\]\n]+)\]\(([^)\s]+)\)|(https?:\/\/[^\s<>"]*[^\s<>".,;:!?)\]'»])/g

function A({ href, children }: { href: string; children: ReactNode }) {
  return <a href={href} target="_blank" rel="noopener noreferrer" className="text-accent hover:underline break-words">{children}</a>
}

function inline(text: string, key = ''): ReactNode[] {
  const out: ReactNode[] = []
  const re = new RegExp(INLINE.source, 'g') // fresh: inline() recurses
  let last = 0
  let i = 0
  for (let m: RegExpExecArray | null; (m = re.exec(text));) {
    if (m.index > last) out.push(text.slice(last, m.index))
    const k = `${key}.${i++}`
    if (m[1] != null || m[2] != null) out.push(<strong key={k} className="font-semibold">{inline(m[1] ?? m[2], k)}</strong>)
    else if (m[3] != null) out.push(<code key={k} className="font-mono text-meta bg-raised rounded-xs px-1">{m[3]}</code>)
    else if (m[4] != null) {
      const href = safeHref(m[5])
      out.push(href ? <A key={k} href={href}>{inline(m[4], k)}</A> : m[0]) // unsafe scheme: plain text
    } else {
      const href = safeHref(m[6])
      out.push(href ? <A key={k} href={href}>{m[6]}</A> : m[6])
    }
    last = re.lastIndex
  }
  if (last < text.length) out.push(text.slice(last))
  return out
}

type Block =
  | { kind: 'p'; lines: string[] }
  | { kind: 'h'; text: string }
  | { kind: 'ul' | 'ol'; items: string[] }

function blocks(src: string): Block[] {
  const out: Block[] = []
  let para: Extract<Block, { kind: 'p' }> | null = null
  let list: Extract<Block, { kind: 'ul' | 'ol' }> | null = null
  for (const raw of src.replace(/\r\n?/g, '\n').split('\n')) {
    const line = raw.trimEnd()
    const ul = /^\s*[-*•]\s+(.*)$/.exec(line)
    const ol = /^\s*\d+[.)]\s+(.*)$/.exec(line)
    if (ul || ol) {
      const kind = ul ? 'ul' : 'ol'
      if (!list || list.kind !== kind) out.push((list = { kind, items: [] }))
      list.items.push((ul || ol)![1])
      para = null
    } else if (!line.trim()) {
      para = null
      list = null
    } else {
      list = null
      const head = /^#{1,6}\s+(.*)$/.exec(line)
      if (head) {
        para = null
        out.push({ kind: 'h', text: head[1] })
      } else if (para) para.lines.push(line)
      else out.push((para = { kind: 'p', lines: [line] }))
    }
  }
  return out
}

export function Markdown({ text, className }: { text: string | null | undefined; className?: string }) {
  return (
    <div className={cx('flex flex-col gap-2 min-w-0', className)}>
      {blocks(String(text ?? '')).map((b, i) => {
        const k = String(i)
        switch (b.kind) {
          case 'h':
            return <p key={k}><strong className="font-semibold">{inline(b.text, k)}</strong></p>
          case 'ul':
            return <ul key={k} className="list-disc pl-5 flex flex-col gap-0.5">{b.items.map((it, j) => <li key={j}>{inline(it, `${k}.${j}`)}</li>)}</ul>
          case 'ol':
            return <ol key={k} className="list-decimal pl-5 flex flex-col gap-0.5">{b.items.map((it, j) => <li key={j}>{inline(it, `${k}.${j}`)}</li>)}</ol>
          default:
            return <p key={k}>{b.lines.flatMap((l, j) => (j === 0 ? inline(l, `${k}.${j}`) : [<br key={`${k}.br${j}`} />, ...inline(l, `${k}.${j}`)]))}</p>
        }
      })}
    </div>
  )
}
