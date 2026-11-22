import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { listDocuments } from '../documents'
import { askQuestion, getConversation, listConversations, type AskRequest, type AskResponse, type Citation } from '../rag'
import { EvidencePane } from '../components/EvidencePane'

function Answer({ response, onCitation }: { response: AskResponse; onCitation: (citation: Citation) => void }) {
  return <>
    {response.abstained ? <p>{response.answer}</p> : response.claims.map((claim, index) => <p key={index}>
      {claim.text}{' '}{claim.citationNumbers.map(number => {
        const citation = response.citations.find(c => c.number === number)
        return citation && <button key={number} type="button" className="citation" aria-label={`View citation ${number}`} onClick={() => onCitation(citation)}>[{number}]</button>
      })}
    </p>)}
    <p className="muted" title="Checks confirm source access and exact quoted text. They do not prove the answer is correct or answers the question.">{response.citations.length} source-checked {response.citations.length === 1 ? 'citation' : 'citations'} · {response.usage.model}</p>
    <details><summary>Usage</summary>
      <p>{response.usage.inputTokens} input tokens · {response.usage.outputTokens} output tokens</p>
      <p>Estimated generation cost: {response.usage.estimatedGenerationCostUsd === null ? 'unavailable for this model' : `$${response.usage.estimatedGenerationCostUsd.toFixed(6)}`} (excludes query embedding and retries).</p>
    </details>
    <Link to={`/retrieval-debugger?runId=${response.retrievalTraceId}`}>Inspect retrieval trace</Link>
  </>
}

export function ChatPage() {
  const client = useQueryClient()
  const [params, setParams] = useSearchParams()
  const conversationId = params.get('conversationId') ?? undefined
  const [question, setQuestion] = useState('')
  const [selected, setSelected] = useState<string[]>([])
  const [ticker, setTicker] = useState('')
  const [year, setYear] = useState('')
  const [retrievalEnabled, setRetrievalEnabled] = useState(true)
  const [citation, setCitation] = useState<Citation | null>(null)
  const [latest, setLatest] = useState<{ question: string; response: AskResponse } | null>(null)
  const controller = useRef<AbortController | null>(null)
  const documents = useQuery({ queryKey: ['documents'], queryFn: ({ signal }) => listDocuments(signal) })
  const conversations = useQuery({ queryKey: ['conversations'], queryFn: ({ signal }) => listConversations(signal) })
  const history = useQuery({ queryKey: ['conversation', conversationId], queryFn: ({ signal }) => getConversation(conversationId!, signal), enabled: !!conversationId })
  const ask = useMutation({
    mutationFn: (request: AskRequest) => {
      controller.current = new AbortController()
      return askQuestion(request, controller.current.signal)
    },
    onSuccess: (response, request) => {
      setLatest({ question: request.question, response })
      setParams({ conversationId: response.conversationId })
      setQuestion('')
      void client.invalidateQueries({ queryKey: ['conversations'] })
      void client.invalidateQueries({ queryKey: ['conversation', response.conversationId] })
    },
  })
  const turns = (history.data ?? []).filter(run => run.response).map(run => ({ question: run.question, response: run.response! }))
  if (latest && latest.response.conversationId === conversationId && !turns.some(t => t.response.retrievalTraceId === latest.response.retrievalTraceId)) turns.push(latest)
  return <section>
    <h1>Chat</h1>
    <p>Ask questions about your indexed Markdown filings. Answers cite the exact file version and passage. Each question is searched independently; include the company and period in follow-ups.</p>
    <label>Conversation <select value={conversationId ?? ''} disabled={ask.isPending} onChange={e => {
      setParams(e.target.value ? { conversationId: e.target.value } : {})
      setLatest(null); setCitation(null); ask.reset()
    }}>
      <option value="">New conversation</option>
      {conversations.data?.map(c => <option key={c.id} value={c.id}>{c.title}</option>)}
    </select></label>
    {conversations.isError && <p role="alert">Could not load conversations: {conversations.error.message}</p>}
    <form className="chat-form" aria-label="Ask indexed documents" onSubmit={e => {
      e.preventDefault()
      if (!question.trim()) return
      setCitation(null)
      ask.mutate({ question: question.trim(), conversationId, documentIds: selected, mode: 'rag', retrievalEnabled,
        ticker: ticker.trim() || undefined, fiscalYear: year ? Number(year) : undefined })
    }}>
      <fieldset disabled={ask.isPending}>
        <legend>Search scope</legend>
        <label>Company ticker <input value={ticker} maxLength={16} onChange={e => setTicker(e.target.value)} placeholder="All companies" /></label>
        <label>Fiscal year <input type="number" min={1900} max={2200} value={year} onChange={e => setYear(e.target.value)} placeholder="All years" /></label>
        <details><summary>Select documents ({selected.length || 'all matching'})</summary>
          <p>No selection searches all ready documents matching the company/year filters. The library currently lists up to 100 documents.</p>
          {documents.isPending && <p role="status">Loading documents…</p>}
          {documents.isError && <p role="alert">Could not load documents: {documents.error.message}</p>}
          {documents.data?.items.filter(d => d.currentVersion?.status === 'ready').map(d => <label className="document-choice" key={d.documentId}>
            <input type="checkbox" checked={selected.includes(d.documentId)} onChange={e => setSelected(ids => e.target.checked ? [...ids, d.documentId] : ids.filter(id => id !== d.documentId))} />
            {d.title} · {d.ticker} · FY{d.fiscalYear ?? 'unknown'} · v{d.currentVersion?.versionNumber}
          </label>)}
        </details>
      </fieldset>
      <label>Question <textarea value={question} maxLength={4000} required rows={3} disabled={ask.isPending} onChange={e => setQuestion(e.target.value)} /></label>
      <details><summary>Evidence dependence check</summary><label><input type="checkbox" checked={retrievalEnabled} disabled={ask.isPending} onChange={e => setRetrievalEnabled(e.target.checked)} /> Use indexed evidence</label>
        <p>Turning this off produces an abstention and makes no model calls.</p></details>
      <div><button type="submit" disabled={ask.isPending || !question.trim() || documents.isError}>{ask.isPending ? 'Finding evidence…' : 'Ask question'}</button>
        {ask.isPending && <button type="button" onClick={() => controller.current?.abort()}>Cancel request</button>}</div>
      {ask.isError && <p role="alert">{ask.error.name === 'AbortError' ? 'Request cancelled.' : ask.error.message}</p>}
    </form>
    <div className="chat-layout"><div aria-live="polite">
      {history.isPending && conversationId && <p role="status">Loading conversation…</p>}
      {history.isError && <p role="alert">Could not load conversation: {history.error.message}</p>}
      {turns.length === 0 && !ask.isPending && <p className="muted">Ask a question to see an answer and its sources.</p>}
      {turns.map(turn => <article className="chat-turn" key={turn.response.retrievalTraceId}><h2>{turn.question}</h2><Answer response={turn.response} onCitation={setCitation} /></article>)}
      {history.data?.filter(run => run.error).map(run => <article className="chat-turn" key={run.id}><h2>{run.question}</h2><p role="alert">{run.error}</p></article>)}
    </div>{citation && <EvidencePane citation={citation} onClose={() => setCitation(null)} />}</div>
  </section>
}
