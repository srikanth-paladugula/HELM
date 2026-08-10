import type { IPublicClientApplication, AccountInfo } from '@azure/msal-browser'
import { InteractionRequiredAuthError } from '@azure/msal-browser'
import { apiBaseUrl, apiRequest } from '../auth/authConfig'

export type ConversationSummary = {
  conversationId: string
  ownerOid: string
  title: string | null
  status: string
  createdAt: string
  lastActivityAt: string
  turnCount: number
}

export type PayloadRef = {
  kind: 'inline' | 'blob'
  inline?: string | null
  blobUri?: string | null
  contentType?: string | null
  sizeBytes: number
  sha256: string
}

export type MessageRecord = {
  id: string
  conversationId: string
  index: number
  role: 'user' | 'assistant' | 'system'
  body: PayloadRef
  at: string
}

export type ProgressEvent = {
  id: string
  conversationId: string
  turnId: string
  seq: number
  kind: 'milestone' | 'reasoning' | 'tool' | 'plan'
  text?: string | null
  toolName?: string | null
  phase?: string | null
  mutating: boolean
  at: string
}

export type ListResponse<T> = {
  items: T[]
  cursor: string | null
}

export type ChatResponse = {
  conversationId: string
  status: string
}

/**
 * Acquires an API access token for the signed-in account, falling back to an interactive redirect
 * when silent acquisition is not possible (consent required, expired session, etc.).
 */
async function acquireToken(instance: IPublicClientApplication, account: AccountInfo): Promise<string> {
  try {
    const result = await instance.acquireTokenSilent({ ...apiRequest, account })
    return result.accessToken
  } catch (error) {
    if (error instanceof InteractionRequiredAuthError) {
      await instance.acquireTokenRedirect({ ...apiRequest, account })
      // The redirect navigates away; this line is unreachable in practice.
      throw error
    }
    throw error
  }
}

function apiUrl(path: string): string {
  const base = apiBaseUrl.replace(/\/+$/, '')
  return new URL(path.startsWith('/') ? path : `/${path}`, `${base}/`).toString()
}

async function readError(response: Response): Promise<string> {
  const text = await response.text()
  if (!text) {
    return `${response.status} ${response.statusText}`
  }
  try {
    const parsed = JSON.parse(text) as { title?: string; detail?: string }
    return parsed.detail || parsed.title || `${response.status} ${response.statusText}`
  } catch {
    return text
  }
}

/** A thin, typed client over the Durable Agent API that injects a fresh Entra bearer token per call. */
export class AgentApi {
  private readonly instance: IPublicClientApplication
  private readonly account: AccountInfo

  constructor(instance: IPublicClientApplication, account: AccountInfo) {
    this.instance = instance
    this.account = account
  }

  private async request<T>(path: string, init: RequestInit = {}): Promise<T> {
    const token = await acquireToken(this.instance, this.account)
    const response = await fetch(apiUrl(path), {
      ...init,
      headers: {
        Accept: 'application/json',
        Authorization: `Bearer ${token}`,
        ...(init.body ? { 'Content-Type': 'application/json' } : {}),
        ...(init.headers ?? {}),
      },
    })

    if (!response.ok) {
      throw new Error(await readError(response))
    }

    if (response.status === 204) {
      return undefined as T
    }

    const text = await response.text()
    return (text ? JSON.parse(text) : undefined) as T
  }

  async listConversations(limit = 100): Promise<ListResponse<ConversationSummary>> {
    const response = await this.request<{ items?: ConversationSummary[]; cursor?: string | null }>(
      `/api/conversations?limit=${limit}`,
    )
    return { items: response?.items ?? [], cursor: response?.cursor ?? null }
  }

  async listMessages(conversationId: string, limit = 200): Promise<ListResponse<MessageRecord>> {
    // The API returns { messages, cursor } for the transcript route (spec §5).
    const response = await this.request<{ messages?: MessageRecord[]; cursor?: string | null }>(
      `/api/conversations/${conversationId}/messages?limit=${limit}`,
    )
    return { items: response?.messages ?? [], cursor: response?.cursor ?? null }
  }

  async listProgress(conversationId: string, afterSeq = 0): Promise<{ events: ProgressEvent[]; cursor: number }> {
    // Intra-turn activity feed (spec §13.2). Tail by afterSeq to fetch only new events.
    const response = await this.request<{ events?: ProgressEvent[]; cursor?: number }>(
      `/api/conversations/${conversationId}/progress?afterSeq=${afterSeq}`,
    )
    return { events: response?.events ?? [], cursor: response?.cursor ?? afterSeq }
  }

  createConversation(): Promise<{ conversationId: string }> {
    return this.request('/api/conversations', { method: 'POST' })
  }

  deleteConversation(conversationId: string): Promise<void> {
    return this.request(`/api/conversations/${conversationId}`, { method: 'DELETE' })
  }

  sendMessage(conversationId: string, message: string, clientMsgId: string): Promise<ChatResponse> {
    return this.request('/api/chat', {
      method: 'POST',
      body: JSON.stringify({ conversationId, message, clientMsgId }),
    })
  }
}
