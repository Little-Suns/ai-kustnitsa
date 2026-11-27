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
/** Form under an assistant message (T-544): the client fills it in the widget and sends it as an ordinary message. */
export interface ChatFormOption { value: string; label: string }
export interface ChatFormField {
  id: string
  label: string
  type: 'select' | 'text' | string
  required: boolean
  options?: ChatFormOption[] | null
  pattern?: string | null
  error?: string | null
  placeholder?: string | null
  value?: string | null
}
export interface ChatForm { id: string; title?: string | null; fields: ChatFormField[]; submitLabel: string }

export type MessageRole = 'user' | 'assistant' | 'manager'

export interface Message {
  id: string
  turnId: string | null
  role: MessageRole
  text: string
  buttons: ChatButton[] | null
  attachments: Attachment[] | null
  form?: ChatForm | null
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

/** Every dialog, handed off or not (GET /conversations). `ticket` — the latest ticket of the dialog. */
export interface ConversationSummary {
  conversationId: string
  createdAt: string
  /** Set when the dialog is over (`idle`: no messages for Conversations:IdleEndHours); null — still going. */
  endedAt: string | null
  endReason: string | null
  lastMessageAt: string
  messageCount: number
  firstUserText: string | null
  lastText: string | null
  lastRole: MessageRole | null
  quoteCount: number
  ticket: Ticket | null
}

export type ConversationFilter = 'agent' | 'tickets' | 'quotes' | 'ended' | 'all'

export interface ConversationList {
  items: ConversationSummary[]
  total: number
  counts: Partial<Record<ConversationFilter, number>>
}

export interface ConversationCard {
  conversation: ConversationSummary
  messages: Message[]
  quotes: Attachment[]
  tickets: Ticket[]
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
  /** Dialogs that ended in the period, and of them never handed off to a manager. */
  ended: number
  closedWithoutHuman: number
  /** closedWithoutHuman / ended; null — no dialog ended in the period. */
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

export interface LoginResult { expiresAt: string; name: string }

// «База знаний»: articles the knowledge service learned from resolved dialogs (docs/knowledge-learning.md).

export type KbArticleStatus = 'active' | 'hidden'
export type KbReviewStatus = 'pending' | 'accepted' | 'rejected'

export interface KbArticle {
  id: number
  url: string
  question: string
  answer: string
  status: KbArticleStatus
  /** ticket | dialog */
  sourceKind: string
  /** ticket number (H-0001) or conversation id */
  sourceRef: string
  conversationId: string | null
  /** every ticket / dialog merged into the article: ticket:H-0001, dialog:<id> */
  sources: string[]
  mergedCount: number
  createdAt: string
  updatedAt: string
  hiddenAt: string | null
  hiddenBy: string | null
}

export interface KbReview {
  id: number
  question: string
  answer: string
  sourceKind: string
  sourceRef: string
  conversationId: string | null
  conflictUrl: string
  conflictTitle: string
  conflictText: string
  reason: string
  status: KbReviewStatus
  articleId: number | null
  createdAt: string
  resolvedAt: string | null
  resolvedBy: string | null
}

export interface KbStatus {
  enabled: boolean
  disabledReason: string | null
  counts: { activeArticles: number; hiddenArticles: number; pendingReviews: number; processed: number; failed: number }
}
