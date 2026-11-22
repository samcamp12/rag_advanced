import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { ApiError, getDocument, isActive, replaceDocument, type DocumentSummary } from '../documents'

export function VersionPanel({ document, onDone }: { document: DocumentSummary; onDone: () => void }) {
  const client = useQueryClient()
  const [file, setFile] = useState<File | null>(null)
  const [validation, setValidation] = useState('')
  const detail = useQuery({ queryKey: ['document', document.documentId], queryFn: ({ signal }) => getDocument(document.documentId, signal) })
  const replace = useMutation({
    mutationFn: (selected: File) => replaceDocument(document.documentId, selected),
    onSuccess: async () => {
      setFile(null)
      await Promise.all([client.invalidateQueries({ queryKey: ['documents'] }), client.invalidateQueries({ queryKey: ['document', document.documentId] })])
    },
  })
  const active = document.currentVersion && (isActive(document.currentVersion.status) || document.currentVersion.status === 'needs_review')
  return <section className="version-panel" aria-label={`Versions of ${document.title}`}>
    <h3>File versions</h3>
    <p>Replacing preserves earlier files and citations. The replacement must describe the same company and filing period.
      New questions use the latest version after indexing finishes.</p>
    {detail.isPending && <p role="status">Loading versions…</p>}
    {detail.isError && <p role="alert">Could not load versions: {detail.error.message}</p>}
    <ul>{detail.data?.versions.map(v => <li key={v.versionId}>
      Version {v.versionNumber}{v.isCurrent ? ' (current)' : ''} — {v.status.replace('_', ' ')} — {v.chunkCount} chunks{' '}
      <a href={`/api/documents/${document.documentId}/file?versionId=${v.versionId}`} download>{v.filename}</a>
    </li>)}</ul>
    <form onSubmit={e => {
      e.preventDefault()
      if (!file || !/\.(md|markdown)$/i.test(file.name)) { setValidation('Select a Markdown file (.md or .markdown).'); return }
      setValidation('')
      replace.mutate(file)
    }}>
      <label>Replacement Markdown file <input type="file" accept=".md,.markdown" disabled={!!active || replace.isPending}
        onChange={e => { setFile(e.target.files?.[0] ?? null); replace.reset() }} /></label>
      <button type="submit" disabled={!!active || replace.isPending}>{replace.isPending ? 'Replacing…' : 'Replace and index'}</button>
      {active && <p role="status">Finish indexing or metadata review before replacing.</p>}
      {validation && <p role="alert">{validation}</p>}
      {replace.isError && <p role="alert">{replace.error instanceof ApiError && replace.error.fieldErrors.file
        ? replace.error.fieldErrors.file.join(' ') : replace.error.message}</p>}
      {replace.isSuccess && <p role="status">{replace.data.duplicate ? 'This file is already the current version.' : 'New version uploaded. Indexing has started; previous versions are preserved.'}</p>}
    </form>
    <button type="button" onClick={onDone}>Close versions</button>
  </section>
}
