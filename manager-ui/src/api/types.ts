// Shapes of the chat-gateway manager API (docs/manager-api.md).

export type TicketStatus = 'open' | 'in_progress' | 'answered' | 'returned_to_agent' | 'closed'
export type HandoffReason =
  | 'no_price' | 'public_procurement' | 'special_terms' | 'complaint' | 'human_requested' | 'not_found' | 'other'

export interface Ticket {
  ticketId: string
  conversationId: string
  status: TicketStatus
  reason: HandoffReason | string
  summary: string
  slots: Record<string, unknown> | null
  managerName: string | null
  awaitingManager: boolean
  createdAt: string
  updatedAt: string
  takenAt: string | null
  answeredAt: string | null
  closedAt: string | null
  lastClientMessageAt: string | null
  lastManagerMessageAt: string | null
}

export interface TicketList {
  items: Ticket[]
  total: number
  counts: Partial<Record<TicketStatus, number>>
}

export interface Attachment { name: string; url: string; contentType?: string | null; size?: number | null }
export interface ChatButton { type: string; label: string; value?: string | null; url?: string | null }

export type MessageRole = 'user' | 'assistant' | 'manager'

export interface Message {
  id: string
  turnId: string | null
  role: MessageRole
  text: string
  buttons: ChatButton[] | null
  attachments: Attachment[] | null
  createdAt: string
  author?: { role: string; name: string | null } | null
}

export interface ToolCall {
  step: number
  tool: string
  input: unknown
  output: string | null
  status: string
  durationMs: number | null
  createdAt: string
}

export interface JournalTurn {
  turnId: string
  userText: string | null
  outcome: string | null
  steps: number | null
  modelCalls: number | null
  inputTokens: number | null
  outputTokens: number | null
  totalTokens: number | null
  cost: number | null
  model: string | null
  priceCheck: string | null
  sources: string[] | null
  error: string | null
  durationMs: number | null
  createdAt: string
  toolCalls: ToolCall[] | null
}

export interface Journal {
  conversationId: string
  state: { slots?: Record<string, unknown> | null; [k: string]: unknown } | null
  turns: JournalTurn[]
  totalTokens: number | null
  cost: number | null
}

export interface TicketCard {
  ticket: Ticket
  messages: Message[]
  quotes: Attachment[]
  otherTickets: Ticket[]
  journal: Journal | null
}

export interface TicketActionResult { ticket: Ticket; message: Message | null }

export interface Metrics {
  from: string
  to: string
  utcOffsetHours: number
  conversations: number
  handedOff: number
  tickets: number
  withoutHumanShare: number | null
  handoffReasons: Record<string, number>
  ticketsByStatus: Record<string, number>
  quotesCreated: number | null
  agentTurns: number | null
  tokens: { input: number; output: number; total: number } | null
  cost: number | null
  savedHours: number | null
  formula: { minutesPerConversation: number; minutesPerQuote: number; text: string }
  days: { date: string; conversations: number; tickets: number }[]
}

export interface LoginResult { token: string; expiresAt: string; name: string }
