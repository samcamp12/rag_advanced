import type { RetrievalTrace } from '../rag'

export function RetrievalTraceView({ trace, generated = false }: { trace: RetrievalTrace; generated?: boolean }) {
  const sent = new Set(trace.context.map(c => c.hit.chunkId))
  const selectionReasons = new Map(trace.context.map(c => [c.hit.chunkId, c.hit.selectionReason]))
  return <section aria-label="Retrieval trace">
    <p>{trace.candidates.length} candidates · {trace.context.length} passages selected · {trace.contextTokens} / {trace.contextBudgetTokens} context tokens · {trace.retrievalMs.toFixed(0)} ms retrieval</p>
    <p className="muted">Embedding: {trace.embeddingModel} ({trace.embeddingDimensions} dimensions). Scores are cosine similarity, not confidence probabilities.</p>
    {trace.queryAnalysis && <section aria-label="Query interpretation">
      <h3>Query interpretation</h3>
      <p>Search text: {trace.queryAnalysis.searchText}</p>
      {trace.queryAnalysis.keywords.length > 0 && <p>Search terms: {trace.queryAnalysis.keywords.join(', ')}</p>}
      {trace.queryAnalysis.ticker && <p>Company filter: {trace.queryAnalysis.ticker} ({trace.queryAnalysis.tickerSource === 'explicit' ? 'selected in chat' : 'extracted from question'})</p>}
      {trace.queryAnalysis.fiscalYear !== null && <p>Fiscal year filter: {trace.queryAnalysis.fiscalYear} ({trace.queryAnalysis.fiscalYearSource === 'explicit' ? 'selected in chat' : 'extracted from question'})</p>}
      {!!trace.queryAnalysis.filingMonths?.length && <p>Filing months: {trace.queryAnalysis.filingMonths.map(month => month.slice(0, 7)).join(', ')}</p>}
      {trace.queryAnalysis.warnings.map(warning => <p key={warning} role="status">{warning}</p>)}
    </section>}
    {trace.filingDate && <p>Filing date filter: {trace.filingDate}</p>}
    {trace.retrievalStrategy === 'vector_with_bm25_rerank' && <p>Context selection combines vector rank with query-term relevance in source text. Candidate ranks and scores below remain the original cosine results; exact context shows the order sent to the model.</p>}
    {trace.retrievalStrategy === 'hybrid_with_financial_evidence_rerank' && <p>Candidates combine semantic and keyword searches. Context selection favors relevant financial amount rows and preserves evidence for requested periods. Candidate ranks remain ordered by cosine similarity; they differ from the final context order.</p>}
    {trace.retrievalStrategy === 'vector_with_aggregate_rows' && <p>Consolidated revenue rows are prioritized before vector candidates. Scores remain cosine similarity; rank reflects evidence selection.</p>}
    {trace.candidates.length === 0 && <p>No matching indexed passages. Retrieval may be disabled or the selected documents are not ready.</p>}
    <ol className="retrieval-hits">{trace.candidates.map(hit => <li key={hit.chunkId}>
      <strong>{hit.title} · version {hit.versionNumber}</strong>
      <p>Rank {hit.rank} · cosine similarity {hit.score.toFixed(4)} · {sent.has(hit.chunkId) ? generated ? 'Sent to model' : 'Selected for context' : 'Outside final context'}</p>
      {hit.selectionReason === 'consolidated_revenue_row' && <p>Selected for an aggregate revenue row in the source text.</p>}
      {selectionReasons.get(hit.chunkId) === 'financial_amount_row' && <p>Prioritized for a financial amount row rather than a percentage table.</p>}
      {selectionReasons.get(hit.chunkId) === 'requested_period_coverage' && <p>Selected to preserve evidence for a requested fiscal period.</p>}
      {selectionReasons.get(hit.chunkId) === 'first_trading_evidence' && <p>Prioritized for an explicit first-trading statement.</p>}
      <p>{hit.sectionPath ?? 'Section unknown'} · {hit.pageStart === null ? 'Page unknown (Markdown)' : `Page ${hit.pageStart}`}</p>
      <p className="source-text">{hit.text}</p>
      <a href={`/api/documents/${hit.documentId}/file?versionId=${hit.documentVersionId}`} download>Download source version</a>
      <details><summary>Identifiers</summary><p>Chunk: {hit.chunkId}<br />Version: {hit.documentVersionId}<br />Index profile: {hit.indexProfileId}</p></details>
    </li>)}</ol>
    <details><summary>{generated ? 'Exact context sent to the model' : 'Exact assembled context'}</summary><pre className="source-text">{trace.contextText || '(empty)'}</pre></details>
    <p className="muted">Prompt: {trace.promptVersion}</p>
  </section>
}
