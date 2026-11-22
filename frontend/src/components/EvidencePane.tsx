import { useQuery } from '@tanstack/react-query'
import { getSourceChunk, type Citation } from '../rag'

export function EvidencePane({ citation, onClose }: { citation: Citation; onClose: () => void }) {
  const source = useQuery({ queryKey: ['source', citation.chunkId], queryFn: ({ signal }) => getSourceChunk(citation.chunkId, signal), retry: false })
  return <aside className="evidence-pane" aria-label="Source evidence">
    <button type="button" onClick={onClose}>Close evidence</button>
    <h2>Source [{citation.number}]</h2>
    <p>{citation.title} — version {citation.versionNumber}</p>
    <p>{citation.sectionPath ?? 'Section unknown'} · {citation.pageStart === null ? 'Markdown: page unknown' : `Page ${citation.pageStart}${citation.pageEnd !== citation.pageStart ? `–${citation.pageEnd}` : ''}`}</p>
    <blockquote>{citation.quotedExcerpt}</blockquote>
    <a href={`/api/documents/${citation.documentId}/file?versionId=${citation.documentVersionId}`} download>Download cited version: {citation.filename}</a>
    {source.isPending && <p role="status">Loading source passage…</p>}
    {source.isError && <p role="alert">The source could not be opened. It may have been removed. {source.error.message}</p>}
    {source.data && <><h3>Indexed passage</h3><p className="source-text">{source.data.text}</p></>}
    <details><summary>Source identifiers</summary><p>Version: {citation.documentVersionId}<br />Chunk: {citation.chunkId}</p></details>
  </aside>
}
