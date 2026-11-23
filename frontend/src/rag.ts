import { toApiError } from './documents'

export interface RetrievalHit {
  chunkId: string; documentVersionId: string; documentId: string; indexProfileId: string
  pageStart: number | null; pageEnd: number | null; text: string; rank: number; score: number
  title: string; filename: string; versionNumber: number; sectionPath: string | null; contextHeader: string | null
  selectionReason?: string | null
  filingDate?: string | null
}
export interface Citation {
  number: number; documentId: string; documentVersionId: string; chunkId: string
  pageStart: number | null; pageEnd: number | null; quotedExcerpt: string; title: string
  filename: string; versionNumber: number; sectionPath: string | null
}
export interface AskRequest {
  question: string; conversationId?: string; documentIds?: string[]; mode?: 'rag'
  retrievalEnabled?: boolean; ticker?: string; fiscalYear?: number
}
export interface AskResponse {
  conversationId: string; retrievalTraceId: string; answer: string; abstained: boolean; abstentionReason: string | null
  claims: { text: string; citationNumbers: number[] }[]; citations: Citation[]
  usage: { model: string; inputTokens: number; outputTokens: number; estimatedGenerationCostUsd: number | null
    pricingVersion: string | null; queryEmbeddingTokensEstimated: number }
}
export interface RetrievalTrace {
  candidates: RetrievalHit[]; context: { hit: RetrievalHit; serializedSource: string; tokens: number
    excerpts?: { evidenceId: string; text: string }[] | null }[]
  contextText: string; contextTokens: number; contextBudgetTokens: number; retrievalMs: number
  embeddingModel: string; embeddingDimensions: number; promptVersion: string; scoreMetric: string
  filingDate?: string | null; retrievalStrategy?: string
  queryAnalysis?: { searchText: string; keywords: string[]; ticker: string | null; fiscalYear: number | null
    filingDate: string | null; filingMonths?: string[] | null; tickerSource: string | null; fiscalYearSource: string | null; warnings: string[]; version: string } | null
}
export interface RagRun {
  id: string; conversationId: string; question: string; createdAt: string; request: AskRequest
  response: AskResponse | null; retrieval: RetrievalTrace | null; generationMs: number; totalMs: number
  providerResponseId: string | null; error: string | null
  generation?: { draft: string; validationFailure: { code: string; claimIndex: number | null; citationIndex: number | null } | null
    evidenceCheck?: { verdict: string; providerResponseId: string | null; supported: boolean } | null } | null
}
export interface Conversation { id: string; title: string; createdAt: string }

async function get<T>(url: string, signal?: AbortSignal): Promise<T> {
  const response = await fetch(url, { signal })
  if (!response.ok) throw await toApiError(response)
  return await response.json() as T
}
async function post<T>(url: string, body: AskRequest, signal?: AbortSignal): Promise<T> {
  let response: Response
  try {
    response = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal })
  } catch (error) {
    if (signal?.aborted) throw error
    throw new Error('API unreachable. Check that the backend is running.')
  }
  if (!response.ok) throw await toApiError(response)
  return await response.json() as T
}
export const askQuestion = (request: AskRequest, signal?: AbortSignal) => post<AskResponse>('/api/chat/ask', request, signal)
export const debugRetrieval = (request: AskRequest, signal?: AbortSignal) => post<RetrievalTrace>('/api/retrieval/debug', request, signal)
export const listConversations = (signal?: AbortSignal) => get<Conversation[]>('/api/chat/conversations', signal)
export const getConversation = (id: string, signal?: AbortSignal) => get<RagRun[]>(`/api/chat/conversations/${id}`, signal)
export const getRagRun = (id: string, signal?: AbortSignal) => get<RagRun>(`/api/rag-runs/${id}`, signal)
export const getSourceChunk = (id: string, signal?: AbortSignal) => get<RetrievalHit>(`/api/retrieval/chunks/${id}`, signal)
