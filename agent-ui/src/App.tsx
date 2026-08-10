import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { useIsAuthenticated, useMsal } from '@azure/msal-react'
import { InteractionStatus } from '@azure/msal-browser'
import { AgentApi } from './api/agentApi'
import type { ConversationSummary, MessageRecord, PayloadRef, ProgressEvent } from './api/agentApi'
import { isAuthConfigured, loginRequest } from './auth/authConfig'
import { SettingsModal } from './components/SettingsModal'
import { ConfirmDialog } from './components/ConfirmDialog'

function textFromBody(body: PayloadRef): string {
  if (body.kind === 'inline' && body.inline) {
    return body.inline
  }

  if (body.blobUri) {
    return `${body.contentType || 'blob'} content stored at ${body.blobUri}`
  }

  return body.contentType ? `[${body.contentType}]` : '[unavailable]'
}

function prettyTime(value: string): string {
  if (!value) {
    return ''
  }

  const date = new Date(value)
  if (Number.isNaN(date.getTime())) {
    return value
  }

  return new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeStyle: 'short' }).format(date)
}

function turnIdOf(messageId: string): string {
  return messageId.replace(/-(assistant|user)$/, '')
}

// Optimistic per-conversation turn state: the echoed user text and the assistant-message count at
// submit time, used to detect when the durable reply lands for that specific conversation.
type PendingTurn = { userText: string; baseline: number }

const PROGRESS_COLORS: Record<ProgressEvent['kind'], string> = {
  milestone: 'var(--accent)',
  reasoning: 'var(--text-subtle)',
  tool: '#f59e0b',
  plan: '#22c55e',
}

function progressLabel(event: ProgressEvent): string {
  switch (event.kind) {
    case 'tool':
      return `${event.toolName ?? 'tool'}${event.phase ? ` — ${event.phase}` : ''}`
    case 'plan':
      return `Plan: ${event.text ?? ''}`
    case 'reasoning':
      return event.text ?? ''
    default:
      return event.text ?? ''
  }
}

// The server emits a generic "Working on your request" milestone at the start of every turn. It
// carries no step-level detail, so it is filtered from the activity feed: the animated in-flight
// indicator already communicates "working", and on a finished turn it would render as a lone,
// meaningless "Activity · 1 step".
function isGenericMilestone(event: ProgressEvent): boolean {
  return event.kind === 'milestone' && (event.text ?? '').trim().toLowerCase() === 'working on your request'
}

function ProgressFeed({ events }: { events: ProgressEvent[] }) {
  return (
    <ul className="space-y-1.5">
      {events.map((event) => (
        <li key={event.id} className="flex items-start gap-2 text-xs leading-relaxed">
          <span
            aria-hidden
            className="mt-1.5 inline-flex h-1.5 w-1.5 shrink-0 rounded-full"
            style={{ background: PROGRESS_COLORS[event.kind] }}
          />
          <span
            className={event.kind === 'reasoning' ? 'italic' : ''}
            style={{ color: event.kind === 'reasoning' ? 'var(--text-muted)' : 'var(--text)' }}
          >
            {event.kind === 'tool' ? (
              <span className="font-medium" style={{ color: 'var(--text)' }}>
                {progressLabel(event)}
              </span>
            ) : (
              progressLabel(event)
            )}
          </span>
        </li>
      ))}
    </ul>
  )
}

function initialsOf(value: string): string {
  const parts = value.trim().split(/\s+/).filter(Boolean)
  if (parts.length === 0) {
    return '?'
  }
  if (parts.length === 1) {
    return parts[0].slice(0, 2).toUpperCase()
  }
  return (parts[0][0] + parts[parts.length - 1][0]).toUpperCase()
}

function MicrosoftLogo() {
  return (
    <svg viewBox="0 0 21 21" aria-hidden className="h-4 w-4">
      <rect x="1" y="1" width="9" height="9" fill="#f25022" />
      <rect x="11" y="1" width="9" height="9" fill="#7fba00" />
      <rect x="1" y="11" width="9" height="9" fill="#00a4ef" />
      <rect x="11" y="11" width="9" height="9" fill="#ffb900" />
    </svg>
  )
}

function SparkIcon({ size = 18 }: { size?: number }) {
  // Saturn-style "Orbit" mark: the ring passes behind the planet at the top and
  // in front at the bottom. A knockout gap keeps the front ring visually separated
  // from the planet. Monochrome via currentColor — inherits the theme palette.
  const uid = useId()
  const back = `${uid}-back`
  const front = `${uid}-front`
  const planet = `${uid}-planet`
  const ring = { cx: 12, cy: 12, rx: 9.4, ry: 3.3, transform: 'rotate(-25 12 12)' }
  return (
    <svg viewBox="0 0 24 24" width={size} height={size} fill="none" aria-hidden>
      <defs>
        <mask id={back}>
          <rect width="24" height="24" fill="#000" />
          <rect x="-6" y="-6" width="36" height="18" fill="#fff" transform="rotate(-25 12 12)" />
        </mask>
        <mask id={front}>
          <rect width="24" height="24" fill="#000" />
          <rect x="-6" y="12" width="36" height="18" fill="#fff" transform="rotate(-25 12 12)" />
        </mask>
        <mask id={planet}>
          <rect width="24" height="24" fill="#fff" />
          <ellipse {...ring} fill="none" stroke="#000" strokeWidth="3.2" mask={`url(#${front})`} />
        </mask>
      </defs>
      {/* ring — back (upper) arc, drawn behind the planet */}
      <ellipse {...ring} stroke="currentColor" strokeWidth="1.7" fill="none" mask={`url(#${back})`} />
      {/* planet with a knocked-out gap where the front ring crosses */}
      <circle cx="12" cy="12" r="6" fill="currentColor" mask={`url(#${planet})`} />
      {/* ring — front (lower) arc, drawn over the planet */}
      <ellipse {...ring} stroke="currentColor" strokeWidth="1.7" fill="none" mask={`url(#${front})`} />
    </svg>
  )
}

function PlusIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" aria-hidden>
      <path d="M12 5v14M5 12h14" />
    </svg>
  )
}

function TrashIcon() {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <path d="M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3" />
    </svg>
  )
}

function SendIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <path d="M6 12h13M13 6l6 6-6 6" />
    </svg>
  )
}

function MenuIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" aria-hidden>
      <path d="M4 6h16M4 12h16M4 18h16" />
    </svg>
  )
}

function CloseIcon() {
  return (
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" aria-hidden>
      <path d="M6 6l12 12M18 6 6 18" />
    </svg>
  )
}

function SignOutIcon() {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4M16 17l5-5-5-5M21 12H9" />
    </svg>
  )
}

function SettingsIcon() {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <circle cx="12" cy="12" r="3" />
      <path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1Z" />
    </svg>
  )
}

function HistoryIcon() {
  return (
    <svg viewBox="0 0 24 24" width="12" height="12" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <path d="M3 3v5h5" />
      <path d="M3.05 13A9 9 0 1 0 6 5.3L3 8" />
      <path d="M12 7v5l4 2" />
    </svg>
  )
}

function ArrowDownIcon() {
  return (
    <svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <path d="M12 5v14M19 12l-7 7-7-7" />
    </svg>
  )
}

function SignInScreen({
  onSignIn,
  busy,
  error,
}: {
  onSignIn: () => void
  busy: boolean
  error: string | null
}) {
  // The login page is always presented in the Daylight theme + Carbon design,
  // regardless of the user's saved preference. The prior selection is restored
  // (from the DOM snapshot) once the user signs in and this screen unmounts.
  useEffect(() => {
    const root = document.documentElement
    const prevTheme = root.getAttribute('data-theme')
    const prevDesign = root.getAttribute('data-design')
    root.setAttribute('data-theme', 'daylight')
    root.setAttribute('data-design', 'carbon')
    return () => {
      if (prevTheme) {
        root.setAttribute('data-theme', prevTheme)
      }
      if (prevDesign) {
        root.setAttribute('data-design', prevDesign)
      }
    }
  }, [])

  return (
    <main className="app-shell relative flex items-center justify-center overflow-hidden p-4 sm:p-8">
      <div className="login-orbits" aria-hidden>
        <div className="login-orbits__field h-[860px] w-[860px]">
          <span className="login-core" />
          <div className="login-orbit login-orbit--spin h-[260px] w-[260px]" style={{ animationDuration: '18s' }}>
            <span className="login-orbit__node" />
          </div>
          <div className="login-orbit login-orbit--rev h-[440px] w-[440px]" style={{ animationDuration: '27s' }}>
            <span className="login-orbit__node login-orbit__node--sm" />
          </div>
          <div className="login-orbit login-orbit--spin h-[640px] w-[640px]" style={{ animationDuration: '38s' }}>
            <span className="login-orbit__node" />
          </div>
          <div className="login-orbit login-orbit--rev h-[860px] w-[860px]" style={{ animationDuration: '52s' }}>
            <span className="login-orbit__node login-orbit__node--sm" />
          </div>
        </div>
      </div>
      <section className="panel relative z-10 grid w-full max-w-5xl overflow-hidden rounded-3xl md:grid-cols-[1.05fr_1fr]">
        <div
          className="relative hidden flex-col justify-between overflow-hidden p-10 md:flex"
          style={{ background: 'linear-gradient(150deg, var(--user-from), var(--user-to))', color: 'var(--user-text)' }}
        >
          <div
            aria-hidden
            className="pointer-events-none absolute -right-16 -top-16 h-64 w-64 rounded-full opacity-30"
            style={{ background: 'radial-gradient(circle, rgba(255,255,255,0.6), transparent 65%)' }}
          />
          <div className="relative">
            <div className="flex items-center gap-2.5">
              <SparkIcon size={30} />
              <span className="text-sm font-semibold uppercase leading-none tracking-[0.2em] opacity-90">
                Orbit v0.1 | Powered by HELM
              </span>
            </div>
            <h1 className="mt-10 text-4xl leading-tight font-semibold">
              Your long-running AI agent — durable across days, resumable in an instant.
            </h1>
          </div>
        </div>

        <div className="flex items-center p-7 sm:p-10">
          <div className="w-full space-y-7">
            <div className="flex items-center md:hidden">
              <span className="brand-mark h-10 w-10 rounded-2xl">
                <SparkIcon size={20} />
              </span>
            </div>

            <div>
              <p className="text-xs font-semibold tracking-[0.2em] uppercase" style={{ color: 'var(--accent)' }}>
                Welcome back
              </p>
              <h2 className="mt-2 text-3xl leading-tight font-semibold">Sign in to continue</h2>
            </div>

            {!isAuthConfigured ? (
              <div className="danger-note rounded-2xl px-4 py-4 text-sm">
                <p className="font-semibold">Authentication is not configured.</p>
                <p className="mt-1">
                  Set <code className="font-mono">VITE_ENTRA_CLIENT_ID</code>, <code className="font-mono">VITE_ENTRA_TENANT_ID</code>,
                  and <code className="font-mono">VITE_API_SCOPE</code> in <code className="font-mono">.env.local</code>, then restart
                  the dev server.
                </p>
              </div>
            ) : (
              <button
                type="button"
                onClick={onSignIn}
                disabled={busy}
                className="btn-primary flex w-full items-center justify-center gap-3 rounded-2xl px-4 py-3.5 text-sm font-semibold"
              >
                <MicrosoftLogo />
                {busy ? 'Signing in…' : 'Sign in with Microsoft'}
              </button>
            )}

            {error ? <p className="danger-note rounded-2xl px-4 py-3 text-sm">{error}</p> : null}
          </div>
        </div>
      </section>
    </main>
  )
}

function App() {
  const { instance, accounts, inProgress } = useMsal()
  const isAuthenticated = useIsAuthenticated()
  const account = accounts[0] ?? null

  const [conversations, setConversations] = useState<ConversationSummary[]>([])
  const [selectedConversationId, setSelectedConversationId] = useState<string | null>(null)
  const [messages, setMessages] = useState<MessageRecord[]>([])
  const [draftMessage, setDraftMessage] = useState('')
  const [isSidebarOpen, setIsSidebarOpen] = useState(false)
  const [isSettingsOpen, setIsSettingsOpen] = useState(false)
  const [pendingDelete, setPendingDelete] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)
  const [sending, setSending] = useState(false)
  const [status, setStatus] = useState('Loading your conversations…')
  const [error, setError] = useState<string | null>(null)
  const [pendingByConversation, setPendingByConversation] = useState<Record<string, PendingTurn>>({})
  // Progress is kept per conversation so switching views never tears down or races another
  // conversation's activity feed. Each event is filed under its own conversationId, so a late
  // response can only ever update the correct bucket — cross-conversation bleed is impossible.
  const [progressByConversation, setProgressByConversation] = useState<Record<string, ProgressEvent[]>>({})
  const [isAtBottom, setIsAtBottom] = useState(true)
  const [showNewMessages, setShowNewMessages] = useState(false)
  const transcriptEndRef = useRef<HTMLDivElement | null>(null)
  const scrollContainerRef = useRef<HTMLDivElement | null>(null)
  const lastMessageCountRef = useRef(0)
  const lastPendingTextRef = useRef<string | null>(null)
  const messagesRef = useRef<MessageRecord[]>([])
  // Per-conversation progress cursor (last seq fetched) so each conversation resumes its own feed.
  const progressCursorRef = useRef<Record<string, number>>({})

  const api = useMemo(
    () => (account ? new AgentApi(instance, account) : null),
    [instance, account],
  )

  const selectedConversation = useMemo(
    () => (conversations ?? []).find((conversation) => conversation.conversationId === selectedConversationId) ?? null,
    [conversations, selectedConversationId],
  )

  // The optimistic "working" indicator is scoped to the conversation that started the turn so it
  // never leaks into another conversation the user switches to while turns run in parallel.
  const activePending = selectedConversationId ? pendingByConversation[selectedConversationId] : undefined
  const pendingUserText = activePending?.userText ?? null
  const awaitingReply = Boolean(activePending)

  // The activity feed for the conversation currently in view, read straight from its own bucket.
  const progressEvents = useMemo(
    () => (selectedConversationId ? progressByConversation[selectedConversationId] ?? [] : []),
    [selectedConversationId, progressByConversation],
  )

  const signIn = useCallback(() => {
    setError(null)
    instance.loginRedirect(loginRequest).catch((exception: unknown) => {
      setError(exception instanceof Error ? exception.message : 'Sign-in failed.')
    })
  }, [instance])

  const signOut = useCallback(() => {
    void instance.logoutRedirect({ account: account ?? undefined })
  }, [instance, account])

  const refreshConversations = useCallback(async () => {
    if (!api) {
      return [] as ConversationSummary[]
    }
    const response = await api.listConversations()
    setConversations(response.items)
    return response.items
  }, [api])

  const refreshMessages = useCallback(
    async (conversationId: string) => {
      if (!api) {
        return
      }
      const response = await api.listMessages(conversationId)
      setMessages(response.items)
    },
    [api],
  )

  const refreshProgress = useCallback(
    async (conversationId: string) => {
      if (!api) {
        return
      }
      const after = progressCursorRef.current[conversationId] ?? 0
      const { events, cursor } = await api.listProgress(conversationId, after)
      // File events under their own conversation's bucket. Because the bucket key is the event's
      // conversationId (not the currently-viewed one), a response that resolves after the user
      // switched away updates the right feed and never bleeds into the view they're now looking at.
      const scoped = events.filter((event) => event.conversationId === conversationId)
      if (scoped.length === 0) {
        return
      }
      progressCursorRef.current[conversationId] = cursor
      setProgressByConversation((current) => {
        const existing = current[conversationId] ?? []
        const seen = new Set(existing.map((event) => event.id))
        const additions = scoped.filter((event) => !seen.has(event.id))
        if (additions.length === 0) {
          return current
        }
        const merged = existing.concat(additions)
        merged.sort((a, b) => a.seq - b.seq)
        return { ...current, [conversationId]: merged }
      })
    },
    [api],
  )

  // Drop a conversation's progress feed entirely (used when the conversation is deleted).
  const clearProgress = useCallback((conversationId: string) => {
    delete progressCursorRef.current[conversationId]
    setProgressByConversation((current) => {
      if (!current[conversationId]) {
        return current
      }
      const { [conversationId]: _removed, ...rest } = current
      return rest
    })
  }, [])

  const loadWorkspace = useCallback(async () => {
    if (!api) {
      return
    }
    setLoading(true)
    setError(null)
    setStatus('Loading conversations from the API…')

    try {
      const items = await refreshConversations()
      const nextSelected = items[0]?.conversationId ?? null
      setSelectedConversationId(nextSelected)

      if (nextSelected) {
        await refreshMessages(nextSelected)
        await refreshProgress(nextSelected)
        const selected = items.find((item) => item.conversationId === nextSelected)
        setStatus(selected ? `Loaded ${selected.title ?? selected.conversationId}.` : 'Loaded conversations.')
      } else {
        setMessages([])
        setStatus('Start a conversation to begin.')
      }
    } catch (exception) {
      setError(exception instanceof Error ? exception.message : 'Failed to reach the Orbit API.')
    } finally {
      setLoading(false)
    }
  }, [api, refreshConversations, refreshMessages, refreshProgress])

  useEffect(() => {
    if (api) {
      void loadWorkspace()
    }
  }, [api, loadWorkspace])

  useEffect(() => {
    if (!api || !selectedConversationId) {
      return undefined
    }

    // Poll more frequently while a durable turn is in flight so the reply surfaces promptly.
    const intervalMs = awaitingReply ? 1500 : 6000
    const interval = window.setInterval(() => {
      void refreshConversations()
      void refreshMessages(selectedConversationId)
      void refreshProgress(selectedConversationId)
    }, intervalMs)

    return () => window.clearInterval(interval)
  }, [api, selectedConversationId, awaitingReply, refreshConversations, refreshMessages, refreshProgress])

  // Keep a live reference to the transcript so submit can snapshot the baseline reply count.
  useEffect(() => {
    messagesRef.current = messages
  }, [messages])

  // The user + assistant messages are persisted together when the turn completes, so a new
  // assistant message means the reply has arrived — clear the optimistic bubble and indicator for
  // the conversation currently in view (each conversation tracks its own pending turn).
  useEffect(() => {
    if (!selectedConversationId) {
      return
    }
    const pending = pendingByConversation[selectedConversationId]
    if (!pending) {
      return
    }
    const assistantCount = messages.filter((message) => message.role === 'assistant').length
    if (assistantCount > pending.baseline) {
      setPendingByConversation((current) => {
        if (!current[selectedConversationId]) {
          return current
        }
        const { [selectedConversationId]: _cleared, ...rest } = current
        return rest
      })
      setStatus('Reply received.')
    }
  }, [messages, selectedConversationId, pendingByConversation])

  // Safety valve: stop spinning forever if a turn stalls; the reply still lands on the next poll.
  useEffect(() => {
    if (!awaitingReply || !selectedConversationId) {
      return undefined
    }
    const conversationId = selectedConversationId
    const timer = window.setTimeout(() => {
      setPendingByConversation((current) => {
        if (!current[conversationId]) {
          return current
        }
        const { [conversationId]: _cleared, ...rest } = current
        return rest
      })
      setStatus('The agent is taking longer than expected — the reply will appear once the turn completes.')
    }, 120000)
    return () => window.clearTimeout(timer)
  }, [awaitingReply, selectedConversationId])

  const scrollToBottom = useCallback((behavior: ScrollBehavior = 'smooth') => {
    transcriptEndRef.current?.scrollIntoView({ behavior })
    setShowNewMessages(false)
    setIsAtBottom(true)
  }, [])

  // Track whether the user is parked near the bottom; only then do we follow new content.
  const handleTranscriptScroll = useCallback(() => {
    const el = scrollContainerRef.current
    if (!el) {
      return
    }
    const distanceFromBottom = el.scrollHeight - el.scrollTop - el.clientHeight
    const atBottom = distanceFromBottom < 80
    setIsAtBottom(atBottom)
    if (atBottom) {
      setShowNewMessages(false)
    }
  }, [])

  // Follow the transcript while the user is at the bottom; if they've scrolled up to read
  // history, don't yank them down — surface a "new messages" affordance instead.
  useEffect(() => {
    const grew = messages.length > lastMessageCountRef.current
    lastMessageCountRef.current = messages.length
    if (isAtBottom) {
      transcriptEndRef.current?.scrollIntoView({ behavior: 'smooth' })
    } else if (grew) {
      setShowNewMessages(true)
    }
  }, [messages, progressEvents, awaitingReply, pendingUserText, isAtBottom])

  // Sending a message is a deliberate action — jump to the user's own message even if scrolled up.
  useEffect(() => {
    if (pendingUserText && pendingUserText !== lastPendingTextRef.current) {
      transcriptEndRef.current?.scrollIntoView({ behavior: 'smooth' })
      setIsAtBottom(true)
      setShowNewMessages(false)
    }
    lastPendingTextRef.current = pendingUserText
  }, [pendingUserText])

  // Switching conversations resets to the newest message with no leftover indicator.
  useEffect(() => {
    lastMessageCountRef.current = 0
    setIsAtBottom(true)
    setShowNewMessages(false)
  }, [selectedConversationId])

  const openConversation = useCallback(
    async (conversationId: string) => {
      if (!api) {
        return
      }
      setSelectedConversationId(conversationId)
      setIsSidebarOpen(false)
      setLoading(true)
      setError(null)

      try {
        await refreshMessages(conversationId)
        await refreshProgress(conversationId)
        const selected = conversations.find((item) => item.conversationId === conversationId)
        setStatus(selected ? `Viewing ${selected.title ?? selected.conversationId}.` : 'Viewing conversation.')
      } catch (exception) {
        setError(exception instanceof Error ? exception.message : 'Could not load the selected conversation.')
      } finally {
        setLoading(false)
      }
    },
    [api, conversations, refreshMessages, refreshProgress],
  )

  const createConversation = useCallback(async () => {
    if (!api) {
      return
    }
    setLoading(true)
    setError(null)

    try {
      const created = await api.createConversation()
      await refreshConversations()
      setSelectedConversationId(created.conversationId)
      await refreshMessages(created.conversationId)
      setIsSidebarOpen(false)
      setStatus('Conversation created.')
    } catch (exception) {
      setError(exception instanceof Error ? exception.message : 'Failed to create a conversation.')
    } finally {
      setLoading(false)
    }
  }, [api, refreshConversations, refreshMessages])

  const deleteConversation = useCallback(
    async (conversationId: string) => {
      if (!api) {
        return
      }

      setLoading(true)
      setError(null)

      try {
        await api.deleteConversation(conversationId)

        // Drop any optimistic pending state tied to the removed conversation.
        setPendingByConversation((current) => {
          if (!current[conversationId]) {
            return current
          }
          const { [conversationId]: _cleared, ...rest } = current
          return rest
        })
        clearProgress(conversationId)

        const remaining = await refreshConversations()

        if (selectedConversationId === conversationId) {
          const nextSelected = remaining[0]?.conversationId ?? null
          setSelectedConversationId(nextSelected)
          if (nextSelected) {
            await refreshMessages(nextSelected)
            await refreshProgress(nextSelected)
          } else {
            setMessages([])
          }
        }

        setStatus('Conversation deleted.')
      } catch (exception) {
        setError(exception instanceof Error ? exception.message : 'Failed to delete the conversation.')
      } finally {
        setLoading(false)
      }
    },
    [api, selectedConversationId, refreshConversations, refreshMessages, refreshProgress, clearProgress],
  )

  const submitMessage = useCallback(
    async (event: FormEvent<HTMLFormElement>) => {
      event.preventDefault()
      const text = draftMessage.trim()
      if (!text || !api) {
        return
      }

      setSending(true)
      setError(null)

      let pendingKey: string | null = null
      try {
        let conversationId = selectedConversationId
        if (!conversationId) {
          const created = await api.createConversation()
          conversationId = created.conversationId
          setSelectedConversationId(conversationId)
        }

        // Optimistically echo the message and show a working indicator until the turn completes:
        // the server only persists the user + assistant messages together at the end of the turn.
        // Scope the pending state to this conversation so parallel turns never bleed across views.
        pendingKey = conversationId
        const baseline = messagesRef.current.filter((message) => message.role === 'assistant').length
        setPendingByConversation((current) => ({
          ...current,
          [conversationId]: { userText: text, baseline },
        }))

        const clientMsgId = `msg-${crypto.randomUUID()}`
        await api.sendMessage(conversationId, text, clientMsgId)

        setDraftMessage('')
        setStatus('Agent is working on your request…')
        await refreshConversations()
        await new Promise((resolve) => window.setTimeout(resolve, 500))
        await refreshMessages(conversationId)
        await refreshProgress(conversationId)
      } catch (exception) {
        if (pendingKey) {
          const failedKey = pendingKey
          setPendingByConversation((current) => {
            if (!current[failedKey]) {
              return current
            }
            const { [failedKey]: _cleared, ...rest } = current
            return rest
          })
        }
        setError(exception instanceof Error ? exception.message : 'Failed to send the message.')
      } finally {
        setSending(false)
      }
    },
    [api, draftMessage, selectedConversationId, refreshConversations, refreshMessages, refreshProgress],
  )

  if (!isAuthenticated) {
    return (
      <SignInScreen
        onSignIn={signIn}
        busy={inProgress !== InteractionStatus.None}
        error={error}
      />
    )
  }

  const displayName = account?.name || account?.username || 'Signed in'
  const conversationList = conversations ?? []
  const messageList = messages ?? []
  const headerTitle = selectedConversation?.title ?? selectedConversation?.conversationId ?? 'Orbit'

  const progressByTurn = new Map<string, ProgressEvent[]>()
  // Only ever render progress that belongs to the conversation currently in view; a stray event
  // that leaked in from another conversation must never surface as a phantom activity step. The
  // generic "Working on your request" milestone is dropped: the in-flight indicator already conveys
  // it, and on a completed turn it is noise that produces a meaningless "Activity · 1 step".
  const scopedProgressEvents = (selectedConversationId
    ? progressEvents.filter((event) => event.conversationId === selectedConversationId)
    : []
  ).filter((event) => !isGenericMilestone(event))
  for (const event of scopedProgressEvents) {
    const list = progressByTurn.get(event.turnId) ?? []
    list.push(event)
    progressByTurn.set(event.turnId, list)
  }
  const assistantTurnIds = new Set(
    messageList.filter((message) => message.role === 'assistant').map((message) => turnIdOf(message.id)),
  )
  // Events for turns without a persisted assistant message yet = the in-flight turn's live activity.
  const pendingProgress = scopedProgressEvents.filter((event) => !assistantTurnIds.has(event.turnId))

  return (
    <main className="app-shell flex h-[100dvh] justify-center overflow-hidden p-0 sm:p-4 lg:p-6">
      <SettingsModal open={isSettingsOpen} onClose={() => setIsSettingsOpen(false)} />
      <ConfirmDialog
        open={pendingDelete !== null}
        title="Delete conversation"
        message="This permanently removes the conversation and its transcript. This action cannot be undone."
        confirmLabel="Delete"
        tone="danger"
        busy={loading}
        onCancel={() => setPendingDelete(null)}
        onConfirm={() => {
          const target = pendingDelete
          setPendingDelete(null)
          if (target) {
            void deleteConversation(target)
          }
        }}
      />
      <section className="panel flex min-h-0 w-full max-w-[1400px] overflow-hidden rounded-none sm:rounded-3xl">
        {isSidebarOpen ? (
          <button
            type="button"
            aria-label="Close menu"
            className="fixed inset-0 z-10 bg-black/40 backdrop-blur-sm md:hidden"
            onClick={() => setIsSidebarOpen(false)}
          />
        ) : null}

        <aside
          data-testid="sidebar-panel"
          className={`fixed inset-y-0 left-0 z-20 flex w-[84%] max-w-xs flex-col p-4 transition-transform duration-300 md:static md:w-80 md:translate-x-0 ${
            isSidebarOpen ? 'translate-x-0' : '-translate-x-full'
          }`}
          style={{ background: 'var(--surface)', borderRight: '1px solid var(--border)' }}
        >
          <div className="mb-5 flex items-center justify-between">
            <div className="flex items-center gap-3">
              <span className="brand-mark h-10 w-10 rounded-2xl">
                <SparkIcon size={20} />
              </span>
              <div>
                <h2 className="text-base font-semibold leading-tight">Orbit <span className="text-xs font-medium opacity-60">v0.1</span></h2>
                <p className="text-[10px] font-semibold tracking-[0.2em] uppercase" style={{ color: 'var(--text-subtle)' }}>
                  Powered by HELM
                </p>
              </div>
            </div>
            <button type="button" className="icon-btn h-9 w-9 md:hidden" onClick={() => setIsSidebarOpen(false)} aria-label="Close menu">
              <CloseIcon />
            </button>
          </div>

          <button
            type="button"
            className="btn-primary mb-4 flex w-full items-center justify-center gap-2 rounded-2xl px-3 py-2.5 text-sm font-semibold"
            onClick={() => void createConversation()}
            disabled={loading}
          >
            <PlusIcon />
            New conversation
          </button>

          <p className="mb-2 flex items-center gap-1.5 px-1 text-[10px] font-semibold tracking-[0.18em] uppercase" style={{ color: 'var(--text-subtle)' }}>
            <HistoryIcon />
            Recent
          </p>

          <ul className="scroll-area -mx-1 min-h-0 flex-1 space-y-1 overflow-y-auto px-1">
            {conversationList.map((conversation) => {
              const isActive = selectedConversationId === conversation.conversationId

              return (
                <li key={conversation.conversationId} className="group relative">
                  <button
                    type="button"
                    data-active={isActive}
                    className="session-item w-full rounded-xl px-3 py-2.5 pr-10 text-left"
                    onClick={() => void openConversation(conversation.conversationId)}
                  >
                    <p className="line-clamp-1 text-sm font-medium">{conversation.title ?? conversation.conversationId}</p>
                    <div className="mt-1 flex items-center gap-2 text-[11px]" style={{ color: 'var(--text-subtle)' }}>
                      <span className="inline-flex h-1.5 w-1.5 rounded-full" style={{ background: 'var(--accent)' }} />
                      <span className="capitalize">{conversation.status}</span>
                      <span aria-hidden>·</span>
                      <span>{conversation.turnCount} turns</span>
                    </div>
                  </button>
                  <button
                    type="button"
                    className="icon-btn absolute right-2 top-2 h-7 w-7 opacity-0 transition-opacity focus:opacity-100 group-hover:opacity-100"
                    onClick={(clickEvent) => {
                      clickEvent.stopPropagation()
                      setPendingDelete(conversation.conversationId)
                    }}
                    disabled={loading}
                    aria-label="Delete conversation"
                    title="Delete conversation"
                  >
                    <TrashIcon />
                  </button>
                </li>
              )
            })}
            {conversationList.length === 0 ? (
              <li className="surface-note rounded-xl px-3 py-5 text-center text-xs">No conversations yet.</li>
            ) : null}
          </ul>

          <div className="mt-4 space-y-3 border-t pt-4" style={{ borderColor: 'var(--border)' }}>
            <div className="flex items-center gap-3">
              <span className="avatar avatar--user h-9 w-9 text-xs">{initialsOf(displayName)}</span>
              <div className="min-w-0 flex-1">
                <p className="line-clamp-1 text-sm font-semibold">{displayName}</p>
                <p className="line-clamp-1 text-xs" style={{ color: 'var(--text-subtle)' }}>
                  {account?.username}
                </p>
              </div>
              <button
                type="button"
                className="icon-btn h-9 w-9"
                onClick={() => setIsSettingsOpen(true)}
                aria-label="Settings"
                title="Settings"
              >
                <SettingsIcon />
              </button>
              <button type="button" className="icon-btn h-9 w-9" onClick={signOut} aria-label="Sign out" title="Sign out">
                <SignOutIcon />
              </button>
            </div>
          </div>
        </aside>

        <div className="relative flex min-h-0 min-w-0 flex-1 flex-col" style={{ background: 'var(--bg)' }}>
          <header
            className="flex items-center justify-between px-4 py-3.5 sm:px-6"
            style={{ borderBottom: '1px solid var(--border)', background: 'var(--surface)' }}
          >
            <div className="flex min-w-0 items-center gap-3">
              <button type="button" className="icon-btn h-9 w-9 md:hidden" onClick={() => setIsSidebarOpen(true)} aria-label="Open menu">
                <MenuIcon />
              </button>
              <div className="min-w-0">
                <h1 className="line-clamp-1 text-base font-semibold sm:text-lg">{headerTitle}</h1>
                <p className="line-clamp-1 text-xs" style={{ color: 'var(--text-subtle)' }}>
                  {status}
                </p>
              </div>
            </div>
            <span className="chip hidden items-center gap-2 rounded-full px-3 py-1.5 text-xs font-medium sm:inline-flex">
              <span className="inline-flex h-1.5 w-1.5 rounded-full" style={{ background: 'var(--accent)' }} />
              Orbit
            </span>
          </header>

          {error ? (
            <div className="danger-note flex items-start gap-3 px-4 py-3 text-sm sm:px-6" style={{ borderRadius: 0 }} role="alert">
              <span className="min-w-0 flex-1">{error}</span>
              <button
                type="button"
                className="icon-btn -my-1 h-7 w-7 shrink-0"
                onClick={() => setError(null)}
                aria-label="Dismiss error"
                title="Dismiss"
              >
                <CloseIcon />
              </button>
            </div>
          ) : null}

          <div
            ref={scrollContainerRef}
            onScroll={handleTranscriptScroll}
            className="scroll-area min-h-0 flex-1 overflow-y-auto px-4 py-6 sm:px-6"
          >
            <div className="mx-auto flex max-w-3xl flex-col gap-5">
              {loading && messageList.length === 0 ? (
                <div className="surface-note rounded-2xl px-5 py-8 text-sm">Loading conversation from the Orbit API…</div>
              ) : null}

              {messageList.length > 0 ? (
                messageList.map((message) => {
                  const isUser = message.role === 'user'
                  const roleLabel = isUser ? 'You' : message.role === 'assistant' ? 'Agent' : 'System'
                  const turnEvents = message.role === 'assistant' ? progressByTurn.get(turnIdOf(message.id)) ?? [] : []

                  return (
                    <div key={message.id} className={`flex items-start gap-3 ${isUser ? 'flex-row-reverse' : ''}`}>
                      <span className={`avatar h-9 w-9 text-xs ${isUser ? 'avatar--user' : 'avatar--agent'}`}>
                        {isUser ? initialsOf(displayName) : <SparkIcon size={18} />}
                      </span>
                      <article className={`bubble max-w-[85%] px-4 py-3 text-sm leading-relaxed ${isUser ? 'bubble--user' : 'bubble--agent'}`}>
                        <p className="mb-1 text-[11px] font-semibold tracking-[0.12em] uppercase opacity-70">
                          {roleLabel} · {prettyTime(message.at)}
                        </p>
                        <p className="whitespace-pre-wrap">{textFromBody(message.body)}</p>
                        {turnEvents.length > 0 ? (
                          <details className="mt-2.5 border-t pt-2" style={{ borderColor: 'var(--border)' }}>
                            <summary className="cursor-pointer text-[11px] font-medium opacity-70 select-none">
                              Activity · {turnEvents.length} step{turnEvents.length === 1 ? '' : 's'}
                            </summary>
                            <div className="mt-2">
                              <ProgressFeed events={turnEvents} />
                            </div>
                          </details>
                        ) : null}
                      </article>
                    </div>
                  )
                })
              ) : loading || pendingUserText ? null : (
                <div className="flex flex-col items-center justify-center py-16 text-center">
                  <span className="brand-mark mb-5 h-16 w-16 rounded-3xl">
                    <SparkIcon size={32} />
                  </span>
                  <h2 className="text-xl font-semibold">
                    {selectedConversation ? 'No messages yet' : 'Start a new conversation'}
                  </h2>
                  <p className="mt-2 max-w-sm text-sm" style={{ color: 'var(--text-muted)' }}>
                    Ask Orbit to summarize, validate, or execute a task. Every turn is checkpointed and resumable.
                  </p>
                </div>
              )}

              {pendingUserText ? (
                <div className="flex flex-row-reverse items-start gap-3">
                  <span className="avatar avatar--user h-9 w-9 text-xs">{initialsOf(displayName)}</span>
                  <article className="bubble bubble--user max-w-[85%] px-4 py-3 text-sm leading-relaxed">
                    <p className="mb-1 text-[11px] font-semibold tracking-[0.12em] uppercase opacity-70">You · Sending…</p>
                    <p className="whitespace-pre-wrap">{pendingUserText}</p>
                  </article>
                </div>
              ) : null}

              {awaitingReply ? (
                <div className="flex items-start gap-3">
                  <span className="avatar avatar--agent h-9 w-9">
                    <SparkIcon size={18} />
                  </span>
                  <div className="bubble bubble--agent max-w-[85%] px-4 py-3">
                    <div className="flex items-center gap-2">
                      <span className="typing-dot" />
                      <span className="typing-dot" />
                      <span className="typing-dot" />
                      <span className="text-xs opacity-70">Agent is working…</span>
                    </div>
                    {pendingProgress.length > 0 ? (
                      <div className="mt-2.5 border-t pt-2" style={{ borderColor: 'var(--border)' }}>
                        <ProgressFeed events={pendingProgress} />
                      </div>
                    ) : null}
                  </div>
                </div>
              ) : null}
              <div ref={transcriptEndRef} />
            </div>
          </div>

          {showNewMessages ? (
            <button
              type="button"
              onClick={() => scrollToBottom()}
              className="btn-primary absolute bottom-28 left-1/2 z-10 flex -translate-x-1/2 items-center gap-2 rounded-full px-4 py-2 text-xs font-semibold shadow-lg"
            >
              <ArrowDownIcon />
              New messages
            </button>
          ) : null}

          <form className="px-4 pb-5 pt-3 sm:px-6" onSubmit={submitMessage} style={{ background: 'var(--surface)', borderTop: '1px solid var(--border)' }}>
            <div className="composer mx-auto flex max-w-3xl items-end gap-2 p-2">
              <textarea
                rows={1}
                value={draftMessage}
                onChange={(event) => setDraftMessage(event.target.value)}
                onKeyDown={(event) => {
                  if (event.key === 'Enter' && !event.shiftKey) {
                    event.preventDefault()
                    event.currentTarget.form?.requestSubmit()
                  }
                }}
                placeholder="Ask anything… (Enter to send, Shift+Enter for a new line)"
                className="max-h-44 min-h-11 flex-1 resize-none bg-transparent px-3 py-2.5 text-sm outline-none"
                style={{ color: 'var(--text)' }}
              />
              <button
                type="submit"
                className="btn-primary flex h-11 w-11 items-center justify-center rounded-xl"
                disabled={sending || loading || draftMessage.trim().length === 0}
                aria-label="Send message"
              >
                <SendIcon />
              </button>
            </div>
            <p className="mx-auto mt-2 max-w-3xl text-center text-[11px]" style={{ color: 'var(--text-subtle)' }}>
              Orbit validates your identity server-side. Responses may be produced across multiple turns.
            </p>
          </form>
        </div>
      </section>
    </main>
  )
}

export default App
