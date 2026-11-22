import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { AskResponse, RetrievalHit, RetrievalTrace } from '../rag'
import { ChatPage } from './ChatPage'
import { RetrievalDebuggerPage } from './RetrievalDebuggerPage'

const hit: RetrievalHit = { chunkId: 'chunk-v1', documentId: 'doc-1', documentVersionId: 'version-1', indexProfileId: 'index-1',
  pageStart: null, pageEnd: null, text: 'The approved Aurora budget is $47.83 million.', rank: 1, score: 0.89,
  title: 'Aurora filing', filename: 'aurora.md', versionNumber: 1, sectionPath: 'Budget', contextHeader: 'CRCL | FY2027' }
const answer: AskResponse = { conversationId: 'conversation-1', retrievalTraceId: 'run-1', answer: 'The budget is $47.83 million. [1]',
  abstained: false, abstentionReason: null, claims: [{ text: 'The budget is $47.83 million.', citationNumbers: [1] }],
  citations: [{ ...hit, number: 1, quotedExcerpt: hit.text }],
  usage: { model: 'test-model', inputTokens: 200, outputTokens: 60, estimatedGenerationCostUsd: 0.00042,
    pricingVersion: 'test-prices', queryEmbeddingTokensEstimated: 8 } }
const trace: RetrievalTrace = { candidates: [hit], context: [{ hit, serializedSource: 'EXACT_CONTEXT', tokens: 40 }],
  contextText: 'EXACT_CONTEXT', contextTokens: 40, contextBudgetTokens: 5000, retrievalMs: 12,
  embeddingModel: 'text-embedding-3-small', embeddingDimensions: 1536, promptVersion: 'markdown-rag-v1', scoreMetric: 'cosine_similarity' }

function json(value: unknown, status = 200) { return new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } }) }
function setup(askResponse: Response = json(answer), sourceResponse: Response = json(hit), runOverrides: Record<string, unknown> = {}) {
  const fetchMock = vi.fn().mockImplementation((url: string) => {
    if (url === '/api/chat/ask') return Promise.resolve(askResponse)
    if (url === '/api/documents?pageSize=100') return Promise.resolve(json({ items: [{ documentId: 'doc-1', title: 'Aurora filing', ticker: 'CRCL', fiscalYear: 2027, currentVersion: { status: 'ready', versionNumber: 1 } }] }))
    if (url === '/api/chat/conversations') return Promise.resolve(json([{ id: 'conversation-1', title: 'Saved chat', createdAt: '' }]))
    if (url === '/api/chat/conversations/conversation-1') return Promise.resolve(json([]))
    if (url === '/api/retrieval/chunks/chunk-v1') return Promise.resolve(sourceResponse)
    if (url === '/api/rag-runs/run-1') return Promise.resolve(json({ question: 'Budget?', retrieval: trace, generationMs: 100, totalMs: 112, response: answer, ...runOverrides }))
    if (url === '/api/retrieval/debug') return Promise.resolve(json(trace))
    return Promise.reject(new Error(`Unexpected URL: ${url}`))
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}
function show(page: 'chat' | 'debug' = 'chat', path = '/') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[path]}>{page === 'chat' ? <ChatPage /> : <RetrievalDebuggerPage />}</MemoryRouter></QueryClientProvider>)
}
async function ask() {
  await userEvent.type(screen.getByLabelText('Question'), 'What is the Aurora budget?')
  await userEvent.click(screen.getByRole('button', { name: 'Ask question' }))
}
afterEach(() => vi.unstubAllGlobals())

describe('Markdown RAG chat', () => {
  it('submits document and fiscal filters, renders the answer, and opens the cited historical version', async () => {
    const fetchMock = setup(); show()
    await userEvent.click(screen.getByText(/Select documents/))
    await userEvent.click(await screen.findByRole('checkbox', { name: /Aurora filing/ }))
    await userEvent.type(screen.getByLabelText('Company ticker'), 'CRCL')
    await userEvent.type(screen.getByLabelText('Fiscal year'), '2027')
    await ask()
    expect(await screen.findByText('The budget is $47.83 million.')).toBeInTheDocument()
    expect(screen.getByText(/1 source-checked citation/)).toHaveAttribute('title', expect.stringContaining('do not prove the answer is correct'))
    const request = fetchMock.mock.calls.find(([url]) => url === '/api/chat/ask')![1]
    expect(JSON.parse(request.body)).toMatchObject({ documentIds: ['doc-1'], ticker: 'CRCL', fiscalYear: 2027, mode: 'rag', retrievalEnabled: true })
    expect(screen.getByRole('link', { name: 'Inspect retrieval trace' })).toHaveAttribute('href', '/retrieval-debugger?runId=run-1')
    await userEvent.click(screen.getByRole('button', { name: 'View citation 1' }))
    const pane = within(screen.getByRole('complementary', { name: 'Source evidence' }))
    expect(await pane.findByText('Indexed passage')).toBeInTheDocument()
    expect(pane.getByText('Markdown: page unknown', { exact: false })).toBeInTheDocument()
    expect(pane.getByRole('link', { name: /Download cited version/ })).toHaveAttribute('href', '/api/documents/doc-1/file?versionId=version-1')
    expect(fetchMock).toHaveBeenCalledWith('/api/retrieval/chunks/chunk-v1', expect.objectContaining({ signal: expect.any(AbortSignal) }))
  })

  it('shows abstention with retrieval disabled and no fabricated citation controls', async () => {
    const fetchMock = setup(json({ ...answer, abstained: true, answer: 'Insufficient evidence.', claims: [], citations: [] }))
    show()
    await userEvent.click(screen.getByText('Evidence dependence check'))
    await userEvent.click(screen.getByRole('checkbox', { name: 'Use indexed evidence' }))
    await ask()
    expect(await screen.findByText('Insufficient evidence.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'View citation 1' })).not.toBeInTheDocument()
    expect(JSON.parse(fetchMock.mock.calls.find(([url]) => url === '/api/chat/ask')![1].body).retrievalEnabled).toBe(false)
  })

  it('shows actionable credential errors and preserves the question for retry', async () => {
    setup(json({ detail: 'Set OpenAI__ApiKey in .env and restart the API.' }, 503)); show()
    await ask()
    expect(await screen.findByRole('alert')).toHaveTextContent('OpenAI__ApiKey')
    expect(screen.getByLabelText('Question')).toHaveValue('What is the Aurora budget?')
    expect(screen.getByRole('button', { name: 'Ask question' })).toBeEnabled()
  })

  it('explains an unavailable source without substituting the current document version', async () => {
    setup(json(answer), json({ title: 'Not Found' }, 404)); show(); await ask()
    await userEvent.click(await screen.findByRole('button', { name: 'View citation 1' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('It may have been removed')
    expect(screen.getByRole('link', { name: /Download cited version/ })).toHaveAttribute('href', expect.stringContaining('versionId=version-1'))
  })

  it('loads a persisted retrieval trace and distinguishes passages sent to the model', async () => {
    setup(); show('debug', '/retrieval-debugger?runId=run-1')
    expect(await screen.findByText('Budget?')).toBeInTheDocument()
    expect(screen.getByText(/Sent to model/)).toBeInTheDocument()
    await userEvent.click(screen.getByText('Exact context sent to the model'))
    expect(screen.getByText('EXACT_CONTEXT')).toBeInTheDocument()
    expect(screen.getByText(/not confidence probabilities/)).toBeInTheDocument()
  })

  it('inspects retrieval without generating an answer', async () => {
    const fetchMock = setup(); show('debug')
    await userEvent.type(screen.getByLabelText('Retrieval question'), 'Aurora budget')
    await userEvent.click(screen.getByRole('button', { name: 'Inspect retrieval' }))
    await waitFor(() => expect(screen.getByText(/Selected for context/)).toBeInTheDocument())
    expect(fetchMock.mock.calls.some(([url]) => url === '/api/chat/ask')).toBe(false)
  })

  it('explains filing scope and aggregate-row selection without presenting cosine as selection rank', async () => {
    setup(json(answer), json(hit), { retrieval: { ...trace, filingDate: '2022-04-20',
      retrievalStrategy: 'vector_with_aggregate_rows', candidates: [{ ...hit, selectionReason: 'consolidated_revenue_row' }] } })
    show('debug', '/retrieval-debugger?runId=run-1')
    expect(await screen.findByText('Filing date filter: 2022-04-20')).toBeInTheDocument()
    expect(screen.getByText(/rank reflects evidence selection/)).toBeInTheDocument()
    expect(screen.getByText('Selected for an aggregate revenue row in the source text.')).toBeInTheDocument()
  })

  it('shows citation rejection details and the original model draft in a failed trace', async () => {
    setup(json(answer), json(hit), {
      response: { ...answer, abstained: true, abstentionReason: 'invalid_citations', claims: [], citations: [],
        answer: "I found indexed passages, but couldn't verify the generated answer's citations." },
      generation: { draft: '{"citations":[{"evidenceId":"S9E1"}]}', validationFailure: { code: 'unknown_evidence_id', claimIndex: 0, citationIndex: 1 } },
    })
    show('debug', '/retrieval-debugger?runId=run-1')
    expect(await screen.findByText(/Answer withheld: invalid_citations/)).toBeInTheDocument()
    expect(screen.getByText(/Citation validation: unknown_evidence_id/)).toHaveTextContent('claim 1 · citation 2')
    await userEvent.click(screen.getByText('Model draft before citation validation'))
    expect(screen.getByText('{"citations":[{"evidenceId":"S9E1"}]}')).toBeInTheDocument()
  })

  it('shows focused search terms, inferred filters and explicit-filter conflict warnings', async () => {
    setup(json(answer), json(hit), { retrieval: { ...trace, filingDate: '2022-04-20', retrievalStrategy: 'vector',
      queryAnalysis: { searchText: 'total consolidated revenues', keywords: ['total', 'consolidated', 'revenues'],
        ticker: 'NBIS', fiscalYear: 2021, filingDate: '2022-04-20', tickerSource: 'question', fiscalYearSource: 'explicit',
        warnings: ['The explicit fiscal-year filter takes precedence over the year in the question.'], version: 'query-analysis-v1' } } })
    show('debug', '/retrieval-debugger?runId=run-1')
    expect(await screen.findByText('Search text: total consolidated revenues')).toBeInTheDocument()
    expect(screen.getByText('Company filter: NBIS (extracted from question)')).toBeInTheDocument()
    expect(screen.getByText('Fiscal year filter: 2021 (selected in chat)')).toBeInTheDocument()
    expect(screen.getByText(/explicit fiscal-year filter takes precedence/)).toBeInTheDocument()
    expect(screen.queryByText(/rank reflects evidence selection/)).not.toBeInTheDocument()
  })
})
