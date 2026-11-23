import { useMutation, useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { debugRetrieval, getRagRun } from '../rag'
import { RetrievalTraceView } from '../components/RetrievalTraceView'

export function RetrievalDebuggerPage() {
  const [params, setParams] = useSearchParams()
  const runId = params.get('runId')
  const [question, setQuestion] = useState('')
  const [ticker, setTicker] = useState('')
  const [year, setYear] = useState('')
  const run = useQuery({ queryKey: ['rag-run', runId], queryFn: ({ signal }) => getRagRun(runId!, signal), enabled: !!runId })
  const debug = useMutation({ mutationFn: () => debugRetrieval({ question, ticker: ticker || undefined, fiscalYear: year ? Number(year) : undefined }) })
  const trace = runId ? run.data?.retrieval : debug.data
  return <section><h1>Retrieval Debugger</h1>
    <p>Inspect vector ranks, source versions, and the exact context assembled for an answer.</p>
    {runId ? <>
      <button type="button" onClick={() => { setParams({}); debug.reset() }}>New retrieval query</button>
      {run.isPending && <p role="status">Loading trace…</p>}
      {run.isError && <p role="alert">Could not load trace: {run.error.message}</p>}
      {run.data && <><h2>{run.data.question}</h2><p>Generation: {run.data.generationMs.toFixed(0)} ms · Total: {run.data.totalMs.toFixed(0)} ms</p>
        {run.data.error && <p role="alert">{run.data.error}</p>}
        {run.data.response && <p>Generation model: {run.data.response.usage.model} · {run.data.response.usage.inputTokens} input / {run.data.response.usage.outputTokens} output tokens</p>}</>}
      {run.data?.response?.abstained && <p role="alert">Answer withheld: {run.data.response.abstentionReason}. {run.data.response.answer}</p>}
      {run.data?.generation?.validationFailure && <p role="alert">Citation validation: {run.data.generation.validationFailure.code}
        {run.data.generation.validationFailure.claimIndex !== null && ` · claim ${run.data.generation.validationFailure.claimIndex + 1}`}
        {run.data.generation.validationFailure.citationIndex !== null && ` · citation ${run.data.generation.validationFailure.citationIndex + 1}`}</p>}
      {run.data?.generation?.evidenceCheck && <p>Evidence support check: {run.data.generation.evidenceCheck.supported ? 'Supported' : 'Unsupported; answer withheld'}.</p>}
      {run.data?.generation && <details><summary>Model draft before citation validation</summary><pre className="source-text">{run.data.generation.draft}</pre></details>}
    </> : <form className="chat-form" onSubmit={e => { e.preventDefault(); debug.mutate() }}>
      <label>Retrieval question <textarea required maxLength={4000} value={question} onChange={e => setQuestion(e.target.value)} /></label>
      <label>Company ticker <input maxLength={16} value={ticker} onChange={e => setTicker(e.target.value)} /></label>
      <label>Fiscal year <input type="number" min={1900} max={2200} value={year} onChange={e => setYear(e.target.value)} /></label>
      <button type="submit" disabled={debug.isPending || !question.trim()}>{debug.isPending ? 'Searching…' : 'Inspect retrieval'}</button>
      <p className="muted">Standalone retrieval runs only on the Development API. It may call the embedding API; it does not generate an answer.</p>
      {debug.isError && <p role="alert">{debug.error.message}</p>}
    </form>}
    {trace && <RetrievalTraceView trace={trace} generated={!!runId && !!run.data?.response?.usage.inputTokens} />}
  </section>
}
