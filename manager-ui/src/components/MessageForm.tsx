import { ClipboardList } from 'lucide-react'
import type { ChatForm } from '../api/types'

// The form the client was shown under an assistant message (T-544), as a compact read-only list of the asked fields:
// what was asked and with which choices. The client's answer is the next message of the dialog.
export function MessageForm({ form }: { form: ChatForm }) {
  const fields = form.fields?.filter((f) => f && f.label) ?? []
  if (fields.length === 0) return null
  return (
    <div className="mt-1.5 max-w-full rounded-pop border border-dashed border-line px-3 py-2 text-micro" aria-label="Форма, показанная клиенту">
      <div className="flex items-center gap-1.5 text-fg-2 font-medium mb-1">
        <ClipboardList size={13} className="shrink-0" />
        <span>{form.title ? `Форма: ${form.title}` : 'Форма'}</span>
      </div>
      <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-0.5">
        {fields.map((f) => (
          <div key={f.id} className="contents">
            <dt className="text-fg-3">{f.label}{f.required ? '' : ' (необяз.)'}</dt>
            <dd className="text-fg-2 break-words min-w-0">
              {f.options?.length
                ? f.options.map((o) => o.label || o.value).join(' / ')
                : f.value || f.placeholder || 'текст'}
            </dd>
          </div>
        ))}
      </dl>
    </div>
  )
}
